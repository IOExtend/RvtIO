using System.Text.Json;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

public class NativeFieldDomainTests
{
    private static Parameter P(int id, StorageType storage, object value) => BipHelpers.MakeBipParam(id, id.ToString(), storage, value);
    private static object? Value(Element e, int id) => e.Parameters.FirstOrDefault(p => p.Id == id)?.Value;

    private static FastMap<uint, ushort> Classes(params (uint Id, ushort Class)[] items) => new(items.ToDictionary(i => i.Id, i => i.Class));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListFactsKeepRuleOrderAndOnlyFamilyInstancesKeepElementBaseFacts(bool familyInstance)
    {
        var state = new ParsingState();
        var native = state.NativeParams[1] = new TfBlockDeserializer.NativeParams();
        native.Fields["527:m_leader"] = 4;
        if (familyInstance) native.Fields["1794:m_masterSymbolId"] = 3;
        native.Fields["37:m_dummy"] = 2;
        native.Fields["160:m_flags"] = 1;
        var element = new Element { Id = 1 };

        var info = new RevitFileInfo { Elements = [element] };
        ElementBuilder.ApplyNativeParams(info, state);
        ElementBuilder.ApplyMepSystemParams(info, state, null);

        string[] expected = familyInstance
            ? ["160:m_flags", "37:m_dummy", "1794:m_masterSymbolId", "527:m_leader"]
            : ["160:m_flags", "527:m_leader"];
        Assert.Equal(expected, element.NativeListFields!.Value.Keys);
        Assert.Equal(expected.Select(key => native.Fields[key]), element.NativeListFields.Value.Values);
        Assert.Null(native.CapturedDoubleFields);
        Assert.Null(native.CapturedStringFields);
    }

    [Fact]
    public void SceneReadAppliesTheSameNativeValuesWithoutTheExportIndexes()
    {
        const int height = -1001300, fireRating = -1001206;
        var state = new ParsingState();
        var native = state.NativeParams[10] = new TfBlockDeserializer.NativeParams { CellClasses = [17, 42] };
        native.Fields["m_extraHostIds@2"] = 17;
        native.Fields["160:m_flags"] = 3;
        native.Doubles.Add((height, 4.5));
        native.NamedParams.Add(new(fireRating, "2 h", 0, 0, 0, false, false));
        var document = new Element { Id = 10 };
        var scene = new Element { Id = 10 };

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [document] }, state);
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [scene] }, state, sceneOnly: true);

        Assert.Equal(document.ReadParameters.Select(p => (p.Id, p.StorageType, p.Value)),
            scene.ReadParameters.Select(p => (p.Id, p.StorageType, p.Value)));
        Assert.Equal(4.5, Value(scene, height));
        Assert.Equal("2 h", Value(document, fireRating));
        Assert.Equal([height, fireRating], document.NativeStoredParameterIds);
        Assert.Equal([17], document.ExtraHostIds);
        Assert.NotNull(document.NativeListFields);
        Assert.Null(scene.NativeParameterStoreIds);
        Assert.Null(scene.NativeStoredParameterIds);
        Assert.Null(scene.ExtraHostIds);
        Assert.Null(scene.NativeListFields);
        Assert.Null(scene.NativeCellClasses);
    }

    [Theory]
    [InlineData(true, "60 MIN")]
    [InlineData(false, "45 MIN")]
    public void SymbolFireRatingUsesOnlyTypeScopedNamedRows(bool instance, string expected)
    {
        const int rating = -1001206;
        var state = new ParsingState();
        state.ElemClassIdx[10] = 1829;
        var native = state.NativeParams[10] = new TfBlockDeserializer.NativeParams();
        native.Strings.Add((rating, "60 MIN"));
        native.NamedParams.Add(new(rating, "45 MIN", 0, 0, 0, instance, false));
        var symbol = new Element { Id = 10 };

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [symbol] }, state);

        var parameter = Assert.Single(symbol.ReadParameters, p => p.Id == rating);
        Assert.Equal(expected, parameter.Value);
        Assert.True(parameter.HasRevitValue);
    }

    [Fact]
    public void NativeHostsKeepSeparateNumericallyOrderedListsWithSparseIndices()
    {
        var state = new ParsingState();
        var native = state.NativeParams[1] = new TfBlockDeserializer.NativeParams();
        native.Fields["m_extraHostIds@10"] = 20;
        native.Fields["m_explicitHostIds@3"] = -1;
        native.Fields["m_extraHostIds@2"] = 17;
        native.Fields["m_explicitHostIds@0"] = 14;
        native.Fields["m_extraHostIdsOther"] = 99;
        var element = new Element { Id = 1 };
        var info = new RevitFileInfo { Elements = [element] };
        ElementBuilder.ApplyNativeParams(info, state);
        Assert.Equal([17, 20], element.ExtraHostIds);
        Assert.Equal([14, -1], element.ExplicitHostIds);
        native.Fields.Clear();
        ElementBuilder.ApplyNativeParams(info, state);
        Assert.Null(element.ExtraHostIds);
        Assert.Null(element.ExplicitHostIds);
    }

    [Fact]
    public void NativeParameterIndexKeepsFirstMatchAndEachElementsStoreIds()
    {
        const int height = -1001300, namedOnly = -1001206;
        var first = new Parameter { Id = height };
        var duplicate = P(height, StorageType.Double, 9.0);
        var one = new Element { Id = 10, Parameters = [first, duplicate] };
        var two = new Element { Id = 11 };
        var state = new ParsingState();
        var nativeOne = state.NativeParams[10] = new TfBlockDeserializer.NativeParams();
        nativeOne.Doubles.Add((height, 4.5));
        nativeOne.NamedParams.Add(new(namedOnly, "2 h", 0, 0, 0, false, false));
        var nativeTwo = state.NativeParams[11] = new TfBlockDeserializer.NativeParams();
        nativeTwo.Doubles.Add((height, 8.0));

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [one, two] }, state);

        Assert.Equal(4.5, first.Value);
        Assert.Equal(9.0, duplicate.Value);
        Assert.Equal(8.0, Value(two, height));
        Assert.Equal([height], one.NativeParameterStoreIds);
        Assert.Equal([height, namedOnly], one.NativeStoredParameterIds);
        Assert.Equal([height], two.NativeStoredParameterIds);
    }


    private static void Prune(RevitFileInfo info, IReadOnlyDictionary<uint, ushort> classes, bool paged)
    {
        using var stream = new MemoryStream();
        var effects = paged ? new NativeTableEffectsScratch(new PartitionChunks.Backing(stream)) : null;
        if (effects != null)
        {
            foreach (var element in info.Elements)
            {
                effects.Archive(element);
                Assert.Null(element.NativeTableAddedParams);
            }
        }
        ElementBuilder.PruneNativeFieldTableOutsideDomains(info, classes, effectsScratch: effects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParameterCreatedByTheTable_IsRemovedOutsideItsDomains_AndKeptInsideThem(bool paged)
    {
        var inside = new Element { Id = 1, CategoryId = -2000011 };
        inside.Parameters.Add(P(-1006000, StorageType.Integer, 5));
        inside.NativeTableAddedParams = [new(-1006000, ["10/-2000011"], StorageType.Integer, 5, false, new(Created: true))];
        var wrongCategory = new Element { Id = 2, CategoryId = -2000023 };
        wrongCategory.Parameters.Add(P(-1006000, StorageType.Integer, 5));
        wrongCategory.NativeTableAddedParams = [new(-1006000, ["10/-2000011"], StorageType.Integer, 5, false, new(Created: true))];
        var classWide = new Element { Id = 3, CategoryId = -2000023 };
        classWide.Parameters.Add(P(-1006000, StorageType.Integer, 5));
        classWide.NativeTableAddedParams = [new(-1006000, ["10"], StorageType.Integer, 5, false, new(Created: true))];
        var info = new RevitFileInfo { Elements = [inside, wrongCategory, classWide] };

        Prune(info, Classes((1, 10), (2, 10), (3, 10)), paged);

        Assert.Equal(5, Value(inside, -1006000));
        Assert.Null(Value(wrongCategory, -1006000));
        Assert.Equal(5, Value(classWide, -1006000));
        Assert.Null(inside.NativeTableAddedParams);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void FamilyFlag_KeepsItsRow_OfAFileReadByItsOwnSchema_WhateverCategoryTheReferencesLedTo(bool ownSchema, bool kept)
    {
        // Class 1772 is a family; its rows were verified on -2000700 and on no category.
        var guessed = new Element { Id = 1, CategoryId = -2001140 };
        guessed.Parameters.Add(P(-1012834, StorageType.Integer, 0));
        guessed.NativeTableAddedParams = [new(-1012834, ["1772/-2000700", "1772/None"], StorageType.Integer, 0, false, new(Created: true))];
        var none = new Element { Id = 2 };
        none.Parameters.Add(P(-1012834, StorageType.Integer, 0));
        none.NativeTableAddedParams = [new(-1012834, ["1772/-2000700"], StorageType.Integer, 0, false, new(Created: true))];
        var other = new Element { Id = 3, CategoryId = -2001140 };
        other.Parameters.Add(P(-1006000, StorageType.Integer, 5));
        other.NativeTableAddedParams = [new(-1006000, ["10/-2000011"], StorageType.Integer, 5, false, new(Created: true))];

        ElementBuilder.PruneNativeFieldTableOutsideDomains(new RevitFileInfo { Elements = [guessed, none, other] },
            Classes((1, 1772), (2, 1772), (3, 10)), ownSchema: ownSchema);

        Assert.Equal(kept, Value(guessed, -1012834) != null);
        // an element without a category keeps its own domain: only the None row lists would apply
        Assert.Null(Value(none, -1012834));
        // any other class keeps the category it has
        Assert.Null(Value(other, -1006000));
    }

    [Fact]
    public void FamilyFlag_OfTheCategoryTheReferencesLedTo_KeepsItsRowToo()
    {
        // a row verified for some categories and not for the one the other flags of a family were verified on
        var family = new Element { Id = 1, CategoryId = -2000150 };
        family.Parameters.Add(P(-1012843, StorageType.Integer, 1));
        family.NativeTableAddedParams = [new(-1012843, ["1772/-2000150"], StorageType.Integer, 1, false, new(Created: true))];

        ElementBuilder.PruneNativeFieldTableOutsideDomains(new RevitFileInfo { Elements = [family] }, Classes((1, 1772)), ownSchema: true);

        Assert.Equal(1, Value(family, -1012843));
    }

    [Fact]
    public void ACategoryGuessedFromTheFamily_DoesNotHideTheRowsOfTheCategoryTheElementEndsUpWith()
    {
        Element Style(params string[] domains)
        {
            var style = new Element { Id = 1, CategoryId = -2000510 };
            style.Parameters.Add(P(-1006512, StorageType.String, "EQ"));
            style.NativeTableAddedParams = [new(-1006512, domains, StorageType.String, "EQ", false, new(Created: true))];
            return style;
        }
        var withoutCategory = Style("174/None");
        ElementBuilder.PruneNativeFieldTableOutsideDomains(new RevitFileInfo { Elements = [withoutCategory] }, Classes((1, 174)), ownSchema: true, withoutGuess: _ => null);
        Assert.Equal("EQ", Value(withoutCategory, -1006512));

        var guessedRow = Style("174/-2000510"); // a row of the guessed category still applies
        ElementBuilder.PruneNativeFieldTableOutsideDomains(new RevitFileInfo { Elements = [guessedRow] }, Classes((1, 174)), ownSchema: true, withoutGuess: _ => null);
        Assert.Equal("EQ", Value(guessedRow, -1006512));

        var elsewhere = Style("174/-2000150");
        ElementBuilder.PruneNativeFieldTableOutsideDomains(new RevitFileInfo { Elements = [elsewhere] }, Classes((1, 174)), ownSchema: true, withoutGuess: _ => null);
        Assert.Null(Value(elsewhere, -1006512));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverwrittenValue_IsGivenBack_WhenNoRowAppliesToTheFinalDomain(bool paged)
    {
        var element = new Element { Id = 1, CategoryId = -2000023 };
        element.Parameters.Add(P(-1006001, StorageType.String, "wrong"));
        string original = new string('x', 40_000) + '\ud800';
        element.NativeTableAddedParams = [new(-1006001, ["10/-2000011"], StorageType.String, "wrong", false,
            new(false, StorageType.String, original))];

        Prune(new RevitFileInfo { Elements = [element] }, Classes((1, 10)), paged);

        Assert.Equal(original, Value(element, -1006001));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaterPassValue_IsNotTouched(bool paged)
    {
        var element = new Element { Id = 1, CategoryId = -2000023 };
        element.Parameters.Add(P(-1006001, StorageType.String, "decided later"));
        element.NativeTableAddedParams = [new(-1006001, ["10/-2000011"], StorageType.String, "table", false,
            new(false, StorageType.String, "original"))];

        Prune(new RevitFileInfo { Elements = [element] }, Classes((1, 10)), paged);

        Assert.Equal("decided later", Value(element, -1006001));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InDomainRow_WinsOverALaterOutOfDomainRow(bool paged)
    {
        var element = new Element { Id = 1, CategoryId = -2000011 };
        element.Parameters.Add(P(-1006002, StorageType.String, ""));
        element.NativeTableAddedParams =
        [
            new(-1006002, ["10/-2000011"], StorageType.String, "450x200", false),
            new(-1006002, ["10/-2000016"], StorageType.String, "", false),
        ];

        Prune(new RevitFileInfo { Elements = [element] }, Classes((1, 10)), paged);

        Assert.Equal("450x200", Value(element, -1006002));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlyFinalSceneCategoriesCanSkipTheNativeEditArchive(bool sceneOnly, bool deferZeroIds)
    {
        const int tick = -1006445, inside = -2000150, outside = -2000575;
        var state = new ParsingState();
        var created = new Element { Id = 10, CategoryId = outside };
        var overwritten = new Element { Id = 11, CategoryId = outside, Parameters = [P(tick, StorageType.ElementId, 37)] };
        var kept = new Element { Id = 12, CategoryId = inside };
        var info = new RevitFileInfo { Elements = [created, overwritten, kept] };
        foreach (var element in info.Elements)
        {
            uint id = (uint)element.Id;
            state.ElemClassIdx[id] = 174;
            state.CurrentFramedCategories[id] = element.CategoryId;
            var native = state.NativeParams[id] = new TfBlockDeserializer.NativeParams();
            native.Fields["174:m_centerlineTickMarkStyleId"] = -2;
        }

        using var stream = new MemoryStream();
        var effects = new NativeTableEffectsScratch(new PartitionChunks.Backing(stream));
        ElementBuilder.ApplyNativeParams(info, state, deferZeroElementIds: deferZeroIds, effectsScratch: effects, sceneOnly: sceneOnly);
        ElementBuilder.PruneNativeFieldTableOutsideDomains(info, state.ElemClassIdx, effectsScratch: effects);

        bool early = sceneOnly && deferZeroIds && Environment.GetEnvironmentVariable("RVTIO_TRACE_ID") == null;
        Assert.Equal(early, stream.Length == 0);
        Assert.DoesNotContain(created.Parameters, p => p.Id == tick);
        Assert.Equal(37, Value(overwritten, tick));
        Assert.Equal(-2, Value(kept, tick));
        Assert.All(info.Elements, e => Assert.Null(e.NativeTableAddedParams));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(-2000575)]
    public void UnresolvedAndReassignedCategoriesWaitToCheckTheDomain(int? category)
    {
        const int tick = -1006445, inside = -2000150;
        var state = new ParsingState();
        state.ElemClassIdx[10] = 174;
        var native = state.NativeParams[10] = new TfBlockDeserializer.NativeParams();
        native.Fields["174:m_centerlineTickMarkStyleId"] = -2;
        if (category == -2000575) state.CurrentFramedCategories[10] = inside;
        var element = new Element { Id = 10, CategoryId = category };
        var info = new RevitFileInfo { Elements = [element] };
        using var stream = new MemoryStream();
        var effects = new NativeTableEffectsScratch(new PartitionChunks.Backing(stream));
        ElementBuilder.ApplyNativeParams(info, state, deferZeroElementIds: true, effectsScratch: effects, sceneOnly: true);
        element.CategoryId = inside;
        ElementBuilder.PruneNativeFieldTableOutsideDomains(info, state.ElemClassIdx, effectsScratch: effects);
        Assert.True(stream.Length > 0);
        Assert.Equal(-2, Value(element, tick));
    }

    [Fact]
    public void RepeatedNativePassKeepsFirstSnapshotUntilAnExplicitStoreTakesOver()
    {
        const int tick = -1006445;
        const int outsideTickDomain = -2000575;
        var created = new Element { Id = 10, CategoryId = outsideTickDomain };
        var original = new Parameter { Id = tick, StorageType = StorageType.None, HasNoRevitValue = true };
        var overwritten = new Element { Id = 11, CategoryId = outsideTickDomain, Parameters = [original] };
        var stored = new Element { Id = 12, CategoryId = outsideTickDomain };
        var info = new RevitFileInfo { Elements = [created, overwritten, stored] };
        var state = new ParsingState();
        foreach (var element in info.Elements)
        {
            state.ElemClassIdx[(uint)element.Id] = 174;
            var native = state.NativeParams[(uint)element.Id] = new TfBlockDeserializer.NativeParams();
            native.Fields["174:m_centerlineTickMarkStyleId"] = 25;
        }

        ElementBuilder.ApplyNativeParams(info, state);
        Assert.Single(stored.Parameters, p => p.Id == tick).Value = null;
        state.NativeParams[12].ElementIds.Add((tick, 42));
        ElementBuilder.ApplyNativeParams(info, state);
        Assert.All(info.Elements, e => Assert.Equal(25, Value(e, tick)));
        ElementBuilder.PruneNativeFieldTableOutsideDomains(info, state.ElemClassIdx);

        Assert.DoesNotContain(created.Parameters, p => p.Id == tick);
        Assert.Same(original, Assert.Single(overwritten.Parameters, p => p.Id == tick));
        Assert.Null(original.Value);
        Assert.Equal(StorageType.None, original.StorageType);
        Assert.True(original.HasNoRevitValue);
        Assert.Equal(42, Value(stored, tick));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NegativeElementIdOptionInNativeFieldTable_IsKeptInDomain_AndPrunedOutsideDomain(bool paged)
    {
        var inDomain = new Element { Id = 10, CategoryId = -2000150 };
        var outOfDomain = new Element { Id = 11, CategoryId = -2000575 };
        var npIn = new TfBlockDeserializer.NativeParams();
        npIn.Fields["174:m_centerlineTickMarkStyleId"] = -2;
        var npOut = new TfBlockDeserializer.NativeParams();
        npOut.Fields["174:m_centerlineTickMarkStyleId"] = -2;

        using var partitionStream = new MemoryStream();
        using var sceneStream = new MemoryStream();
        var scratch = new SceneMeshScratch(sceneStream);
        var state = new ParsingState
        {
            KeepExportProvenance = !paged,
            Chunks = paged ? new PartitionChunks(new PartitionChunks.Backing(partitionStream)) : [],
            ArchiveSceneParameters = paged ? scratch.ArchiveParameters : null,
        };
        state.ElemClassIdx[10] = 174;
        state.ElemClassIdx[11] = 174;
        state.NativeParams[10] = npIn;
        state.NativeParams[11] = npOut;

        var info = new RevitFileInfo { Elements = [inDomain, outOfDomain] };
        ElementBuilder.PostProcess(info, state);
        if (paged) Assert.True(partitionStream.Length > 0);

        var keptParam = Assert.Single(inDomain.Parameters, p => p.Id == -1006445);
        Assert.Equal(-2, keptParam.Value);
        Assert.True(keptParam.HasRevitValue);

        Assert.DoesNotContain(outOfDomain.Parameters, p => p.Id == -1006445);
        string outJson = JsonSerializer.Serialize(new RevitFileInfo { Elements = [outOfDomain] });
        Assert.DoesNotContain("-1006445", outJson);
    }

    [Fact]
    public void UnsetClassifiedNonMinusOneFieldInNativeFieldTable_StillChecksDomains()
    {
        var inDomainTickZero = new Element { Id = 20, CategoryId = -2000150 };
        var outOfDomainTickZero = new Element { Id = 21, CategoryId = -2000575 };
        var inDomainHostMinusFour = new Element { Id = 22, CategoryId = -2000014 };
        var outOfDomainHostMinusFour = new Element { Id = 23, CategoryId = -2001330 };

        var np20 = new TfBlockDeserializer.NativeParams();
        np20.Fields["174:m_centerlineTickMarkStyleId"] = 0;
        var np21 = new TfBlockDeserializer.NativeParams();
        np21.Fields["174:m_centerlineTickMarkStyleId"] = 0;
        var np22 = new TfBlockDeserializer.NativeParams();
        np22.Fields["1795:m_hostId"] = -4;
        var np23 = new TfBlockDeserializer.NativeParams();
        np23.Fields["1795:m_hostId"] = -4;

        var state = new ParsingState();
        state.ElemClassIdx[20] = 174;
        state.ElemClassIdx[21] = 174;
        state.ElemClassIdx[22] = 1794;
        state.ElemClassIdx[23] = 1794;
        state.NativeParams[20] = np20;
        state.NativeParams[21] = np21;
        state.NativeParams[22] = np22;
        state.NativeParams[23] = np23;

        var info = new RevitFileInfo
        {
            Elements = [inDomainTickZero, outOfDomainTickZero, inDomainHostMinusFour, outOfDomainHostMinusFour],
        };
        ElementBuilder.PostProcess(info, state);

        var tickInDomain = Assert.Single(inDomainTickZero.Parameters, p => p.Id == -1006445);
        Assert.Equal(0, tickInDomain.Value);
        Assert.True(tickInDomain.HasValue);
        Assert.False(tickInDomain.HasRevitValue);

        Assert.DoesNotContain(outOfDomainTickZero.Parameters, p => p.Id == -1006445);
        string outTickJson = JsonSerializer.Serialize(new RevitFileInfo { Elements = [outOfDomainTickZero] });
        Assert.DoesNotContain("-1006445", outTickJson);

        var hostInDomain = Assert.Single(inDomainHostMinusFour.Parameters, p => p.Id == -1002108);
        Assert.Equal(-4, hostInDomain.Value);
        Assert.True(hostInDomain.HasValue);
        Assert.False(hostInDomain.HasRevitValue);

        Assert.NotEqual(-4, Value(outOfDomainHostMinusFour, -1002108));
        var hostOutParam = outOfDomainHostMinusFour.Parameters.FirstOrDefault(p => p.Id == -1002108);
        if (hostOutParam != null)
            Assert.False(hostOutParam.HasRevitValue);
    }

    [Fact]
    public void ZeroProjectPhaseInNativeFields_HasRevitValueTrue_WhileUnsetZeroInSameModelStaysFalse()
    {
        var phaseZero = new Element
        {
            Id = 0,
            CategoryId = -2000112,
            Category = "OST_Phases",
            Name = "Phase 0",
        };
        var beam = new Element
        {
            Id = 10,
            CategoryId = -2001320,
            Category = "OST_StructuralFraming",
            Name = "Beam",
            References = [0],
            Parameters =
            [
                new Parameter { Id = 999002, StorageType = StorageType.ElementId, Value = 7 },
            ],
        };
        var info = new RevitFileInfo
        {
            Elements = [phaseZero, beam],
        };
        var np = new TfBlockDeserializer.NativeParams();
        np.Fields["m_createdPhaseId"] = 0;
        np.Fields["m_demolishedPhaseId"] = 0;
        np.ElementIds.Add((-1012100, 0)); // PHASE_CREATED = ProjectPhase 0
        np.ElementIds.Add((-1012101, 0)); // PHASE_DEMOLISHED = ProjectPhase 0
        np.ElementIds.Add((-1002050, 0)); // ELEM_TYPE_PARAM = 0 (unset; target 0 is a phase, not a type)
        np.ElementIds.Add((-1002108, 0)); // HOST_ID_PARAM = 0 (unhosted)
        np.ElementIds.Add((999001, 0));    // arbitrary unset ElementId = 0
        np.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(999002, null, 0, 0, 0, true, false)); // unset named ElementId = 0

        var state = new ParsingState();
        state.ElemClassIdx[0] = 3065;
        state.NativeParams[10] = np;
        state.NativeParamsFromRootClass.Add(10);

        ElementBuilder.PostProcess(info, state);

        var phaseCreated = beam.Parameters.Single(p => p.Id == -1012100);
        var phaseDemolished = beam.Parameters.Single(p => p.Id == -1012101);
        var unsetType = beam.Parameters.Single(p => p.Id == -1002050);
        var unsetHost = beam.Parameters.Single(p => p.Id == -1002108);
        var unsetZero = beam.Parameters.Single(p => p.Id == 999001);
        var unsetNamedZero = beam.Parameters.Single(p => p.Id == 999002);

        Assert.True(phaseCreated.HasRevitValue);
        Assert.Equal(0, phaseCreated.Value);
        Assert.True(phaseDemolished.HasRevitValue);
        Assert.Equal(0, phaseDemolished.Value);
        Assert.False(unsetType.HasRevitValue);
        Assert.False(unsetHost.HasRevitValue);
        Assert.False(unsetZero.HasRevitValue);
        Assert.False(unsetNamedZero.HasRevitValue);

        // Older 32-bit phase-0 files store phase 0 in ProjectPhaseOrderSource without an Element { Id = 0 } row.
        var legacyBeam = new Element
        {
            Id = 10,
            CategoryId = -2001320,
            Category = "OST_StructuralFraming",
            Name = "Beam",
            References = [0],
        };
        var legacyInfo = new RevitFileInfo { Elements = [legacyBeam] };
        var legacyNp = new TfBlockDeserializer.NativeParams();
        legacyNp.Fields["m_createdPhaseId"] = 0;
        legacyNp.ElementIds.Add((-1012100, 0));
        legacyNp.ElementIds.Add((999001, 0));
        var legacyState = new ParsingState
        {
            ProjectPhaseOrderSource = (1, [0, 2]),
        };
        legacyState.NativeParams[10] = legacyNp;
        legacyState.NativeParamsFromRootClass.Add(10);

        ElementBuilder.PostProcess(legacyInfo, legacyState);

        var legacyPhase = legacyBeam.Parameters.Single(p => p.Id == -1012100);
        var legacyUnsetZero = legacyBeam.Parameters.Single(p => p.Id == 999001);
        Assert.True(legacyPhase.HasRevitValue);
        Assert.False(legacyUnsetZero.HasRevitValue);

        var legacyDoc = RvtDocument.FromInfo(legacyInfo);
        Assert.True(legacyDoc.GetElement(10)!.Parameters.Single(p => p.Id == -1012100).HasRevitValue);
        Assert.False(legacyDoc.GetElement(10)!.Parameters.Single(p => p.Id == 999001).HasRevitValue);
    }
}
