using System.Reflection;
using System.Runtime.CompilerServices;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class NativeParameterStoreTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SystemAndConnectorPassesKeepIndependentFieldsAndClearReplacedConnections(bool archived)
    {
        using var scratch = new MemoryStream();
        var state = new ParsingState { NativeParams = new(archived ? new PartitionChunks.Backing(scratch) : null) };
        var system = new Element { Id = 1 };
        var zone = new Element { Id = 2 };
        var space = new Element { Id = 3 };
        var curve = new Element { Id = 4 };
        var fitting = new Element { Id = 5 };
        var info = new RevitFileInfo { Elements = [system, zone, space, curve, fitting] };
        var store = state.NativeParams;
        store[1] = new() { StringFields = { ["3170:m_strName"] = "Supply" } };
        store[2] = new() { Fields = { ["4215:m_bDefault"] = 0 } };
        store[3] = new() { Fields = { ["3471:m_zoneElementId"] = 2 } };
        store[4] = new() { Fields = { ["1219:m_idSystemType"] = 9 } };
        state.ElemClassIdx[5] = 1794;
        store[5] = new() { Fields = { ["771#0:m_nIndex"] = 7, ["771#0:m_mode"] = 1, ["2381#0:m_eDirection"] = 2 } };

        ElementBuilder.ApplyMepSystemParams(info, state, null);
        ElementBuilder.ApplyConnectorGraph(info, state);

        Assert.Equal(("Supply", 0), system.SerializedMepSystem);
        Assert.False(zone.SerializedZoneIsDefault);
        Assert.Equal(2, space.SerializedSpaceZoneId);
        Assert.Equal(9, curve.SerializedCurveSystemTypeId);
        Assert.Null(curve.SerializedConnectorGraph);
        Assert.Equal(2, Assert.Single(fitting.SerializedMepConnectors!).Direction);
        Assert.Equal(7, Assert.Single(fitting.SerializedConnectorGraph!).Index);
        Assert.Equal(1, Assert.Single(fitting.SerializedConnectorModes!));
        Assert.Single(fitting.SerializedConnectorSystems!);

        store[4] = new() { Fields = { ["3190:m_basicSystemType"] = 1 } };
        store[5] = new();
        Assert.True(store.TryGetValueHaving(4, NativeParameterStore.Features.MepSystem, out _));
        Assert.Equal(!archived, store.TryGetValueHaving(4, NativeParameterStore.Features.ConnectorGraph, out _));
        Assert.Equal(!archived, store.TryGetValueHaving(5, NativeParameterStore.Features.MepSystem, out _));
        ElementBuilder.ApplyMepSystemParams(info, state, null);
        Assert.Null(fitting.SerializedMepConnectors);
        ElementBuilder.ApplyConnectorGraph(info, state);
        Assert.Null(curve.SerializedCurveSystemTypeId);
        Assert.Null(fitting.SerializedConnectorGraph);
        Assert.Null(fitting.SerializedConnectorSystems);
        Assert.Null(fitting.SerializedConnectorModes);
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(-5)]
    [InlineData(1000)]
    public void ARecordCountThatTheScratchRecordCannotHoldIsRejectedBeforeItAllocates(int count)
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var parameters = new TfBlockDeserializer.NativeParams();
        parameters.ElementIds.Add((0x1234567, 0x2345678));
        store[1] = parameters;
        // The record starts with the count of its element ids, then the id and the value.
        byte[] pair = [.. BitConverter.GetBytes(0x1234567), .. BitConverter.GetBytes(0x2345678)];
        byte[] bytes = scratch.ToArray();
        int at = bytes.AsSpan().IndexOf(pair) - sizeof(int);
        Assert.True(at >= 0);
        Assert.Equal(1, BitConverter.ToInt32(bytes, at));
        scratch.Position = at;
        scratch.Write(BitConverter.GetBytes(count));

        Assert.Throws<InvalidDataException>(() => store[1]);
    }

    [Fact]
    public void ArchivedFamilyMepIncludesSystemFieldsAndIndependentConnectorInputs()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new() { StringFields = { ["3170:m_strName"] = "Supply" } };
        store[2] = new() { Fields = { ["3190:m_basicSystemType"] = 0 } };
        store[3] = new() { Fields = { ["4215:m_bDefault"] = 0 } };
        store[4] = new() { Fields = { ["3471:m_zoneElementId"] = 3 } };
        store[5] = new() { Fields = { ["771#0:m_nIndex"] = 0 } };
        store[6] = new() { Fields = { ["2381#0:m_idSystem"] = -1 } };
        store[7] = new() { Fields = { ["2382#0:m_idSystem"] = 1 } };
        store[8] = new() { Fields = { ["m_famId"] = 9 } };
        store[9] = new();

        Assert.Equal(new uint[] { 1, 2, 3, 4, 5, 6, 7 },
            store.Having(NativeParameterStore.Features.FamilyMep).Select(entry => entry.Key));
        Assert.Equal(new uint[] { 1, 2, 3, 4 },
            store.Having(NativeParameterStore.Features.MepSystem).Select(entry => entry.Key));
    }

    [Fact]
    public void ArchivedFamilyFieldsAreFoundWithoutDecodingTheOtherRecords()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new() { Fields = { ["1773:m_categoryId"] = -1 } };
        store[2] = new() { Fields = { ["1829:m_familyId"] = 0 } };
        store[3] = new() { Fields = { ["m_familyId"] = 1 } };
        store[4] = new();

        Assert.Equal([1u], store.Having(NativeParameterStore.Features.FamilyCategory).Select(entry => entry.Key));
        Assert.Equal([2u], store.Having(NativeParameterStore.Features.SymbolFamily).Select(entry => entry.Key));
        store[1] = new();
        Assert.Empty(store.Having(NativeParameterStore.Features.FamilyCategory));
    }

    // The store asks HasViewData first, so a member that only one of the two lists names would be lost.
    [Fact]
    public void EveryMemberOfTheViewDataIsNoticed()
    {
        int members = 0;
        foreach (var property in typeof(TfBlockDeserializer.NativeParams).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (property.SetMethod == null || property.GetIndexParameters().Length != 0) continue;
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object value = type == typeof(string) ? "" : type == typeof(bool) ? true
                : type.IsArray ? Array.CreateInstance(type.GetElementType()!, 0)
                : type.IsInterface ? Array.CreateInstance(type.GetGenericArguments()[0], 0)
                : RuntimeHelpers.GetUninitializedObject(type);
            var record = new TfBlockDeserializer.NativeParams();
            property.SetValue(record, value);
            var view = TfBlockDeserializer.NativeParams.ViewData.Of(record);
            Assert.Equal(record.HasViewData, view != null);
            if (view == null) continue;
            members++;
            var copy = new TfBlockDeserializer.NativeParams();
            view.CopyTo(copy);
            Assert.Equal(value, property.GetValue(copy));
        }
        var listed = (Array)typeof(TfBlockDeserializer.NativeParams).GetField("ViewMembers", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.Equal(listed.Length, members);
    }

    [Fact]
    public void ArchivedCompactFieldsReuseTheLayoutAndRestoreIndependentValues()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var layouts = new NativeFieldLayouts();
        var original = new TfBlockDeserializer.NativeParams
        {
            ElementIds = { (1, 11) }, Ints = { (2, 12) },
            Fields = { ["z"] = int.MinValue, ["m_famId"] = 13, ["a"] = int.MaxValue },
            DoubleFields = { ["z"] = 4.25 }, StringFields = { ["a"] = "имя" },
            PhaseStatusPresentation = [2, 3],
        }.Stored(layouts);
        store[1] = original;
        original.Fields["z"] = 55;
        store[2] = original;

        var first = store[1];
        Assert.True(first.Fields.IsCompact);
        Assert.Same(original.Fields.Layout, first.Fields.Layout);
        Assert.Same(first.Fields.Layout, store[2].Fields.Layout);
        Assert.Equal(new[] { "z", "m_famId", "a" }, first.Fields.Keys);
        Assert.Equal(int.MinValue, first.Fields["z"]);
        Assert.Equal(55, store[2].Fields["z"]);
        Assert.Equal(4.25, first.DoubleFields["z"]);
        Assert.Equal("имя", first.StringFields["a"]);
        Assert.Equal(original.PhaseStatusPresentation, first.PhaseStatusPresentation);
        first.Fields["m_famId"] = 0;
        first.Fields.Add("extra", 1);
        Assert.False(first.Fields.IsCompact);
        Assert.Equal(13, store[1].Fields["m_famId"]);
        Assert.False(store[1].Fields.ContainsKey("extra"));
        var references = new List<long>();
        store.VisitProjectReferences(1, references.Add);
        Assert.Equal(new long[] { 11, 12, int.MinValue, 13, int.MaxValue }, references);
        Assert.Equal(new uint[] { 1, 2 }, store.Having(NativeParameterStore.Features.FamilyMember).Select(pair => pair.Key));
    }

    [Fact]
    public void ScratchCanReplaceAnEmptyLayoutWithUncompactedFieldsAndBack()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var layouts = new NativeFieldLayouts();
        var empty = new TfBlockDeserializer.NativeParams { Strings = { (3, "tail") } }.Stored(layouts);
        store[1] = empty;
        Assert.Same(NativeFieldLayout.Empty, store[1].Fields.Layout);
        Assert.Equal("tail", store[1].Strings[0].Value);
        var sparse = new TfBlockDeserializer.NativeParams { Fields = { ["kept"] = 9, ["removed"] = 8 } };
        sparse.Fields.Remove("removed");
        store[1] = sparse.Stored(layouts);
        Assert.False(store[1].Fields.IsCompact);
        Assert.Equal(9, store[1].Fields["kept"]);
        var references = new List<long>();
        store.VisitProjectReferences(1, references.Add);
        Assert.Equal(new long[] { 9 }, references);
        store[1] = empty;
        Assert.Empty(store[1].Fields);
        store.VisitProjectReferences(1, _ => throw new InvalidOperationException("Unexpected empty-layout reference."));
    }
    [Fact]
    public void TemporaryReadReturnsTheStoredBytesWithoutTakingACachePlace()
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        byte[] first = Enumerable.Range(0, 40_000).Select(value => (byte)value).ToArray();
        byte[] big = Enumerable.Range(0, 300_000).Select(value => (byte)(value * 7)).ToArray();
        byte[] second = Enumerable.Range(0, 100).Select(value => (byte)(255 - value)).ToArray();
        var large = backing.Add(first);
        var small = backing.Add(second);
        var empty = backing.Add([]);
        var beyond = backing.Add(big);

        Assert.True(backing.ReadTemporarily(large).SequenceEqual(first));
        Assert.True(backing.ReadTemporarily(small).SequenceEqual(second));
        Assert.True(backing.ReadTemporarily(empty).IsEmpty);
        Assert.True(backing.ReadTemporarily(beyond).SequenceEqual(big));
        // A chunk that was read as an array is served from the cache and gives the same bytes.
        Assert.Equal(second, backing.Read(small));
        Assert.True(backing.ReadTemporarily(small).SequenceEqual(second));
        Assert.True(backing.ReadTemporarily(large).SequenceEqual(first));
        // The chunk read last is not read again; another chunk replaces it.
        Assert.True(backing.ReadTemporarily(large).SequenceEqual(first));
        Assert.True(backing.ReadTemporarily(small).SequenceEqual(second));
    }
    [Fact]
    public void ScratchRoundTripPreservesOrderedValuesFlagsAndTypedEntities()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        const string unpairedSurrogate = "\uD800";
        var parameter = new TfBlockDeserializer.NativeParams
        {
            RootParameterStoresComplete = true,
            TailWalkComplete = true,
            CellClasses = [17, 17, 42],
            PhaseStatusPresentation = [0, 2, 1, 1],
            RoofExtrusionFaceTags = [],
            ExtensibleStorage = [new ExtensibleStorageEntity(Guid.Empty, "schema", new Dictionary<string, object?>
                { ["value"] = 7 })],
            Doubles = { (1, -0.0), (1, double.NaN) },
            Ints = { (2, int.MinValue) },
            Strings = { (2, unpairedSurrogate), (2, "") },
            ElementIds = { (3, -1) },
            Fields = { ["count"] = 6 },
            DoubleFields = { ["length"] = double.PositiveInfinity },
            StringFields = { ["name"] = "Клапан" },
            NamedParams = { new(1, null, 1.5, -1, 3, true, false), new(2, "", -3, 2, 1, false, true) },
            InlineNamedParams = { new(4, "nested", 2.5, -1, 0, false, true) },
        };
        store[5] = parameter;
        store[7] = new TfBlockDeserializer.NativeParams();

        Assert.True(store.TryGetValue(5, out var restored));
        Assert.NotSame(parameter, restored);
        Assert.True(restored.RootParameterStoresComplete);
        Assert.True(restored.TailWalkComplete);
        Assert.Equal(parameter.CellClasses, restored.CellClasses);
        Assert.Equal(parameter.PhaseStatusPresentation, restored.PhaseStatusPresentation);
        Assert.Empty(restored.RoofExtrusionFaceTags!);
        Assert.Same(parameter.ExtensibleStorage, restored.ExtensibleStorage);
        Assert.Equal(parameter.Doubles, restored.Doubles);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(restored.Doubles[0].Value));
        Assert.Equal(parameter.Ints, restored.Ints);
        Assert.Equal(parameter.Strings, restored.Strings);
        Assert.Equal(parameter.ElementIds, restored.ElementIds);
        Assert.Equal(parameter.Fields, restored.Fields);
        Assert.Equal(parameter.DoubleFields, restored.DoubleFields);
        Assert.Equal(parameter.StringFields, restored.StringFields);
        Assert.Equal(parameter.NamedParams, restored.NamedParams);
        Assert.Equal(parameter.InlineNamedParams, restored.InlineNamedParams);
        Assert.Equal(new uint[] { 5, 7 }, store.Select(entry => entry.Key));
        Assert.Null(store[7].CellClasses);
        Assert.Null(store[7].PhaseStatusPresentation);
        Assert.Null(store[7].RoofExtrusionFaceTags);
        Assert.False(store.TryGetValue(9, out _));
    }

    [Fact]
    public void ExtensibleStorageFollowsTheLastStoredValueOfItsRecord()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        IReadOnlyList<ExtensibleStorageEntity> entities =
            [new ExtensibleStorageEntity(Guid.Empty, "schema", new Dictionary<string, object?> { ["value"] = 7 })];
        store[5] = new TfBlockDeserializer.NativeParams { ExtensibleStorage = entities };
        store[6] = new TfBlockDeserializer.NativeParams { ExtensibleStorage = entities };
        Assert.Same(entities, store[5].ExtensibleStorage);

        store[5] = new TfBlockDeserializer.NativeParams();
        Assert.Null(store[5].ExtensibleStorage);
        Assert.Same(entities, store[6].ExtensibleStorage);

        store.Remove(6);
        store[6] = new TfBlockDeserializer.NativeParams();
        Assert.Null(store[6].ExtensibleStorage);

        // A record with view data keeps its entities beside it too.
        store[7] = new TfBlockDeserializer.NativeParams { ExtensibleStorage = entities, PlanNoteText = ("note", null) };
        Assert.Same(entities, store[7].ExtensibleStorage);
        Assert.Equal(("note", (double?)null), store[7].PlanNoteText);
        store.TrimExcess();
        Assert.Same(entities, store[7].ExtensibleStorage);
        Assert.Equal(new uint[] { 5, 6, 7 }, store.Select(entry => entry.Key));
    }

    private static NativeParameterStore StoreWithFeatures(bool archived, MemoryStream scratch)
    {
        var store = new NativeParameterStore(archived ? new PartitionChunks.Backing(scratch) : null);
        store[10] = new TfBlockDeserializer.NativeParams { Fields = { ["m_id"] = 10, ["m_famId"] = 4, ["4108:m_surfaces"] = 2 } };
        store[11] = new TfBlockDeserializer.NativeParams { Fields = { ["m_id"] = 11, ["m_famId"] = 0, ["1016:m_sectionViewType"] = 2 } };
        store[12] = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["m_id"] = 12, ["4108:m_surfaces"] = 4, ["1016:m_sectionViewType"] = 0, ["1990:m_attrId"] = 9,
                ["3669:m_stairsAttrVersion"] = 1, ["2391:m_drawHiddenLine"] = 1 },
        };
        store[13] = new TfBlockDeserializer.NativeParams { DoubleFields = { ["3934:m_headLocation@0"] = 1.5, ["2247:m_pos@0"] = 2 } };
        store[14] = new TfBlockDeserializer.NativeParams { ViewDesignOptions = [], ViewFilters = [], PlanNoteText = ("note", 12) };
        store[15] = new TfBlockDeserializer.NativeParams { Fields = { ["3702:m_stairsLinkElementId"] = 3, ["693:m_roomColorScheme"] = -1,
            ["2140:m_halftoneBrightness"] = 30 } };
        store[16] = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["m_famId"] = 4 }, DimensionLine = ([0, 0, 0], [1, 0, 0]), DimensionReferences = [], DimensionValues = [],
            SiteContours = [], ViewHiddenElements = [1], ViewDesignOptions = [(1, 2)], ViewDrawOrder = [3], SpotPoint = [0, 0, 0],
        };
        return store;
    }

    // A record with view data keeps it in memory and the rest in scratch: a pass is given it only when it can have the features.
    [Theory]
    [InlineData((ulong)(NativeParameterStore.Features.FamilyMember), new uint[] { 10, 16 })]
    [InlineData((ulong)(NativeParameterStore.Features.DisplayStyle), new uint[] { 10, 12 })]
    [InlineData((ulong)(NativeParameterStore.Features.SectionViewType), new uint[] { 11, 12 })]
    [InlineData((ulong)(NativeParameterStore.Features.DisplayStyle | NativeParameterStore.Features.SectionViewType), new uint[] { 12 })]
    [InlineData((ulong)(NativeParameterStore.Features.SiteContours | NativeParameterStore.Features.ViewHiddenElements), new uint[] { 16 })]
    [InlineData((ulong)(NativeParameterStore.Features.ViewDesignOptions), new uint[] { 16 })]
    [InlineData((ulong)(NativeParameterStore.Features.ViewFilters), new uint[0])]
    [InlineData((ulong)(NativeParameterStore.Features.PlanTag), new uint[] { 12, 13 })]
    [InlineData((ulong)(NativeParameterStore.Features.ElevationMarker), new uint[] { 13 })]
    [InlineData((ulong)(NativeParameterStore.Features.PlanNote), new uint[] { 14 })]
    [InlineData((ulong)(NativeParameterStore.Features.StairPath | NativeParameterStore.Features.RoomColorScheme | NativeParameterStore.Features.Halftone), new uint[] { 15 })]
    [InlineData((ulong)(NativeParameterStore.Features.PlanDimension), new uint[] { 16 })]
    [InlineData((ulong)(NativeParameterStore.Features.LegacyStairType), new uint[] { 12 })]
    [InlineData((ulong)(NativeParameterStore.Features.MepHiddenLine), new uint[] { 12 })]
    [InlineData((ulong)(NativeParameterStore.Features.ViewDrawOrder | NativeParameterStore.Features.SpotCoordinate), new uint[] { 16 })]
    public void ARecordInScratchIsDecodedOnlyWhenItCanHaveTheFeaturesAPassLooksFor(ulong features, uint[] expected)
    {
        var required = (NativeParameterStore.Features)features;
        using var scratch = new MemoryStream();
        var store = StoreWithFeatures(archived: true, scratch);
        Assert.Equal(expected, store.Having(required).Select(entry => entry.Key));
        Assert.All(store.Having(required), entry => Assert.Equal(store[entry.Key].Fields.Count, entry.Value.Fields.Count));
        Assert.Equal([3], store[16].ViewDrawOrder!);
        Assert.Equal(("note", (double?)12), store[14].PlanNoteText);
    }

    [Fact]
    public void ARecordInMemoryIsAlwaysGivenToThePassThatTestsIt()
    {
        using var scratch = new MemoryStream();
        var store = StoreWithFeatures(archived: false, scratch);
        Assert.Equal(new uint[] { 10, 11, 12, 13, 14, 15, 16 }, store.Having(NativeParameterStore.Features.PlanDimension).Select(entry => entry.Key));
    }

    [Fact]
    public void TheFeaturesOfARecordFollowItsLastStoredValue()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams { Fields = { ["4108:m_surfaces"] = 2 } };
        store[2] = new TfBlockDeserializer.NativeParams { Fields = { ["4108:m_surfaces"] = 2 } };
        store[1] = new TfBlockDeserializer.NativeParams { Fields = { ["other"] = 2 } };
        Assert.Equal(new uint[] { 2 }, store.Having(NativeParameterStore.Features.DisplayStyle).Select(entry => entry.Key));
        store.Remove(2);
        Assert.Empty(store.Having(NativeParameterStore.Features.DisplayStyle));
    }
    [Fact]
    public void ScratchLeavesMissingTypedFieldsUnallocated()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var source = new TfBlockDeserializer.NativeParams { Fields = { ["integer"] = 14 } };
        store[1] = source;

        Assert.Null(source.CapturedDoubleFields);
        Assert.Null(source.CapturedStringFields);
        var restored = store[1];
        Assert.Equal(14, restored.Fields["integer"]);
        Assert.Null(restored.CapturedDoubleFields);
        Assert.Null(restored.CapturedStringFields);
    }

    [Fact]
    public void ScratchRejectsAnInvalidFieldNameIndexEncoding()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams { Fields = { ["field"] = 4 } };
        scratch.Position = 3 * sizeof(int); // Skip the reference, integer and named-field counts.
        scratch.Write([0xff, 0xff, 0xff, 0xff, 0xff]);

        Assert.Throws<InvalidDataException>(() => store[1]);
        Assert.Throws<InvalidDataException>(() => store.VisitProjectReferences(1, _ => { }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectReferencesPreserveIntegerFieldOrderWithoutUsingOtherParameterTypes(bool archived)
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(archived ? new PartitionChunks.Backing(scratch) : null);
        var indexedNames = new TfBlockDeserializer.NativeParams();
        for (int i = 0; i < 140; i++) indexedNames.Fields.Add($"field{i}", i);
        store[1] = indexedNames;
        store[2] = new TfBlockDeserializer.NativeParams
        {
            ElementIds = { (1, -1), (1, 91), (2, 91) },
            Ints = { (1, 501) },
            Strings = { (2, "unused") },
            Fields = { ["field139"] = 0, [new string('x', 513)] = 75, ["field1"] = -8 },
            DoubleFields = { ["noninteger"] = 63 },
        };

        var references = new List<long>();
        store.VisitProjectReferences(2, references.Add);
        store.VisitProjectReferences(3, references.Add);
        Assert.Equal([-1L, 91L, 91L, 501L, 0L, 75L, -8L], references);

        store[2] = new TfBlockDeserializer.NativeParams { ElementIds = { (7, 52) } };
        references.Clear();
        store.VisitProjectReferences(2, references.Add);
        Assert.Equal([52L], references);
    }

    [Fact]
    public void NestedProjectReferenceWalksKeepTheirValuesAndLeaveCachedPagesAlone()
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var page = backing.Add([42]);
        var cached = backing.Read(page);
        var store = new NativeParameterStore(backing);
        for (int i = 1; i <= 32; i++)
            store[(uint)i] = new TfBlockDeserializer.NativeParams { Ints = { (1, i), (2, -i) } };

        var references = new List<long>();
        store.VisitProjectReferences(1, value =>
        {
            references.Add(value);
            if (value == 1)
                for (uint owner = 2; owner <= 32; owner++)
                    store.VisitProjectReferences(owner, _ => { });
        });

        Assert.Equal([1L, -1L], references);
        Assert.Same(cached, backing.Read(page));
    }

    [Fact]
    public void ProjectReferencesCannotReadPastTheStoredRecord()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams();
        scratch.Position = 0;
        using var writer = new BinaryWriter(scratch);
        // The declared pairs alone fit, but the size of the count leaves the last pair incomplete.
        writer.Write(checked((int)scratch.Length / (2 * sizeof(int))));

        Assert.Throws<EndOfStreamException>(() => store.VisitProjectReferences(1, _ => { }));
    }

    [Fact]
    public void ScratchRecordKeepsTheBinaryWriterFormat()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["value"] = int.MinValue },
            RootParameterStoresComplete = true,
            Doubles = { (3, -0.0) },
            Strings = { (7, "\uD800") },
        };

        using var expected = new MemoryStream();
        using var writer = new BinaryWriter(expected);
        writer.Write(0); // element IDs
        writer.Write(0); // integer parameters
        writer.Write(1);
        writer.Write7BitEncodedInt(1); // first field name
        writer.Write(int.MinValue);
        writer.Write(true);
        writer.Write(false);
        writer.Write(-1); // cell classes
        writer.Write(-1); // roof face tags
        writer.Write(1);
        writer.Write(3);
        writer.Write(-0.0);
        writer.Write(1);
        writer.Write(7);
        NativeParameterStore.WriteString(writer, "\uD800");
        writer.Write(0); // double fields
        writer.Write(0); // string fields
        writer.Write(0); // named parameters
        writer.Write(0); // named parameters stored inline

        Assert.Equal(expected.ToArray(), scratch.ToArray());
    }

    [Fact]
    public void ScratchUpdateReplacesTheRecordWithoutChangingItsOrder()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[3] = new TfBlockDeserializer.NativeParams();
        store[5] = new TfBlockDeserializer.NativeParams();

        var record = store[3];
        record.Fields["m_dbViewTypeId"] = 7;
        store[3] = record;

        Assert.Equal(new uint[] { 3, 5 }, store.Keys);
        Assert.Equal(7, store[3].Fields["m_dbViewTypeId"]);
    }

    [Fact]
    public void DefiningGroupInstancesFollowsRecordReplacement()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        string field = NativeParameterStore.DefiningGroupInstanceField;
        store[1] = new TfBlockDeserializer.NativeParams { Fields = { [field] = 11 } };
        store[2] = new TfBlockDeserializer.NativeParams { Fields = { [field] = -1 } };
        store[3] = new TfBlockDeserializer.NativeParams { Fields = { [field] = 17 } };

        Assert.Equal(new[] { 11, 17 }, store.DefiningGroupInstances());

        store[1] = new TfBlockDeserializer.NativeParams();
        store[3] = new TfBlockDeserializer.NativeParams { Fields = { [field] = 21 } };
        Assert.Equal(21, Assert.Single(store.DefiningGroupInstances()));
        store.Clear();
        Assert.Empty(store.DefiningGroupInstances());
    }

    [Fact]
    public void ScratchUsesOneNameAcrossTypedFieldsAndPreservesLiteralNames()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        const string shared = "1333:m_definingGroupInstId";
        string literal = new string('x', 512) + "\uD800";
        store[1] = new TfBlockDeserializer.NativeParams
        {
            Fields = { [shared] = 6, [literal] = 7, [shared.ToUpperInvariant()] = 8 },
            DoubleFields = { [shared] = 1.25 },
            StringFields = { [shared] = "value" },
        };
        store[2] = new TfBlockDeserializer.NativeParams { Fields = { [shared] = 9 } };

        var restored = store[1];
        Assert.Equal(new[] { shared, literal, shared.ToUpperInvariant() }, restored.Fields.Keys);
        Assert.Equal(7, restored.Fields[literal]);
        Assert.Equal(1.25, restored.DoubleFields[shared]);
        Assert.Equal("value", restored.StringFields[shared]);
        Assert.Same(restored.Fields.Keys.First(), store[2].Fields.Keys.Single());
    }

    // The scratch layout names the fields it writes. A record that has any other field must not lose it.
    [Fact]
    public void ScratchKeepsEveryOptionalFieldOfARecord()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var properties = typeof(TfBlockDeserializer.NativeParams)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.SetMethod != null).ToList();
        var lost = new List<string>();
        var empty = new TfBlockDeserializer.NativeParams();
        for (int i = 0; i < properties.Count; i++)
        {
            var record = new TfBlockDeserializer.NativeParams();
            properties[i].SetValue(record, Sample(properties[i].PropertyType));
            store[(uint)i] = record;
            if (Equals(properties[i].GetValue(store[(uint)i]), properties[i].GetValue(empty)))
                lost.Add(properties[i].Name);
        }

        Assert.NotEmpty(properties);
        Assert.Empty(lost);
    }

    // A value of the type that differs from the one a new record holds.
    private static object Sample(Type type)
    {
        if (type == typeof(bool) || type == typeof(bool?)) return true;
        if (Nullable.GetUnderlyingType(type) is { } underlying) return RuntimeHelpers.GetUninitializedObject(underlying);
        if (type.IsArray) return Array.CreateInstance(type.GetElementType()!, 1);
        if (type.IsInterface) return Array.CreateInstance(type.GetGenericArguments()[0], 1);
        return type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type)!
            : RuntimeHelpers.GetUninitializedObject(type);
    }

    [Fact]
    public void ReusingBufferKeepsSmallRecordsShortAfterALargeRecord()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams();
        long emptySize = scratch.Length;
        string largeValue = new('а', 100_000);
        store[2] = new TfBlockDeserializer.NativeParams { Strings = { (10, largeValue) } };
        long largeEnd = scratch.Length;
        store[3] = new TfBlockDeserializer.NativeParams();

        Assert.Equal(emptySize, scratch.Length - largeEnd);
        Assert.Equal(largeValue, Assert.Single(store[2].Strings).Value);
        Assert.Empty(store[3].Strings);
    }
}
