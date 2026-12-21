using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

public class DerivedInstanceParamsTests
{
    [Fact]
    public void CategoryInheritanceFollowsTheChainWhileTypeNamesUseTheOriginalNames()
    {
        var type = new Element { Id = 301, Name = "Type", CategoryId = -2000011, Category = "OST_Walls" };
        var middle = new Element { Id = 302, TypeId = type.Id, Name = "Middle" };
        var instance = new Element { Id = 303, TypeId = middle.Id };
        var referenced = new Element { Id = 304, References = [instance.Id] };

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [type, middle, instance, referenced] });

        Assert.Equal(type.CategoryId, instance.CategoryId);
        Assert.Equal(type.Category, referenced.Category);
        Assert.Equal("Type", middle.Name);
        Assert.Equal("Middle", instance.Name);
    }

    [Fact]
    public void RecomputingShellsOnACopyPreservesTheOriginalDetailLevels()
    {
        var original = new Element();
        Assert.Equal(new[] { 0, 0, 0 }, original.LevelSolidCounts);
        Assert.Equal(new SolidQuantities.Shell?[3], original.LevelShells);
        original.LevelSolidCounts = [1, 0, 0];
        original.LevelShells = [new SolidQuantities.Shell(1, 2, 3), null, null];
        var copy = original.ShallowCopy();

        ElementBuilder.ApplyShellQuantities(new RevitFileInfo { Elements = [copy] }, new ParsingState());

        Assert.Equal(new[] { 0, 0, 0 }, copy.LevelSolidCounts);
        Assert.Equal(new SolidQuantities.Shell?[3], copy.LevelShells);
        Assert.Equal(1, original.LevelSolidCounts[0]);
        Assert.Equal(new SolidQuantities.Shell(1, 2, 3), original.LevelShells[0]);
    }

    [Fact]
    public void RoomSeparationLineDoesNotUseItsNeighborAsAType()
    {
        var line = new Element { Id = 1, CategoryId = -2000066, TypeId = -1, References = [2] };
        var neighbor = new Element { Id = 2, CategoryId = -2000066, TypeId = -1 };

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [line, neighbor] });

        Assert.Equal(-1L, line.TypeElementId);
    }

    private static Parameter P(int id, StorageType storage, object value) => BipHelpers.MakeBipParam(id, id.ToString(), storage, value);
    private static object? Value(Element e, int id) => e.Parameters.FirstOrDefault(p => p.Id == id)?.Value;

    /// <summary>Each of the three estimates is added when the element has no parameter of that id, whatever the other two are.</summary>
    [Fact]
    public void BoundingBoxEstimatesAreAddedForEachDimensionTheElementLacks()
    {
        // width is the longer horizontal side, height the vertical one, thickness the shorter horizontal side
        (int Id, double Value)[] estimates = [(-1001301, 3.0), (-1001300, 1.0), (-1001302, 2.0)];
        for (int present = 0; present < 8; present++)
        {
            var element = new Element { Id = 1, Category = "Generic Models", BoundingBox = [0, 0, 0, 3, 2, 1] };
            element.Parameters.Add(P(-1001361, StorageType.Double, 0.5));
            for (int k = 0; k < 3; k++)
                if ((present & 1 << k) != 0) element.Parameters.Add(P(estimates[k].Id, StorageType.Double, 9.0));
            int[] before = [.. element.Parameters.Select(p => p.Id)];

            ElementBuilder.AddBboxDimensionsIfMissing(element, new ParsingState());

            int[] added = [.. Enumerable.Range(0, 3).Where(k => (present & 1 << k) == 0).Select(k => estimates[k].Id)];
            Assert.Equal(before.Concat(added), element.Parameters.Select(p => p.Id));
            for (int k = 0; k < 3; k++)
                Assert.Equal((present & 1 << k) != 0 ? 9.0 : estimates[k].Value, Value(element, estimates[k].Id));
            Assert.Equal(added.Length == 0 ? null : added.ToHashSet(), element.BoundingBoxDimensionParamIds);
        }
    }

    [Fact]
    public void TypeVotesCountEachOwnerOnceAndKeepTheFirstReferenceOnATie()
    {
        var first = new Element { Id = 1, CategoryId = -2000011, References = [1002, 1002, 1001] };
        var tie = new Element { Id = 2, CategoryId = -2000011, References = [1003, 1001] };
        var wall = new Element { Id = 3, CategoryId = -2000011, References = [1003] };
        var other = new Element { Id = 4, CategoryId = -2000023, References = [1002, 1001] };
        var info = new RevitFileInfo { Elements = [other, first, tie, wall] };

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id));

        Assert.Equal(1001, Value(first, -1002050));
        Assert.Equal(1003, Value(tie, -1002050));
        Assert.Null(Value(other, -1002050));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeElementIdParametersKeepReferenceOrderAndEachInstancesStoredValues(bool useArchive)
    {
        var stored = new Element { Id = 10, TypeId = 20, Parameters = [P(501, StorageType.ElementId, 3000)] };
        var empty = new Element { Id = 11, TypeId = 20 };
        var complete = new Element
        {
            Id = 12, TypeId = 20,
            Parameters = [P(501, StorageType.ElementId, 3000), P(502, StorageType.ElementId, 4000), P(502, StorageType.ElementId, 5000)],
        };
        var type = new Element { Id = 20, References = [502, 501, 502, 503] };
        var first = new Element { Id = 501, TypeId = 2000, Name = "First" };
        var second = new Element { Id = 502, TypeId = 2000, Name = "Second" };
        var foreign = new Element { Id = 503, TypeId = 2000, Name = "Unverified definition" };
        var info = new RevitFileInfo { Elements = [stored, empty, complete, type, first, second, foreign, new Element { Id = 2000 }] };

        using var scratch = new MemoryStream();
        Action<Element>? archiveParameters = null;
        if (useArchive)
        {
            var archive = new RvtIO.Internal.ElementParameterArchive(new PartitionChunks.Backing(scratch));
            archive.Archive(stored);
            archive.Archive(complete);
            var original = complete.ReadParameters;
            archiveParameters = element =>
            {
                if (ReferenceEquals(element, complete)) Assert.Same(original, element.ReadParameters);
                archive.Archive(element);
            };
        }
        var state = new ParsingState { ArchiveSceneParameters = archiveParameters };
        state.OwnedElementClassRoots[501] = new(1, 2870);
        state.OwnedElementClassRoots[502] = new(1, 2870);
        state.OwnedElementClassRoots[503] = new(2, 2870);

        ElementBuilder.PropagateTypeElementIdParams(info, state, info.Elements.ToDictionary(element => element.Id));

        Assert.Equal([501, 502], stored.Parameters.Select(parameter => parameter.Id));
        Assert.Equal([502, 501], empty.Parameters.Select(parameter => parameter.Id));
        Assert.Equal(3000, Value(stored, 501));
        Assert.Equal(2000, Value(empty, 501));
        Assert.Equal(new[] { 501, 502, 502 }, complete.ReadParameters.Select(parameter => parameter.Id));
        Assert.Equal(new object?[] { 3000, 4000, 5000 }, complete.ReadParameters.Select(parameter => parameter.Value));
        Assert.NotSame(stored.Parameters[1], empty.Parameters[0]);
        Assert.NotSame(stored.Parameters[1].Definition, empty.Parameters[0].Definition);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(17)]
    public void AppendingTypeLevelDefaultsKeepsTheFactsOfAFullArchive(int phase)
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var level = Level(50, 2);
        level.CategoryId = -2000240;
        level.Name = "L";
        archive.Archive(level);
        var type = new Element { Id = 20 };
        var elements = new Dictionary<int, Element> { [50] = level, [20] = type };
        if (phase >= 0) elements.Add(phase, new Element { Id = phase, CategoryId = -2000112 });
        Element Instance() => new()
        {
            Id = 10, TypeId = 20, CategoryId = -2000014, References = [50, phase],
            BoundingBox = [0, 0, 12, 1, 1, 14],
            Parameters = [P(-1001952, StorageType.ElementId, 50), P(-1002050, StorageType.ElementId, 20)],
        };

        var resident = Instance();
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [resident] }, new ParsingState(), elements);
        archive.Archive(resident);
        var instance = Instance();
        archive.Archive(instance);
        bool appended = false;
        var state = new ParsingState
        {
            ArchiveSceneParameters = e =>
            {
                appended = e.ReadParameters is Element.IArchivedParameters;
                archive.Archive(e);
            },
        };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [instance] }, state, elements);
        Assert.True(appended);

        var expected = Assert.IsAssignableFrom<Element.IArchivedParameters>(resident.ReadParameters);
        var actual = Assert.IsAssignableFrom<Element.IArchivedParameters>(instance.ReadParameters);
        static object Fields(Parameter p) => (p.Id, p.StorageType, p.Value, p.DefinitionName, p.HasNoRevitValue, p.IsApproximate);
        Assert.Equal(expected.Select(Fields), actual.Select(Fields));
        Assert.Equal(expected.CreatedPhase, actual.CreatedPhase);
        Assert.Equal(expected.FirstPositiveCreatedPhase, actual.FirstPositiveCreatedPhase);
        Assert.Equal(expected.ProductParameters, actual.ProductParameters);
        Assert.Equal(expected.ZeroReferences, actual.ZeroReferences);
        Assert.Equal(expected.LocalRules, actual.LocalRules);
        Assert.Equal(expected.NameFacts, actual.NameFacts);
        Assert.True(actual.NeedsValueFinalization);
        Assert.True(actual.HasFreeHostParameter);
        Assert.Equal(10.0, actual.Single(p => p.Id == -1001364).Value);
        Assert.Equal(phase != 0, instance.TryReplaceArchivedPhase(created: true, 11));
    }

    [Theory]
    [InlineData(-1, 18, 21, true)]
    [InlineData(51, 18, 21, true)]
    [InlineData(21, 18, 21, true)]
    [InlineData(99, 18, 21, true)]
    [InlineData(0, 18, 21, false)]
    [InlineData(-1, -1, 21, false)]
    [InlineData(51, 21, 99, false)]
    [InlineData(51, 18, 50, false)]
    public void ArchivedReferenceEditsMatchResidentFirstOccurrences(int level, int phase, int type, bool deferred)
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var elements = new Dictionary<int, Element>
        {
            [17] = new() { Id = 17, CategoryId = -2000112 },
            [18] = new() { Id = 18, CategoryId = -2000112 },
            [20] = new() { Id = 20, CategoryId = -2000014 },
            [21] = new() { Id = 21, CategoryId = -2000014 },
            [50] = new() { Id = 50, CategoryId = -2000240 },
            [51] = new() { Id = 51, CategoryId = -2000240 },
        };
        Element Instance() => new()
        {
            Id = 10, TypeId = 20, CategoryId = -2000014, References = [50, 17],
            Parameters =
            [
                BipHelpers.MakeBipParam(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, level, hasNoRevitValue: level == -1),
                P(-1001352, StorageType.ElementId, -2),
                P(-1012100, StorageType.ElementId, phase), P(-1012100, StorageType.ElementId, 17),
                P(-1002050, StorageType.ElementId, type), P(-1002050, StorageType.ElementId, 20),
                P(-1002051, StorageType.ElementId, type),
            ],
        };

        var resident = Instance();
        var stored = Instance();
        archive.Archive(stored);
        bool? keptArchive = null;
        var state = new ParsingState
        {
            ArchiveSceneParameters = element =>
            {
                keptArchive = element.ReadParameters is Element.IArchivedParameters;
                archive.Archive(element);
            },
        };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [resident] }, new ParsingState(), elements);
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [stored] }, state, elements);

        Assert.Equal(deferred, keptArchive);
        static object Fields(Parameter p) =>
            (p.Id, p.StorageType, p.Value, p.DefinitionName, p.HasNoRevitValue, p.IsReadOnly, p.IsApproximate);
        Assert.Equal(resident.ReadParameters.Select(Fields), stored.ReadParameters.Select(Fields));
        Assert.Equal(level == 51 ? 51 : 50, stored.ReadParameters[0].Value);
        Assert.False(stored.ReadParameters[0].HasNoRevitValue);
        Assert.Equal(-2, stored.ReadParameters[1].Value);
    }

    [Fact]
    public void AppendedDefaultsRemainIndependentOfOtherElementsAndStoredValues()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        Element Instance(int id) => new() { Id = id, CategoryId = -2000014, Parameters = [P(-7, StorageType.Integer, id)] };
        var elements = Enumerable.Range(1, 5).Select(Instance).ToList();
        elements[0].Parameters.Add(P(-1010103, StorageType.String, "specified"));
        foreach (var element in elements.Take(3)) archive.Archive(element);
        var state = new ParsingState { ArchiveSceneParameters = e => { if (e.Id <= 3) archive.Archive(e); } };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = elements }, state, elements.ToDictionary(e => e.Id));

        static Parameter Description(Element element) => element.Parameters.Single(p => p.Id == -1010103);
        foreach (int index in new[] { 1, 3 })
        {
            var edited = Description(elements[index]);
            edited.Value = "edited";
            edited.Definition.Name = "Changed";
        }
        foreach (int index in new[] { 2, 4 })
        {
            var original = Description(elements[index]);
            Assert.Equal("", original.Value);
            Assert.Equal("ALL_MODEL_DESCRIPTION", original.DefinitionName);
        }
        Assert.Equal("specified", Description(elements[0]).Value);
    }

    [Fact]
    public void TypeLevelEditsKeepTheFirstDuplicateAndReindexAfterRemoval()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        var instance = new Element
        {
            Id = 10, CategoryId = -2000014, TypeIdOnNoType = 20, References = [50],
            Parameters =
            [
                P(-1002050, StorageType.ElementId, 30), P(-1002050, StorageType.ElementId, 40),
                P(-1002051, StorageType.ElementId, 30), P(-1001352, StorageType.ElementId, -1),
                P(-1001352, StorageType.ElementId, -2),
            ],
        };
        archive.Archive(instance);
        var elements = new Dictionary<int, Element>
        {
            [20] = new() { Id = 20, CategoryId = instance.CategoryId },
            [30] = new() { Id = 30, CategoryId = -2000011 },
            [50] = new() { Id = 50, CategoryId = -2000240 },
        };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [instance] }, state, elements);

        Assert.Equal(20, instance.TypeGuessOnNoType);
        Assert.DoesNotContain(instance.ReadParameters, p => p.Id == -1002051);
        Assert.Equal(40, instance.ReadParameters.Single(p => p.Id == -1002050).Value);
        Assert.Equal(new object?[] { 50, -2 }, instance.ReadParameters.Where(p => p.Id == -1001352).Select(p => p.Value));
    }

    [Fact]
    public void DeferredUnitsOnlyApplyToValuesPresentBeforeEnrichment()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        var element = new Element { Id = 1, CategoryId = -2000014, Parameters = [P(-20, StorageType.Double, 1.5)] };
        archive.Archive(element);
        Assert.True(ElementParameterArchive.TryDeferDisplayUnits(element, Parameter.ZeroReferenceKinds.None,
            _ => new Parameter.Metadata(Symbol: "cm")));
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [element] }, state, new());
        Assert.Equal("cm", element.ReadParameters[0].UnitSymbol);
        Assert.Null(element.ReadParameters.Single(p => p.Id == -1001205).UnitSymbol);
    }

    [Fact]
    public void EnrichedSceneParametersRunFamilyRulesBeforeArchivingEachElement()
    {
        using var backing = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(backing));
        var saved = new List<int>();
        var separate = Read(false);
        var together = Read(true);
        Assert.Equal([50, 10, 11, 12, 20], saved);
        foreach (var (expected, actual) in separate.Zip(together))
            Assert.Equal(expected.ReadParameters.Select(Fields), actual.ReadParameters.Select(Fields));
        Assert.Equal(7, together[1].ReadParameters.Single(p => p.Id == -1002111).Value);
        Assert.DoesNotContain(together[2].ReadParameters, p => p.Id == -1002111);
        Assert.Equal("Mark", together[2].ReadParameters.Single(p => p.Id == -1001203).Value);
        // The family rule must also update the placeholder just appended to an archived instance.
        Assert.Equal("Mark", together[3].ReadParameters.Single(p => p.Id == -1001203).Value);

        static (int, StorageType, object?, string?, string?, bool, bool, bool) Fields(Parameter p) => (p.Id, p.StorageType, p.Value, p.DefinitionName, p.ForgeId,
            p.HasNoRevitValue, p.IsApproximate, p.FromNativeFields);

        List<Element> Read(bool combined)
        {
            var level = Level(50, 5.0);
            level.CategoryId = -2000240;
            var wall = new Element
            {
                Id = 10, CategoryId = -2000011, TypeId = 20, References = [50], BoundingBox = [0, 0, 12, 1, 1, 14],
                Parameters = [P(100002, StorageType.ElementId, -1), P(100002, StorageType.String, "Stored")],
            };
            var other = new Element { Id = 11, TypeId = 20 };
            var instance = new Element { Id = 12, TypeId = 20, CategoryId = -2000014, Parameters = [P(-20, StorageType.Integer, 1)] };
            var info = new RevitFileInfo { Elements = [level, wall, other, instance, new Element { Id = 20 }] };
            var byId = info.Elements.ToDictionary(e => e.Id);
            var state = new ParsingState
            {
                ArchiveSceneParameters = e =>
                {
                    if (combined) saved.Add(e.Id);
                    archive.Archive(e);
                },
            };
            state.FamilySymbolBlockStrings[20] = new() { [-1001203] = "Mark" };
            state.FamilySymbolBlockInts[20] = new() { [-1002111] = 7 };
            state.ForgeParamDefs[100002] = ("autodesk.spec.string", "Caption");
            foreach (var e in info.Elements) archive.Archive(e);

            if (!combined) ElementBuilder.EnrichTypeLevelBips(info, state, byId);
            ElementBuilder.ApplyFamilyParameterRules(info, state, byId, enrichTypeLevels: combined);
            return info.Elements;
        }
    }

    [Fact]
    public void ArchivedFamilyRulesKeepTheResidentParameterOrderAndStoreEachInstanceOnce()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var stores = new List<int>();
        var resident = Apply(null);
        var stored = Apply(element =>
        {
            stores.Add(element.Id);
            archive.Archive(element);
        });

        Assert.Equal([10, 11, 20, 501, 2000], stores);
        foreach (var (expected, actual) in resident.Zip(stored))
        {
            Assert.IsAssignableFrom<Element.IArchivedParameters>(actual.ReadParameters);
            Assert.Equal(expected.ReadParameters.Select(Fields), actual.ReadParameters.Select(Fields));
        }
        Assert.Equal([100002, 100002, 100001, 501], stored[0].ReadParameters.Select(p => p.Id));
        Assert.Equal(new object?[] { "", "Stored", 3, 2000 }, stored[0].ReadParameters.Select(p => p.Value));
        Assert.True(stored[0].ReadParameters[0].HasNoRevitValue);
        Assert.Equal(StorageType.String, stored[0].ReadParameters[0].StorageType);
        Assert.Equal(7, stored[1].ReadParameters.Single(p => p.Id == 100001).Value);

        static (int, StorageType, object?, string?, string?, bool) Fields(Parameter p) =>
            (p.Id, p.StorageType, p.Value, p.DefinitionName, p.ForgeId, p.HasNoRevitValue);

        Element[] Apply(Action<Element>? save)
        {
            var first = new Element
            {
                Id = 10, TypeId = 20,
                Parameters = [P(100002, StorageType.ElementId, -1), P(100002, StorageType.String, "Stored")],
            };
            var second = new Element { Id = 11, TypeId = 20, Parameters = [P(100001, StorageType.Integer, 7)] };
            var type = new Element { Id = 20, References = [501, 501] };
            var definition = new Element { Id = 501, TypeId = 2000, Name = "Target" };
            var info = new RevitFileInfo { Elements = [first, second, type, definition, new Element { Id = 2000 }] };
            var state = new ParsingState { ArchiveSceneParameters = save };
            state.OwnedElementClassRoots[501] = new(1, 2870);
            state.FamilyParamMaps[20] = new() { [1] = 100001 };
            state.ForgeParamDefs[100001] = ("autodesk.spec.bool", "Switch");
            state.ForgeParamSpecs["autodesk.spec.bool"] = "autodesk.spec.bool";
            state.ForgeParamDefs[100002] = ("autodesk.spec.string", "Caption");
            state.FamilySymbolBlockInts[20] = new() { [100001] = 3 };
            if (save != null) { archive.Archive(first); archive.Archive(second); }

            ElementBuilder.ApplyFamilyParameterRules(info, state, info.Elements.ToDictionary(e => e.Id));
            return [first, second];
        }
    }

    private static Element Level(int id, double elevation, string name = "L", double computationHeight = 0)
    {
        var level = new Element { Id = id, IsNativeLevel = true };
        level.Parameters.Add(P(-1007102, StorageType.Double, elevation));
        level.Parameters.Add(P(-1007101, StorageType.String, name));
        level.Parameters.Add(P(-1006939, StorageType.Double, computationHeight));
        return level;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeyedStringsEditOnlyTheFirstMatchingParameterAndAppendInSourceOrder(bool archive)
    {
        var element = new Element
        {
            Id = 10,
            Parameters =
            [
                P(-1199001, StorageType.String, "Stored"), P(-1199001, StorageType.String, ""),
                P(-1199002, StorageType.None, -1), P(-1199002, StorageType.String, "Duplicate"),
            ],
        };
        using var scratch = new MemoryStream();
        var store = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        if (archive) store.Archive(element);
        var state = new ParsingState { ArchiveSceneParameters = archive ? store.Archive : null };
        state.BipKeyedStrings[10] = new()
        {
            [-1199003] = "First", [-1199002] = "Replaced", [-1199001] = "Ignored", [-1199004] = "Second",
        };

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [element] }, state);

        var actual = element.ReadParameters.Where(p => p.Id is >= -1199004 and <= -1199001).ToList();
        Assert.Equal([-1199001, -1199001, -1199002, -1199002, -1199003, -1199004], actual.Select(p => p.Id));
        Assert.Equal(["Stored", "", "Replaced", "Duplicate", "First", "Second"], actual.Select(p => p.Value as string));
        Assert.All(actual, p => Assert.Equal(StorageType.String, p.StorageType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FamilySymbolRulesReadArchivedReferencesOnceOnlyWhenThereAreCandidates(bool withMaps)
    {
        var placeholder = P(100003, StorageType.Integer, -1);
        placeholder.HasNoRevitValue = true;
        var stored = P(100005, StorageType.String, "Stored");
        stored.HasNoRevitValue = true;
        var instance = new Element
        {
            Id = 10, TypeId = 20,
            Parameters = [placeholder, P(100003, StorageType.Integer, 9), P(100004, StorageType.ElementId, -1),
                stored, P(100006, StorageType.Double, 13.0), P(100007, StorageType.ElementId, 700)],
        };
        instance.SetReferences([0, -1, 10, 20, 30, 40, 30, 50, 20, 10, .. new int[32]], editable: false);
        instance.ArchiveReferences(values => new CountingReferences(values));
        var references = Assert.IsType<CountingReferences>(instance.ReadReferences);
        var unrelated = new Element { Id = 11, TypeId = -1 };
        var type = new Element { Id = 20, TypeId = 20 };
        var info = new RevitFileInfo
        {
            Elements = [instance, unrelated, type, new Element { Id = 700, Category = "OST_Materials" },
                new Element { Id = 701, Category = "OST_Materials" }],
        };
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        archive.Archive(instance);
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        if (withMaps)
        {
            foreach (uint excluded in new uint[] { 0, uint.MaxValue, 10 })
                state.FamilySymbolBlockDoubles[excluded] = new() { [100001] = 99.0 };
            state.FamilySymbolBlockDoubles[20] = new() { [100001] = 2.0 };
            state.FamilySymbolBlockDoubles[30] = new() { [100001] = 3.0, [100006] = 99.0 };
            state.FamilySymbolBlockDoubles[40] = new() { [100001] = 4.0 };
            state.FamilySymbolBlockStrings[20] = new() { [100002] = "Type", [100005] = "Default" };
            state.FamilySymbolBlockStrings[30] = new() { [100002] = "First" };
            state.FamilySymbolBlockStrings[40] = new() { [100002] = "Second" };
            state.FamilySymbolBlockStrings[50] = new() { [100008] = "Only text" };
            state.FamilySymbolBlockInts[20] = new() { [100003] = 2 };
            state.FamilySymbolBlockInts[30] = new() { [100003] = 3 };
            state.FamilySymbolBlockInts[40] = new() { [100003] = 0 };
            state.FamilySymbolBlockElemIds[20] = new() { [100004] = 700 };
            state.FamilySymbolBlockElemIds[30] = new() { [100004] = 701, [100007] = 701 };
            state.FamilySymbolBlockElemIds[40] = new() { [100004] = 700 };
        }

        ElementBuilder.PropagateFamilySymbolParameters(info, state, new(), info.Elements.ToDictionary(e => e.Id));

        Assert.Same(references, instance.ReadReferences);
        Assert.Equal(withMaps ? 1 : 0, references.Reads);
        Assert.Empty(unrelated.ReadParameters);
        var parameters = instance.ReadParameters.ToArray();
        Assert.Equal(!withMaps, parameters[0].HasNoRevitValue);
        Assert.True(parameters[3].HasNoRevitValue);
        if (!withMaps)
        {
            Assert.Equal(new object?[] { -1, 9, -1, "Stored", 13.0, 700 }, parameters.Select(p => p.Value));
            return;
        }
        Assert.Equal([100003, 100003, 100004, 100005, 100006, 100007, 100001, 100002, 100008], parameters.Select(p => p.Id));
        Assert.Equal(new object?[] { 0, 9, 701, "Stored", 13.0, 700, 3.0, "Second", "Only text" }, parameters.Select(p => p.Value));
        Assert.Equal(new object?[] { 2.0, "Type", "Default" }, type.ReadParameters.Select(p => p.Value));
    }

    private sealed class CountingReferences(int[] values) : IReadOnlyList<int>
    {
        internal int Reads { get; private set; }
        public int Count => values.Length;
        public int this[int index] { get { Reads++; return values[index]; } }
        public IEnumerator<int> GetEnumerator()
        {
            Reads++;
            return ((IEnumerable<int>)values).GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void FamilySymbolDefaultsLeaveStoredValuesAndLaterDuplicatesArchived()
    {
        var instance = new Element
        {
            Id = 10, TypeId = 20,
            Parameters =
            [
                P(100001, StorageType.String, "Stored"),
                P(100002, StorageType.Integer, 9),
                P(100003, StorageType.Double, 2.5),
                P(100002, StorageType.Integer, -1),
                P(100001, StorageType.String, ""),
            ],
        };
        var info = new RevitFileInfo { Elements = [instance] };
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        archive.Archive(instance);
        var original = Assert.IsAssignableFrom<Element.IArchivedParameters>(instance.ReadParameters);
        var state = new ParsingState { ArchiveSceneParameters = e => Assert.Same(original, e.ReadParameters) };
        state.FamilySymbolBlockDoubles[20] = new() { [100003] = 5.0 };
        state.FamilySymbolBlockStrings[20] = new() { [100001] = "Default" };
        state.FamilySymbolBlockInts[20] = new() { [100002] = 7, [100004] = 3 };

        ElementBuilder.PropagateFamilySymbolParameters(info, state, new(), info.Elements.ToDictionary(e => e.Id));

        Assert.Same(original, instance.ReadParameters);
        Assert.Equal(new object?[] { "Stored", 9, 2.5, -1, "" }, original.Select(p => p.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FamilySymbolRulesKeepValuePrecedenceAndArchiveEachElementOnce(bool useArchive)
    {
        var instance = new Element
        {
            Id = 10, TypeId = 20,
            Parameters =
            [
                P(100002, StorageType.Integer, -1),
                P(100003, StorageType.Double, 0.0),
                P(100003, StorageType.String, "Duplicate"),
                P(100004, StorageType.ElementId, -1),
                P(100005, StorageType.String, "Stored"),
            ],
        };
        // as the reads store them: an editable list when they keep the export provenance, the compact array of a scene read
        instance.SetReferences([30, 30, 20, 10], editable: !useArchive);
        var references = instance.ReadReferences;
        var info = new RevitFileInfo
        {
            Elements =
            [
                instance,
                new Element { Id = 700, Category = "OST_Materials" },
                new Element { Id = 701, Category = "OST_Materials" },
            ],
        };
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        if (useArchive) archive.Archive(instance);
        int stores = 0;
        var state = new ParsingState { ArchiveSceneParameters = useArchive ? ArchiveElement : null };
        state.FamilySymbolBlockDoubles[30] = new() { [100003] = 2.5, [100000] = 7.0 };
        state.FamilySymbolBlockDoubles[20] = new() { [100000] = 9.0 };
        state.FamilySymbolBlockStrings[20] = new() { [100001] = "Type", [100004] = "-1", [100005] = "Default" };
        state.FamilySymbolBlockStrings[30] = new() { [100001] = "Instance", [100003] = "Specific" };
        state.FamilySymbolBlockInts[20] = new() { [100002] = 2 };
        state.FamilySymbolBlockInts[30] = new() { [100002] = 3, [100003] = 999, [100004] = 999 };
        state.FamilyParamMaps[30] = new() { [700] = 100004 };
        state.FamilySymbolBlockElemIds[30] = new() { [100004] = 701 };
        state.FamilySymbolBlockElemIds[20] = new() { [100004] = 700 };

        ElementBuilder.PropagateFamilySymbolParameters(info, state, new(), info.Elements.ToDictionary(element => element.Id));

        Assert.Equal(useArchive ? 1 : 0, stores);
        Assert.Equal([100002, 100003, 100003, 100004, 100005, 100000, 100001],
            instance.ReadParameters.Select(parameter => parameter.Id));
        Assert.Equal(new object?[] { 3, "Specific", "Duplicate", 701, "Stored", 7.0, "Instance" },
            instance.ReadParameters.Select(parameter => parameter.Value));
        Assert.Equal(StorageType.ElementId, instance.ReadParameters[3].StorageType);
        // the references are read as they are stored
        Assert.Same(references, instance.ReadReferences);

        void ArchiveElement(Element element)
        {
            if (ReferenceEquals(element, instance)) stores++;
            archive.Archive(element);
        }
    }

    [Fact]
    public void HostId_FreeHostIsMinusOne_HostBasedFamilyAndCurtainMembersKeepTheirHost()
    {
        var family = new Element { Id = 1, FamilyIsHostBased = false };
        var hostedFamily = new Element { Id = 2, FamilyIsHostBased = true };
        var symbol = new Element { Id = 3, SymbolFamilyId = 1 };
        var hostedSymbol = new Element { Id = 4, SymbolFamilyId = 2 };
        var floor = new Element { Id = 10, Category = "OST_Floors" };
        var wall = new Element { Id = 11, Category = "OST_Walls" };
        var onFloor = new Element { Id = 20, SerializedHostId = 10, NativeMasterSymbolId = 3 };
        var inWall = new Element { Id = 21, SerializedHostId = 11, NativeMasterSymbolId = 4 };
        var panel = new Element { Id = 22, SerializedHostId = 11, NativeMasterSymbolId = 3, IsCurtainMemberInstance = true };
        var onPlane = new Element { Id = 23, SerializedHostId = 30, NativeMasterSymbolId = 4 };
        var info = new RevitFileInfo { Elements = [family, hostedFamily, symbol, hostedSymbol, floor, wall, onFloor, inWall, panel, onPlane] };

        ElementBuilder.ApplyInstancePlacementParameters(info, new FastMap<uint, ushort> { [30] = 3607 });

        Assert.Equal(-1, Value(onFloor, -1002108));
        Assert.Equal(11, Value(inWall, -1002108));
        Assert.Equal(11, Value(panel, -1002108));
        Assert.Equal(-1, Value(onPlane, -1002108));
    }

    [Fact]
    public void InstanceOrigin_GivesOffsetFromHost_AndFoundationHeightOffset()
    {
        var chair = new Element { Id = 1, NativeMasterSymbolId = 5, InstanceOriginZ = 1.5 };
        chair.Parameters.Add(P(-1001364, StorageType.Double, 9.0));
        var footing = new Element { Id = 2, NativeMasterSymbolId = 5, InstanceOriginZ = -2.0, CategoryId = -2001300 };
        footing.Parameters.Add(P(-1001364, StorageType.Double, 9.0));
        footing.Parameters.Add(P(-1001360, StorageType.Double, 9.0));

        ElementBuilder.ApplyInstancePlacementParameters(new RevitFileInfo { Elements = [chair, footing] }, null);

        Assert.Equal(1.5, Value(chair, -1001364));
        Assert.Equal(-2.0, Value(footing, -1001951));
        Assert.Null(Value(footing, -1001364));
        Assert.Null(Value(footing, -1001360));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlacementParametersUseTheNewHostAndStoreEachInstanceOnce(bool useArchive)
    {
        var free = Instance(32, hostBefore: 40);
        var hosted = Instance(33, hostBefore: -1);
        hosted.IsCurtainMemberInstance = true;
        var footing = Instance(34, hostBefore: 40);
        footing.CategoryId = -2001300;
        Element[] instances = [free, hosted, footing];
        var info = new RevitFileInfo
        {
            Elements = [.. instances, new Element { Id = 10, FamilyIsHostBased = false },
                new Element { Id = 11, SymbolFamilyId = 10 }, new Element { Id = 40, Category = "OST_Walls" }, Level(50, 5)],
        };
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var stored = new List<int>();
        if (useArchive)
            foreach (var element in info.Elements) archive.Archive(element);

        ElementBuilder.ApplyInstancePlacementParameters(info, null, archiveParameters: useArchive ? ArchiveElement : null);

        Assert.Equal(useArchive ? new[] { 32, 33, 34 } : Array.Empty<int>(), stored);
        Assert.Equal(-1, Value(free, -1002108));
        Assert.Equal(10.0, Value(free, -1001364));
        Assert.Equal(4.0, Value(free, -1001360));
        Assert.Equal(40, Value(hosted, -1002108));
        Assert.Equal(99.0, Value(hosted, -1001360));
        Assert.Null(Value(footing, -1001360));
        Assert.Equal(10.0, Value(footing, -1001951));

        void ArchiveElement(Element element)
        {
            if (instances.Contains(element)) stored.Add(element.Id);
            archive.Archive(element);
        }

        static Element Instance(int id, int hostBefore) => new()
        {
            Id = id, NativeMasterSymbolId = 11, SerializedHostId = 40, InstanceOriginZ = 10,
            Transform = new InstanceTransform { Origin = [0, 0, 9] },
            Parameters = [P(-1002108, StorageType.ElementId, hostBefore), P(-1001352, StorageType.ElementId, 50),
                P(-1001364, StorageType.Double, 99.0), P(-1001360, StorageType.Double, 99.0)],
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlacementPassesUseFirstElevationWithoutReadingArchivedLevels(bool archiveLevels)
    {
        var level = Level(10, -0.0);
        level.Parameters.Add(P(-1007102, StorageType.Double, 5.0));
        var top = Level(11, 12.0);
        var invalid = Level(12, 3.0);
        invalid.Parameters.Insert(0, P(-1007102, StorageType.Integer, 2));
        var missing = Level(13, 4.0);
        missing.Parameters.RemoveAt(0);
        if (archiveLevels)
        {
            // Close the level pages before any placement pass can read them.
            using var scratch = new MemoryStream();
            var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
            foreach (var item in new[] { level, top, invalid, missing }) archive.Archive(item);
        }

        var beam = new Element { Id = 20, CurveDriverRefLevelId = 10, CurveDriverLineZ = (8, 9) };
        var column = new Element { Id = 21, CategoryId = -2001330, NativeMasterSymbolId = 5,
            FamilyLevelRefs = (10, 0.5, 11, -0.25), InstanceIsVertical = true };
        var first = Instance(30, 10);
        var second = Instance(31, 10);
        var wrongType = Instance(32, 12);
        var absent = Instance(33, 13);
        var info = new RevitFileInfo { Elements = [level, top, invalid, missing, beam, column, first, second, wrongType, absent] };

        ElementBuilder.ApplyCurveDriverLevelParams(info);
        ElementBuilder.ApplyInstancePlacementParameters(info, null);
        ElementBuilder.ApplyStructuralColumnParams(info);

        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(Assert.IsType<double>(Value(beam, -1001653))));
        Assert.Equal(8.0, Value(beam, -1001571));
        Assert.Equal(11.25, Value(column, -1001375));
        Assert.Equal(7.0, Value(first, -1001360));
        Assert.Equal(7.0, Value(second, -1001360));
        Assert.Equal(99.0, Value(wrongType, -1001360));
        Assert.Equal(99.0, Value(absent, -1001360));

        static Element Instance(int id, int levelId) => new()
        {
            Id = id, NativeMasterSymbolId = 5, Transform = new InstanceTransform { Origin = [0, 0, 7] },
            Parameters = [P(-1001360, StorageType.Double, 99.0), P(-1002108, StorageType.ElementId, -1),
                P(-1001352, StorageType.ElementId, levelId)],
        };
    }

    [Fact]
    public void PlacementEditsFirstOffsetsAndKeepsUnaffectedInstancesArchived()
    {
        var instance = new Element
        {
            Id = 1, NativeMasterSymbolId = 5, InstanceOriginZ = 3.0,
            Transform = new InstanceTransform { Origin = [0, 0, 9] },
            Parameters = [P(-1001364, StorageType.Integer, 0), P(-1001364, StorageType.Double, 5.0),
                P(-1001360, StorageType.Integer, 0), P(-1001360, StorageType.Double, 11.0),
                P(-1002108, StorageType.ElementId, -1), P(-1001352, StorageType.ElementId, 10)],
        };
        var hosted = new Element
        {
            Id = 2, NativeMasterSymbolId = 5, InstanceOriginZ = 4.0,
            Transform = new InstanceTransform { Origin = [0, 0, 9] },
            Parameters = [P(-1002108, StorageType.ElementId, 20), P(-1002108, StorageType.ElementId, -1),
                P(-1001352, StorageType.ElementId, 10), P(-1001360, StorageType.Double, 8.0)],
        };
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        archive.Archive(instance);
        archive.Archive(hosted);
        var original = Assert.IsAssignableFrom<Element.IArchivedParameters>(hosted.ReadParameters);
        var info = new RevitFileInfo { Elements = [instance, hosted, Level(10, 2.0)] };

        ElementBuilder.ApplyInstancePlacementParameters(info, null);

        Assert.Same(original, hosted.ReadParameters);
        Assert.Equal(8.0, hosted.ReadParameters[3].Value);
        Assert.Equal(new object?[] { 3.0, 5.0, 7.0, 11.0 }, instance.ReadParameters.Take(4).Select(p => p.Value));
        Assert.All(instance.ReadParameters.Take(4), p => Assert.Equal(StorageType.Double, p.StorageType));
    }

    [Fact]
    public void StructuralColumn_BaseOffsetStyleAndLength()
    {
        var column = new Element { Id = 1, CategoryId = -2001330, NativeMasterSymbolId = 5,
            FamilyLevelRefs = (10, 0.5, 11, -0.25), InstanceIsVertical = true };
        var info = new RevitFileInfo { Elements = [Level(10, 0), Level(11, 12), column] };

        ElementBuilder.ApplyStructuralColumnParams(info);

        Assert.Equal(0.5, Value(column, -1002065));
        Assert.Equal(0.5, Value(column, -1001357));
        Assert.Equal(0, Value(column, -1150171));
        Assert.Equal(11.25, Value(column, -1001375));
    }

    [Fact]
    public void ArchitecturalColumn_BaseOffsetAndLength()
    {
        var column = new Element { Id = 1, CategoryId = -2000100, NativeMasterSymbolId = 5,
            FamilyLevelRefs = (10, 1.0, 11, 0.5), InstanceIsVertical = true };
        var info = new RevitFileInfo { Elements = [Level(10, 0), Level(11, 10), column] };

        ElementBuilder.ApplyStructuralColumnParams(info);

        Assert.Equal(1.0, Value(column, -1002065));
        Assert.Equal(1.0, Value(column, -1001357));
        Assert.Null(Value(column, -1150171));
        Assert.Equal(9.5, Value(column, -1001375));
    }

    [Fact]
    public void RoomLevelNameAndComputationHeight()
    {
        var room = new Element { Id = 1, CategoryId = -2000160 };
        room.Parameters.Add(P(-1006916, StorageType.ElementId, 10));
        var info = new RevitFileInfo { Elements = [Level(10, 0, "Ground", 3.5), room] };

        ElementBuilder.ApplyRoomLevelParams(info);

        Assert.Equal("Ground", Value(room, -1007101));
        Assert.Equal(3.5, Value(room, -1006928));
    }

    [Fact]
    public void EditsOfAnArchivedElementReplaceItsStoredValueAndSurviveANewArchive()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var room = new Element { Id = 1, CategoryId = -2000160 };
        room.Parameters.Add(P(-1006916, StorageType.ElementId, 10));
        room.Parameters.Add(P(-1007101, StorageType.String, "Old"));
        room.Parameters.Add(P(-1006928, StorageType.Double, 1.0));
        var level = Level(10, 0, "Ground", 3.5);
        var info = new RevitFileInfo { Elements = [level, room] };
        archive.Archive(room);
        Assert.IsAssignableFrom<Element.IArchivedParameters>(room.ReadParameters);

        ElementBuilder.ApplyRoomLevelParams(info, info.Elements.ToDictionary(e => e.Id), archive.Archive);

        // the stored values are replaced, not shadowed by a second parameter of the id, and the archive holds the new ones
        Assert.IsAssignableFrom<Element.IArchivedParameters>(room.ReadParameters);
        Assert.Equal(["Ground"], room.ReadParameters.Where(p => p.Id == -1007101).Select(p => p.Value));
        Assert.Equal([3.5], room.ReadParameters.Where(p => p.Id == -1006928).Select(p => p.Value));
        Assert.Equal(3, room.ReadParameters.Count);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADocumentOfArchivedElementsSynthesizesTheCategoryParameterAsOfPlainOnes(bool stored)
    {
        Element Wall() => new() { Id = 1, CategoryId = -2000011, Parameters = [P(-7, StorageType.Integer, 3)] };
        Element Other()
        {
            var element = new Element { Id = 2, CategoryId = -2000011, Parameters = [P(-7, StorageType.Integer, 3)] };
            element.Parameters.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, -2000011));
            return element;
        }

        var plain = RvtDocument.FromInfo(new RevitFileInfo { Elements = stored ? [Other()] : [Wall()] });
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = stored ? Other() : Wall();
        archive.Archive(element);
        Assert.IsAssignableFrom<Element.IArchivedParameters>(element.ReadParameters);
        var constructor = typeof(RvtDocument).GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
            [typeof(RevitFileInfo), typeof(string), typeof(Action<Element>)], null)!;
        constructor.Invoke([new RevitFileInfo { Elements = [element] }, null, (Action<Element>)archive.Archive]);

        static object Fields(Parameter p) => (p.Id, p.Value);
        var expected = plain.Elements.Single().ReadParameters.Where(p => p.Id == -1140362).Select(Fields);
        Assert.Equal(expected, element.ReadParameters.Where(p => p.Id == -1140362).Select(Fields));
        Assert.Equal((-1140362, (object)(-2000011)), Assert.Single(expected));
    }
    [Fact]
    public void FramingLength_ComesFromTheInstanceSymbol()
    {
        var symbol = new Element { Id = 2, SymbolFramingLength = 11.25 };
        var beam = new Element { Id = 1, CategoryId = -2001320, NativeMasterSymbolId = 5, InstanceSymbolId = 2 };
        beam.Parameters.Add(P(-1001375, StorageType.Double, 4.92));

        ElementBuilder.ApplyFramingSymbolLength(new RevitFileInfo { Elements = [symbol, beam] });

        Assert.Equal(11.25, Value(beam, -1001375));
    }

    [Fact]
    public void RoomLoads_ComeFromTheProjectBuildingType()
    {
        var settings = new Element { Id = 1, EnergyBuildingTypeId = 2 };
        var buildingType = new Element { Id = 2 };
        buildingType.Parameters.Add(P(-1114239, StorageType.Double, 3.0));
        buildingType.Parameters.Add(P(-1114189, StorageType.Double, 2.0));
        var room = new Element { Id = 3, CategoryId = -2000160 };

        ElementBuilder.ApplyRoomBuildingTypeLoads(new RevitFileInfo { Elements = [settings, buildingType, room] });

        Assert.Equal(3.0, Value(room, -1114239));
        Assert.Equal(5.0, Value(room, -1114188));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchivedFreeHostLabelSurvivesEvictionAndASecondEdit(bool appended)
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var level = Level(30, 0, "Ground");
        var instance = new Element { Id = 1, NativeMasterSymbolId = 7, SerializedHostId = -1 };
        instance.Parameters.Add(BipHelpers.MakeBipParam(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, 30));
        var host = BipHelpers.MakeBipParam(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, "old");
        if (!appended) instance.Parameters.Add(host);
        archive.Archive(instance);
        var list = Assert.IsAssignableFrom<Element.IArchivedParameters>(instance.ReadParameters);
        if (appended) list.AppendDefaults([host]);
        var info = new RevitFileInfo { Elements = [level, instance] };
        void Rename(string family)
        {
            var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
                new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
                new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = family });
            ElementBuilder.ApplyHostLabels(info, names, null, archiveParameters: e =>
            {
                if (e == instance) Assert.Same(list, e.ReadParameters);
            });
        }
        scratch.Position = 0;
        Rename("Level");
        Assert.Equal(0, scratch.Position);
        Assert.Equal("Level : Ground", list[1].Value);
        Rename("Etage");
        Assert.Equal("Etage : Ground", list[1].Value);

        archive.Archive(level);
        _ = level.ReadParameters[0];
        Assert.Equal("Etage : Ground", instance.Parameters[1].Value);
        // A subsequent full save may restore the exact original bytes.
        instance.Parameters[1].Value = "old";
        archive.Archive(instance);
        Assert.Equal("old", instance.ReadParameters[1].Value);
    }

    [Fact]
    public void ArchivedFreeHostUsesFirstOccurrencesAndPreservesOtherInstances()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        Element Instance(int id)
        {
            var instance = new Element { Id = id, NativeMasterSymbolId = 7 };
            instance.Parameters.Add(BipHelpers.MakeBipParam(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, 30));
            instance.Parameters.Add(BipHelpers.MakeBipParam(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, 31));
            instance.Parameters.Add(BipHelpers.MakeBipParam(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, "old"));
            instance.Parameters.Add(BipHelpers.MakeBipParam(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, "other"));
            archive.Archive(instance);
            return instance;
        }
        var first = Instance(1);
        var second = Instance(2);
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var info = new RevitFileInfo { Elements = [Level(30, 0, "Ground"), Level(31, 3, "Upper"), first] };
        ElementBuilder.ApplyHostLabels(info, names, null, archiveParameters: archive.Archive);
        Assert.Equal("old", second.ReadParameters[2].Value);
        Assert.Equal("Level : Ground", first.ReadParameters[2].Value);
        Assert.Equal("other", first.ReadParameters[3].Value);
        first.CategoryId = -2001330;
        ElementBuilder.ApplyHostLabels(info, names, null, archiveParameters: archive.Archive);
        Assert.Equal("other", Assert.Single(first.ReadParameters, p => p.Id == -1001363).Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArchivedFreeHostFallsBackForNonStringOrUnresolvedLevel(bool resolved)
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var instance = new Element { Id = 1, NativeMasterSymbolId = 7 };
        instance.Parameters.Add(BipHelpers.MakeBipParam(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, resolved ? 30 : 31));
        instance.Parameters.Add(resolved
            ? BipHelpers.MakeBipParam(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.Integer, 0, hasNoRevitValue: true)
            : BipHelpers.MakeBipParam(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, "old"));
        archive.Archive(instance);
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var info = new RevitFileInfo { Elements = [Level(30, 0, "Ground"), instance] };
        ElementBuilder.ApplyHostLabels(info, names, null, archiveParameters: archive.Archive);
        if (!resolved)
        {
            Assert.False(instance.HasFreeHostParameter);
            return;
        }
        var host = instance.ReadParameters[1];
        Assert.Equal(StorageType.String, host.StorageType);
        Assert.Equal("Level : Ground", host.Value);
        Assert.False(host.HasNoRevitValue);
    }

    [Fact]
    public void HostLabels_UseTheLocalizedTextsAndDropUnvalidatedHosts()
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string>
            {
                [RvtIO.Lookup.RevitUiText.LevelFamily] = "Уровень",
                [RvtIO.Lookup.RevitUiText.TopographySurface] = "Поверхность",
                [RvtIO.Lookup.RevitUiText.Subregion] = "Область поверхности",
            });
        var level = Level(10, 0, "L1");
        var surface = new Element { Id = 20, CategoryId = -2001340, SerializedHostId = -1 };
        var subregion = new Element { Id = 21, CategoryId = -2001340, SerializedHostId = 20 };
        var floor = new Element { Id = 22, CategoryId = -2000032 };
        Element Instance(int id, int host)
        {
            var e = new Element { Id = id, SerializedHostId = host, NativeMasterSymbolId = 5 };
            e.Parameters.Add(P(-1001352, StorageType.ElementId, 10));
            e.Parameters.Add(P(-1001363, StorageType.String, "legacy"));
            return e;
        }
        var free = Instance(30, -1);
        var onSurface = Instance(31, 20);
        var onSubregion = Instance(32, 21);
        var onFloor = Instance(33, 22);
        var info = new RevitFileInfo { Elements = [level, surface, subregion, floor, free, onSurface, onSubregion, onFloor] };

        ElementBuilder.ApplyHostLabels(info, names, new FastMap<uint, ushort> { [20] = 3595, [21] = 3595 });

        Assert.Equal("Уровень : L1", Value(free, -1001363));
        var floorOnLevel = new Element { Id = 34 };
        floorOnLevel.Parameters.Add(P(-1001352, StorageType.ElementId, 10));
        floorOnLevel.Parameters.Add(P(-1001363, StorageType.String, "legacy"));
        ElementBuilder.ApplyHostLabels(new RevitFileInfo { Elements = [level, floorOnLevel] }, names, new FastMap<uint, ushort>());
        Assert.Null(Value(floorOnLevel, -1001363)); // not a family instance: no Host
        Assert.Equal("Поверхность", Value(onSurface, -1001363));
        Assert.Equal("Область поверхности", Value(onSubregion, -1001363));
        Assert.Null(Value(onFloor, -1001363));
    }

    [Fact]
    public void ConnectionParams_OnlyForFamiliesWithProjectSymbolicRepresentation()
    {
        var family = new Element { Id = 1 };
        family.Parameters.Add(P(-1005197, StorageType.Integer, 1));
        var otherFamily = new Element { Id = 2 };
        otherFamily.Parameters.Add(P(-1005197, StorageType.Integer, 0));
        var symbol = new Element { Id = 3, SymbolFamilyId = 1 };
        var otherSymbol = new Element { Id = 4, SymbolFamilyId = 2 };
        var beam = new Element { Id = 10, CategoryId = -2001320, NativeMasterSymbolId = 3, StructuralConnectionTypes = (-1, 77) };
        var column = new Element { Id = 11, CategoryId = -2001330, NativeMasterSymbolId = 3, StructuralConnectionTypes = (5, 6) };
        var otherBeam = new Element { Id = 12, CategoryId = -2001320, NativeMasterSymbolId = 4, StructuralConnectionTypes = (-1, -1) };

        ElementBuilder.ApplyStructuralConnectionParams(new RevitFileInfo { Elements = [family, otherFamily, symbol, otherSymbol, beam, column, otherBeam] });

        Assert.Equal(-1, Value(beam, -1018801));
        Assert.Equal(77, Value(beam, -1018802));
        Assert.Equal(5, Value(column, -1018804));
        Assert.Equal(6, Value(column, -1018803));
        Assert.Empty(otherBeam.Parameters);
    }

    [Fact]
    public void HeadHeight_IsSillPlusTypeHeight_IgnoringBoundingBoxEstimates()
    {
        var type = new Element { Id = 5 };
        type.Parameters.Add(P(-1001300, StorageType.Double, 7.0));
        var door = new Element { Id = 1, CategoryId = -2000023, NativeMasterSymbolId = 5,
            BoundingBoxDimensionParamIds = [-1001300] };
        door.Parameters.Add(P(-1001361, StorageType.Double, 0.5));
        door.Parameters.Add(P(-1001300, StorageType.Double, 7.3)); // bounding-box estimate

        ElementBuilder.ApplyHeadHeight(new RevitFileInfo { Elements = [type, door] });

        Assert.Equal(7.5, Value(door, -1001362));
    }

    [Fact]
    public void HostLabels_NameAFreeHostByItsFamilyAndType()
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var floorType = new Element { Id = 40, Name = "Generic 150mm", ValidatedSystemFamilyName = "Floor" };
        var floor = new Element { Id = 41, TypeId = 40 };
        var loadableType = new Element { Id = 42, Name = "Steel", FamilyName = "Sink" };
        var sink = new Element { Id = 43, TypeId = 42 };
        Element Instance(int id, int host, int hostIdParam)
        {
            var e = new Element { Id = id, SerializedHostId = host };
            e.Parameters.Add(P(-1001363, StorageType.String, "legacy"));
            e.Parameters.Add(P(-1002108, StorageType.ElementId, hostIdParam));
            return e;
        }
        var panelType = new Element { Id = 44, Name = "100 A", FamilyName = "Panelboard" };
        var panel = new Element { Id = 45, TypeId = 44 };
        panel.Parameters.Add(P(-1140078, StorageType.String, "LP-2B"));
        var onPanel = Instance(53, 45, -1);
        var namedPanel = new Element { Id = 46, TypeId = 44, CategoryId = -2001040, Name = "MP-2B" };
        var onNamedPanel = Instance(54, 46, -1);
        var unnamedPanel = new Element { Id = 47, TypeId = 44, CategoryId = -2001040, Name = "100 A" };
        var onUnnamedPanel = Instance(55, 47, -1);
        var onFloor = Instance(50, 41, -1);
        var onSink = Instance(51, 43, -1);
        var inWall = Instance(52, 41, 41); // hosted for real: Host Id names the host, no Host text
        var info = new RevitFileInfo { Elements = [floorType, floor, loadableType, sink, panelType, panel, namedPanel, unnamedPanel, onFloor, onSink, onPanel, onNamedPanel, onUnnamedPanel, inWall] };

        ElementBuilder.ApplyHostLabels(info, names, new FastMap<uint, ushort>());

        Assert.Equal("Floor : Generic 150mm", Value(onFloor, -1001363));
        Assert.Equal("Sink : Steel", Value(onSink, -1001363));
        Assert.Equal("Panelboard : LP-2B", Value(onPanel, -1001363));
        Assert.Equal("Panelboard : MP-2B", Value(onNamedPanel, -1001363));
        Assert.Null(Value(onUnnamedPanel, -1001363));
        Assert.Null(Value(inWall, -1001363));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostLabelsUseTheStoredFamilyLevelOfAnExplicitlyUnhostedInstance(bool useStoredLevelHosts)
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var level = new Element { Id = 30, IsNativeLevel = true };
        level.Parameters.Add(P(-1007101, StorageType.String, "Ground"));
        Element Instance(int id, int? storedHost, int levelId, bool storedAssociation = true, int? associatedLevel = null)
        {
            var instance = new Element { Id = id, NativeMasterSymbolId = 7, SerializedHostId = storedHost,
                ScheduleLevelFromStoredFields = storedAssociation };
            instance.Parameters.Add(P(-1001352, StorageType.ElementId, levelId));
            instance.Parameters.Add(P(-1001952, StorageType.ElementId, associatedLevel ?? levelId));
            return instance;
        }
        var free = Instance(1, -1, 30);
        var noHostRecord = Instance(2, null, 30);
        var noResolvedLevel = Instance(3, -1, -1);
        var noStoredAssociation = Instance(4, -1, 30, storedAssociation: false);
        var scheduleOnly = Instance(5, -1, 30, associatedLevel: 31);

        ElementBuilder.ApplyHostLabels(new RevitFileInfo
        {
            Elements = [level, free, noHostRecord, noResolvedLevel, noStoredAssociation, scheduleOnly],
        }, names, classByElement: null, useStoredLevelHosts: useStoredLevelHosts);

        Assert.Equal(useStoredLevelHosts ? "Level : Ground" : null, Value(free, -1001363));
        Assert.Null(Value(noHostRecord, -1001363));
        Assert.Null(Value(noResolvedLevel, -1001363));
        Assert.Null(Value(noStoredAssociation, -1001363));
        Assert.Null(Value(scheduleOnly, -1001363));
    }

    private static Element Beam(double[][] vertices, (double X, double Y, double Z)? direction, double? coping)
    {
        var beam = new Element
        {
            Id = 1, CategoryId = -2001320, NativeMasterSymbolId = 5,
            CurveDriverLineDirection = direction, FramingCopingDistance = coping,
            Geometry = new GeometryData { Faces = [new GeoFace { OuterVertices = vertices.ToList() }] },
        };
        return beam;
    }

    [Fact]
    public void DiagnosticFramingCutLength_IsTheExtentOfTheSolidsAlongTheDriveLine()
    {
        var beam = Beam([[0, 0, 0], [3, 4, 0], [6, 8, 0], [6, 8, 1]], (0.6, 0.8, 0), -1);

        ElementBuilder.ApplyFramingCutLength(new RevitFileInfo { Elements = [beam] });

        Assert.Equal(10.0, (double)Value(beam, -1001384)!, 9);
    }

    [Fact]
    public void FramingCutLength_IsLeftOutForIndependentEndJustification()
    {
        var independent = Beam([[0, 0, 0], [5, 0, 0]], (1, 0, 0), -1);
        independent.Parameters.Add(P(-1152361, StorageType.Integer, 1));
        var uniform = Beam([[0, 0, 0], [5, 0, 0]], (1, 0, 0), -1);
        uniform.Parameters.Add(P(-1152361, StorageType.Integer, 0));

        ElementBuilder.ApplyFramingCutLength(new RevitFileInfo { Elements = [independent, uniform] });

        Assert.Null(Value(independent, -1001384));
        Assert.Equal(5.0, (double)Value(uniform, -1001384)!, 9);
    }

    [Fact]
    public void FramingCutLength_IsLeftOutForCopedEndsAndArcDrivers()
    {
        var coped = Beam([[0, 0, 0], [5, 0, 0]], (1, 0, 0), 0.025);
        var arc = Beam([[0, 0, 0], [5, 0, 0]], null, -1);
        var unknownCoping = Beam([[0, 0, 0], [5, 0, 0]], (1, 0, 0), null);

        ElementBuilder.ApplyFramingCutLength(new RevitFileInfo { Elements = [coped, arc, unknownCoping] });

        Assert.Null(Value(coped, -1001384));
        Assert.Null(Value(arc, -1001384));
        Assert.Null(Value(unknownCoping, -1001384));
    }

    private static TfBlockDeserializer.UnitOptions LengthUnits(string unit, double accuracy, byte suppressTrailingZeros = 0) =>
        new([new("autodesk.spec.aec:length-1.0.0", "", unit, accuracy, 0, 0, 0, suppressTrailingZeros, 0, 0, 0)], 1, 0, 1, 1);

    private static readonly FastMap<uint, ushort> NoClasses = new();
    private static readonly FastMap<uint, ushort> GridClasses = new() { [9] = 2108, [374] = 632 };

    private static Element Grid(int id, string name, double x1, double y1, double x2, double y2) =>
        new() { Id = id, CategoryId = -2000220, Name = name, Location = new LocationCurve { CurveType = "Line", StartPoint = [x1, y1, 0], EndPoint = [x2, y2, 0] } };

    private static Element Column(double x, double y, double halfWidth = 0.1) =>
        new()
        {
            Id = 100, CategoryId = -2001330, NativeMasterSymbolId = 5, StructuralConnectionTypes = (-1, -1),
            InstanceOriginXY = (x, y), BoundingBox = [x - halfWidth, y - halfWidth, 0, x + halfWidth, y + halfWidth, 10],
        };

    [Fact]
    public void ColumnLocationMark_NamesTheNearestGridIntersectionWithSignedOffsets()
    {
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(2, "B", -50, 30, 50, 30), Grid(3, "3", 10, -50, 10, 50), Grid(4, "4", 20, -50, 20, 50) };
        var offGrid = Column(10, -0.334);   // 101.8 mm south of A, on grid 3
        var onEdge = Column(10, 30.1, 0.1); // grid B along the plan edge: no offset
        foreach (var column in new[] { offGrid, onEdge }) column.Id = column == offGrid ? 100 : 101;

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, offGrid, onEdge] },
            LengthUnits("autodesk.unit.unit:millimeters-1.0.1", 1), NoClasses);

        Assert.Equal("A(-102)-3", Value(offGrid, -1002563));
        Assert.Equal("B-3", Value(onEdge, -1002563));
    }

    [Fact]
    public void ColumnLocationMark_FormatsTheOffsetWithTheProjectLengthFormat()
    {
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(3, "3", 10, -50, 10, 50) };
        var column = Column(10 + 2275.25 / 304.8, 0, 0.001);

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, column] },
            LengthUnits("autodesk.unit.unit:millimeters-1.0.1", 0.01, 1), NoClasses);
        Assert.Equal("A-3(2275.25)", Value(column, -1002563));

        column.Parameters.Clear();
        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, column] },
            LengthUnits("autodesk.unit.unit:feetFractionalInches-1.0.1", 0.01, 1), NoClasses);
        Assert.Null(Value(column, -1002563));
    }

    [Fact]
    public void ColumnLocationMark_IsLeftOutWhenAGridWasNotReadAsALine()
    {
        var arcGrid = new Element { Id = 9, CategoryId = -2000220, TypeId = 374 };
        var gridType = new Element { Id = 374, CategoryId = -2000220, Name = "6.5mm Bubble" };
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(3, "3", 10, -50, 10, 50) };
        var column = Column(10, 0);
        var units = LengthUnits("autodesk.unit.unit:millimeters-1.0.1", 1);

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, gridType, column] }, units, GridClasses);
        Assert.Equal("A-3", Value(column, -1002563));

        column.Parameters.Clear();
        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, gridType, arcGrid, column] }, units, GridClasses);
        Assert.Null(Value(column, -1002563));
    }

    [Fact]
    public void WorkPlane_NamesTheLevelOfTheSketchPlane()
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var level = Level(10, 0, "Top of Parapet");
        var sketchPlane = new Element { Id = 20, SketchPlaneDatumId = 10 };
        var onLevel = new Element { Id = 30, AssocSketchPlaneId = 20 };
        var free = new Element { Id = 31, AssocSketchPlaneId = -1 };
        var onView = new Element { Id = 32, AssocSketchPlaneId = 21 };

        ElementBuilder.ApplyWorkPlaneLabels(new RevitFileInfo { Elements = [level, sketchPlane, new Element { Id = 21, SketchPlaneDatumId = 99 }, onLevel, free, onView] }, names);

        Assert.Equal("Level : Top of Parapet", Value(onLevel, -1001380));
        Assert.Null(Value(free, -1001380));
        Assert.Null(Value(onView, -1001380));
    }

    [Fact]
    public void ColumnLocationMark_TiesGoToTheEarlierGridAndZeroOffsetsAreLeftOut()
    {
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(3, "3", 10, -50, 10, 50), Grid(4, "4", 10 + 6400 / 304.8, -50, 10 + 6400 / 304.8, 50) };
        var tie = Column(10 + 3203 / 304.8, 0.0001, 0.001);      // 3203 mm from 3 and 3197 mm from 4: a tie within 6 mm
        tie.BoundingBox = [tie.InstanceOriginXY!.Value.X - 0.001, -0.001, 0, tie.InstanceOriginXY.Value.X + 0.001, 0.001, 10];
        var rounded = Column(10, 0.0004, 0.001);                    // 0.12 mm from A: rounds to 0 and is not written
        rounded.Id = 101;
        rounded.BoundingBox = [9.99, 0.01, 0, 10.01, 0.02, 10];   // the grid does not touch the plan, only the rounded offset is 0

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, tie, rounded] },
            LengthUnits("autodesk.unit.unit:millimeters-1.0.1", 1), NoClasses);

        Assert.Equal("A-3(3203)", Value(tie, -1002563));
        Assert.Equal("A-3", Value(rounded, -1002563));
    }

    [Fact]
    public void ColumnLocationMark_IsLeftOutWhenTheOriginIsNotInsideTheColumn()
    {
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(3, "3", 10, -50, 10, 50) };
        var nested = Column(0, 0);
        nested.BoundingBox = [30, 5, 0, 31, 6, 10];

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, nested] },
            LengthUnits("autodesk.unit.unit:millimeters-1.0.1", 1), NoClasses);

        Assert.Null(Value(nested, -1002563));
    }

    [Fact]
    public void ColumnLocationMark_NeedsStructuralUserData()
    {
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(3, "3", 10, -50, 10, 50) };
        var plain = Column(10, 0);
        plain.StructuralConnectionTypes = null;

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, plain] },
            LengthUnits("autodesk.unit.unit:millimeters-1.0.1", 1), NoClasses);

        Assert.Null(Value(plain, -1002563));
    }

    [Fact]
    public void ColumnAttachments_FollowTheEndOfTheStoredRecord()
    {
        var top = new Element { Id = 1, CategoryId = -2001330, ColumnAttachment = (true, 0.5, 2) };
        var baseEnd = new Element { Id = 2, CategoryId = -2001330, ColumnAttachment = (false, -0.25, 1) };
        // a field table row filled the top parameters from a record that belongs to the base end
        baseEnd.Parameters.Add(P(-1002557, StorageType.Double, -0.25));
        baseEnd.Parameters.Add(P(-1002555, StorageType.Integer, 1));

        ElementBuilder.ApplyColumnAttachments(new RevitFileInfo { Elements = [top, baseEnd] });

        Assert.Equal(0.5, Value(top, -1002557));
        Assert.Equal(2, Value(top, -1002555));
        Assert.Equal(1, Value(top, -1002559));
        Assert.Null(Value(top, -1002558));
        Assert.Equal(-0.25, Value(baseEnd, -1002558));
        Assert.Equal(1, Value(baseEnd, -1002556));
        Assert.Equal(1, Value(baseEnd, -1002560));
        Assert.Null(Value(baseEnd, -1002557));
        Assert.Null(Value(baseEnd, -1002555));
    }

    [Fact]
    public void FramingCopingDistance_IsAbsentWhileNotCoped()
    {
        var coped = new Element { Id = 1, CategoryId = -2001320, FramingCopingDistance = 0.025 };
        var plain = new Element { Id = 2, CategoryId = -2001320, FramingCopingDistance = -1 };

        ElementBuilder.ApplyFramingCopingDistance(new RevitFileInfo { Elements = [coped, plain] });

        Assert.Equal(0.025, Value(coped, -1001559));
        Assert.Null(Value(plain, -1001559));
    }

    [Fact]
    public void MovesWithGrids_FollowsTheStoredOffsetFlagOfColumnsAndFoundations()
    {
        var column = new Element { Id = 1, CategoryId = -2001330, NativeMasterSymbolId = 5, InstanceUsesOffsetPosition = true };
        var freeColumn = new Element { Id = 2, CategoryId = -2001330, NativeMasterSymbolId = 5, InstanceUsesOffsetPosition = false };
        var footing = new Element { Id = 3, CategoryId = -2001300, NativeMasterSymbolId = 6, InstanceUsesOffsetPosition = true };
        var chair = new Element { Id = 4, CategoryId = -2000080, NativeMasterSymbolId = 7, InstanceUsesOffsetPosition = true };
        var type = new Element { Id = 5, CategoryId = -2001330, InstanceUsesOffsetPosition = true };

        ElementBuilder.ApplyMovesWithGrids(new RevitFileInfo { Elements = [column, freeColumn, footing, chair, type] });

        Assert.Equal(1, Value(column, -1001371));
        Assert.Equal(0, Value(freeColumn, -1001371));
        Assert.Equal(1, Value(footing, -1001371));
        Assert.Null(Value(chair, -1001371));
        Assert.Null(Value(type, -1001371));
    }

    [Fact]
    public void WorkPlane_NamesAReferencePlaneThatIsTheStoredHost()
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string>
            {
                [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level",
                [RvtIO.Lookup.RevitUiText.ReferencePlane] = "Reference Plane",
            });
        var plane = new Element { Id = 20, CategoryId = -2000530, Name = "RR_RefPlane" };
        var onPlane = new Element { Id = 30, NativeMasterSymbolId = 5, SerializedHostId = 20 };
        var wall = new Element { Id = 21, CategoryId = -2000011, Name = "Generic - 200mm" };
        var onWall = new Element { Id = 31, NativeMasterSymbolId = 5, SerializedHostId = 21 };
        var level = Level(22, 0, "Level 2");
        var levelPlane = new Element { Id = 23, SketchPlaneDatumId = 22 };
        var onLevelPlane = new Element { Id = 32, NativeMasterSymbolId = 5, SerializedHostId = 23 };

        ElementBuilder.ApplyWorkPlaneLabels(new RevitFileInfo { Elements = [plane, wall, level, levelPlane, onPlane, onWall, onLevelPlane] }, names);
        Assert.Equal("Level : Level 2", Value(onLevelPlane, -1001380));

        Assert.Equal("Reference Plane : RR_RefPlane", Value(onPlane, -1001380));
        Assert.Null(Value(onWall, -1001380));
    }

    [Fact]
    public void HostLabels_AddTheHostOfAnInstanceOnTheFaceOfAnElement()
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var wallType = new Element { Id = 40, Name = "Generic - 200mm", ValidatedSystemFamilyName = "Basic Wall" };
        var wall = new Element { Id = 41, TypeId = 40, CategoryId = -2000011 };
        var onFace = new Element { Id = 50, NativeMasterSymbolId = 5, SerializedHostId = 41, CategoryId = -2000151 };
        onFace.Parameters.Add(P(-1002108, StorageType.ElementId, -1));
        var inWall = new Element { Id = 51, NativeMasterSymbolId = 5, SerializedHostId = 41, CategoryId = -2000023 };
        inWall.Parameters.Add(P(-1002108, StorageType.ElementId, 41));

        ElementBuilder.ApplyHostLabels(new RevitFileInfo { Elements = [wallType, wall, onFace, inWall] }, names, new FastMap<uint, ushort>());

        Assert.Equal("Basic Wall : Generic - 200mm", Value(onFace, -1001363));
        Assert.Null(Value(inWall, -1001363));
    }

    [Fact]
    public void HostLabels_OnAWorkPlaneTheHostIsTheElementWhoseFaceItLiesOn()
    {
        var names = RvtIO.Lookup.RevitSystemFamilyNames.ForTests(
            new Dictionary<RvtIO.Lookup.SystemFamilyKind, string>(), null,
            new Dictionary<RvtIO.Lookup.RevitUiText, string> { [RvtIO.Lookup.RevitUiText.LevelFamily] = "Level" });
        var floorType = new Element { Id = 40, Name = "Concrete 220", ValidatedSystemFamilyName = "Floor" };
        var floor = new Element { Id = 41, TypeId = 40, CategoryId = -2000032 };
        var level = Level(22, 0, "Level 1");
        var faceOfFloor = new Element { Id = 60, SketchPlaneDatumId = 41 };
        var planeOfLevel = new Element { Id = 61, SketchPlaneDatumId = 22 };
        Element Instance(int id, int plane)
        {
            var e = new Element { Id = id, NativeMasterSymbolId = 5, SerializedHostId = plane, CategoryId = -2001120 };
            e.Parameters.Add(P(-1002108, StorageType.ElementId, -1));
            return e;
        }
        var onFloorFace = Instance(50, 60);
        var onLevelPlane = Instance(51, 61);

        ElementBuilder.ApplyHostLabels(new RevitFileInfo { Elements = [floorType, floor, level, faceOfFloor, planeOfLevel, onFloorFace, onLevelPlane] },
            names, new FastMap<uint, ushort> { [60] = 3607, [61] = 3607 });

        Assert.Equal("Floor : Concrete 220", Value(onFloorFace, -1001363));
        Assert.Null(Value(onLevelPlane, -1001363));
    }

    [Fact]
    public void PostProcess_DoesNotPublishDiagnosticShellQuantitiesOrFramingExtents()
    {
        var beam = Beam([[0, 0, 0], [5, 0, 0]], (1, 0, 0), -1);
        beam.Id = 1;
        beam.Parameters.Add(P(-1001384, StorageType.Double, 4.0));
        beam.Parameters.Add(P(-1012806, StorageType.Double, 3.0));
        beam.Geometry = SolidQuantitiesTests.Box(0, 0, 0, 5, 1, 1);
        foreach (var face in beam.Geometry.Faces) face.PlaneSurface = true;
        Assert.NotNull(SolidQuantities.OfAllSolids(beam.Geometry));
        var fixture = new Element
        {
            Id = 2, CategoryId = -2001060, NativeMasterSymbolId = 5,
            Geometry = beam.Geometry,
        };
        var state = new ParsingState();
        state.ElemClassIdx[1] = state.ElemClassIdx[2] = 1794;

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [beam, fixture] }, state);

        Assert.Equal(4.0, Value(beam, -1001384));
        Assert.Equal(3.0, Value(beam, -1012806));
        Assert.Null(Value(fixture, -1012806));
        Assert.Null(Value(fixture, -1012805));
    }

    [Fact]
    public void DiagnosticInstanceQuantities_TakeTheFirstDetailLevelWithSolids()
    {
        var shells = new SolidQuantities.Shell?[]
        {
            null, new SolidQuantities.Shell(2.0, 12.0, 4.0), new SolidQuantities.Shell(5.0, 30.0, 9.0),
        };
        // Coarse has no solids, Medium has: Medium counts. A column has a Volume only.
        var column = new Element { Id = 1, CategoryId = -2001330, NativeMasterSymbolId = 5, LevelSolidCounts = [0, 1, 1], LevelShells = shells };
        // Fixtures have both; the Coarse level wins when it has solids.
        var fixture = new Element
        {
            Id = 2, CategoryId = -2001060, NativeMasterSymbolId = 5, LevelSolidCounts = [2, 2, 3],
            LevelShells = [new SolidQuantities.Shell(1.0, 8.0, 3.0), shells[1], shells[2]],
        };
        var symbol = new Element { Id = 3, CategoryId = -2001330, NativeMasterSymbolId = 5, LevelSolidCounts = [1, 1, 1], LevelShells = shells };
        var coped = new Element
        {
            Id = 4, CategoryId = -2001320, NativeMasterSymbolId = 5, FramingCopingDistance = 0.02, LevelSolidCounts = [0, 1, 1], LevelShells = shells,
        };
        var uncertified = new Element { Id = 5, CategoryId = -2001330, NativeMasterSymbolId = 5, LevelSolidCounts = [1, 1, 1], LevelShells = new SolidQuantities.Shell?[3] };
        var door = new Element { Id = 6, CategoryId = -2000023, NativeMasterSymbolId = 5, LevelSolidCounts = [1, 1, 1], LevelShells = shells };
        var unmeasured = new Element { Id = 7, CategoryId = -2001330, NativeMasterSymbolId = 5 };
        var classes = new FastMap<uint, ushort> { [1] = 1794, [2] = 1794, [3] = 1829, [4] = 1794, [5] = 1794, [6] = 1794, [7] = 1794 };

        ElementBuilder.ApplyInstanceQuantities(new RevitFileInfo { Elements = [column, fixture, symbol, coped, uncertified, door, unmeasured] }, classes);

        Assert.Equal(2.0, Value(column, -1012806));
        Assert.Null(Value(column, -1012805));
        Assert.Equal(1.0, Value(fixture, -1012806));
        Assert.Equal(4.0, Value(fixture, -1012805));
        Assert.Null(Value(symbol, -1012806));
        Assert.Null(Value(coped, -1012806));
        Assert.Null(Value(uncertified, -1012806));
        Assert.Null(Value(door, -1012806));
        Assert.Null(Value(unmeasured, -1012806));
    }

    [Fact]
    public void ApplyInstanceQuantities_ArchitecturalColumnAndPlumbing_SetsVolume()
    {
        SolidQuantities.Shell?[] shells =
        [
            null,
            new SolidQuantities.Shell(3.5, 12.0, 6.0),
            new SolidQuantities.Shell(4.0, 14.0, 7.0),
        ];

        var archCol = new Element { Id = 10, CategoryId = -2000100, NativeMasterSymbolId = 5, LevelSolidCounts = [0, 1, 1], LevelShells = shells };
        var plumbing = new Element { Id = 11, CategoryId = -2001040, NativeMasterSymbolId = 5, LevelSolidCounts = [0, 1, 1], LevelShells = shells };
        var classes = new FastMap<uint, ushort> { [10] = 1794, [11] = 1794 };

        ElementBuilder.ApplyInstanceQuantities(new RevitFileInfo { Elements = [archCol, plumbing] }, classes);

        Assert.Equal(3.5, Value(archCol, -1012806));
        Assert.Null(Value(archCol, -1012805));
        Assert.Equal(3.5, Value(plumbing, -1012806));
        Assert.Null(Value(plumbing, -1012805));
    }
}
