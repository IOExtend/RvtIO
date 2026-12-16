using System.Text.Json;
using IOScene;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.ProjectElementsOnly"/>: of the ids the reader finds outside the element table, and of
/// the elements of the table that belong to the document of a loaded family, only those that an element of the project reaches
/// are built.</summary>
public class ProjectElementsOnlyOptionTests
{
    [Fact]
    public void SceneReadAsksForTheProjectOnly() =>
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).ProjectElementsOnly);

    /// <summary>A model with no record outside its element table is read the same with the option.</summary>
    [Fact]
    public void SyntheticModel_WithNothingOutsideTheTable_IsReadTheSame()
    {
        string path = TestFiles.Scratch($"project-elements-{Guid.NewGuid():N}.rvt");
        SpatialPhaseTests.WriteSyntheticNativeR22ModelWithPhaseZero(path);
        try
        {
            var all = new RvtFileReader().Read(path);
            var project = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true }).Read(path);

            Assert.NotEmpty(all.Elements);
            Assert.Equal(all.Elements.Select(Describe), project.Elements.Select(Describe));
        }
        finally { File.Delete(path); }
    }

    /// <summary>Of the records outside the table, the one an element of the table refers to is built, then the one that element
    /// refers to in its turn; the one nothing refers to is left out. The built ones follow the elements in id order.</summary>
    [Fact]
    public void Build_TakesOfTheRecordsOutsideTheTableOnlyThoseReferredTo_WaveByWave()
    {
        var state = new ParsingState();
        state.ElemTable[10] = 0;
        var elements = new List<Element> { new() { Id = 10, References = [42] } };
        var waves = new List<uint[]>();

        var leftOut = RvtFileReader.BuildReferredToOutsideTheTable(state, elements, [40, 41, 42], ids =>
        {
            waves.Add([.. ids]);
            // 42 refers to 40 and to an id that has no record
            return ids.Select(id => new Element { Id = (int)id, References = id == 42 ? [40, 99] : null });
        });

        Assert.Equal([[42u], [40u]], waves);
        Assert.Equal([10, 40, 42], elements.Select(element => element.Id));
        Assert.Equal([41u], leftOut);
    }

    /// <summary>The geometry of a record outside the table is decoded only once a kept block places it: the block of the
    /// element places one such record, nothing refers to the other.</summary>
    [Fact]
    public void Geometry_OfARecordOutsideTheTable_IsDecodedOnlyWhenSomethingKeptRefersToIt()
    {
        const uint Element = 10, Placed = 9988502, Unused = 77;
        byte[] block = ScaledInstanceComponentTests.SymbolBlock(); // one instance of the symbol 9988502
        uint size = BitConverter.ToUInt32(block, 8);
        var state = new ParsingState();
        state.ElemTable[Element] = 0;
        state.Records[Placed] = new ElementRecord { ElemId = Placed };
        state.Records[Unused] = new ElementRecord { ElemId = Unused };
        state.RecordsNotReferredTo = [Placed, Unused];
        state.CollectedGReps =
            [[new(block, Element, 0, size, false), new(block, Placed, 0, size, false), new(block, Unused, 0, size, false)], []];

        // the walk decodes the collected blocks: of the element, then of the record its block places
        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal([Element, Placed], state.GrepBlocks.Keys.Order());
        Assert.Equal([Unused], state.RecordsNotReferredTo);
        Assert.Null(state.CollectedGReps);
    }

    /// <summary>The same through the block scan and the walk of a stream that holds the three blocks: the scan collects them and
    /// decodes none, the walk decodes the block of the element and then the block of the record it places. The walk and the
    /// targeted scan both find the block of the record nothing refers to, and neither decodes it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlockScanAndWalk_LeaveTheGeometryOfARecordNothingRefersTo_Undecoded(bool overlapsTheWalk)
    {
        const uint Element = 10, Placed = 9988502, Unused = 77;
        static byte[] BlockOf(uint owner)
        {
            byte[] block = ScaledInstanceComponentTests.SymbolBlock(); // one instance of the symbol 9988502
            BitConverter.GetBytes(owner).CopyTo(block, 0);
            return block;
        }
        byte[] chunk = [.. BlockOf(Element), .. BlockOf(Placed), .. BlockOf(Unused)];
        var state = new ParsingState { AllKnownIds = [Element, Placed, Unused], Chunks = [chunk], NonRecordChunks = [chunk] };
        state.ElemTable[Element] = 0;
        state.Records[Placed] = new ElementRecord { ElemId = Placed };
        state.Records[Unused] = new ElementRecord { ElemId = Unused };
        state.RecordsNotReferredTo = [Placed, Unused];

        // a read without an observer lets the geometry of the scan overlap the walk: with the option nothing runs behind it
        var unreadable = new HashSet<BlockParser.GRepRange>();
        var behindTheWalk = overlapsTheWalk
            ? RvtFileReader.ParseBlocks(state, null, null, unreadable, overlapGeometry: true)
            : RvtFileReader.ParseBlocks(state, null);

        if (overlapsTheWalk) Assert.True(behindTheWalk!.IsCompletedSuccessfully);
        else Assert.Null(behindTheWalk);
        Assert.Empty(state.GrepBlocks);
        Assert.Equal(3, state.CollectedGReps!.Sum(pass => pass.Count(job => !job.IsFamilyCut)));

        RvtFileReader.RunTfStreamWalk(state, null, overlapsTheWalk ? unreadable : null, behindTheWalk);

        Assert.Equal([Element, Placed], state.GrepBlocks.Keys.Order());
        Assert.Equal([Unused], state.RecordsNotReferredTo);
        Assert.Null(state.CollectedGReps);
    }

    /// <summary>The elements of the table that belong to a family document are those whose own record names a family that
    /// says it is loaded, not modelled in place. An id outside the table is none, whatever its record says; the content of a
    /// family in place is the body of its instance, and a family that does not say which it is counts as one in place.</summary>
    [Fact]
    public void FamilyDocumentElements_AreTheElementsOfTheTableWhoseRecordNamesALoadedFamily()
    {
        const int Loaded = 500, InPlace = 600, Unknown = 700;
        var state = new ParsingState();
        foreach (uint id in new uint[] { 10, 11, 12, 13, 14, 15, Loaded, InPlace, Unknown }) state.ElemTable[id] = 0;
        state.NativeParams[Loaded] = Native(("1773:m_inPlace", 0));
        state.NativeParams[InPlace] = Native(("1773:m_inPlace", 1));
        state.NativeParams[Unknown] = Native(("m_famId", -1));
        state.NativeParams[10] = Native(("m_famId", Loaded));
        state.NativeParams[11] = Native(("m_famId", -1));
        state.NativeParams[12] = Native(("m_famId", 0));
        state.NativeParams[13] = Native(("m_masterSymbolId", Loaded));
        state.NativeParams[14] = Native(("m_famId", InPlace));
        state.NativeParams[15] = Native(("m_famId", Unknown));
        state.NativeParams[77] = Native(("m_famId", Loaded));

        Assert.Equal([KeyValuePair.Create(10u, Loaded)], RvtFileReader.FamilyDocumentElementsOf(state));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FamilyMembershipUsesCurrentRecordsWithoutReadingScratch(bool archived)
    {
        using var scratch = new WriteOnlyScratch();
        var state = new ParsingState { NativeParams = new(archived ? new PartitionChunks.Backing(scratch) : null) };
        var store = state.NativeParams;
        var layouts = new NativeFieldLayouts();
        var member = Native(("m_famId", 500)).Stored(layouts);
        var owner = Native(("1773:m_inPlace", 0)).Stored(layouts);
        state.ElemTable[10] = state.ElemTable[11] = 0;
        store[10] = member;
        store[11] = Native(("m_famId", 500));
        store[12] = Native(("m_famId", 500)); // Outside the element table.
        Assert.Empty(RvtFileReader.FamilyDocumentElementsOf(state));

        store[500] = owner;
        var original = new[] { KeyValuePair.Create(10u, 500), KeyValuePair.Create(11u, 500) };
        Assert.Equal(original, RvtFileReader.FamilyDocumentElementsOf(state));
        member.Fields["m_famId"] = 0;
        Assert.Equal(archived ? original : [original[1]], RvtFileReader.FamilyDocumentElementsOf(state));
        owner.Fields["1773:m_inPlace"] = 1;
        Assert.Equal(archived ? original : [], RvtFileReader.FamilyDocumentElementsOf(state));

        store[500] = Native();
        Assert.Empty(RvtFileReader.FamilyDocumentElementsOf(state));
        store[10] = Native(("m_famId", 600));
        store[600] = Native(("1773:m_inPlace", 0));
        Assert.Equal([KeyValuePair.Create(10u, 600)], RvtFileReader.FamilyDocumentElementsOf(state));
        store.Remove(600);
        Assert.Empty(RvtFileReader.FamilyDocumentElementsOf(state));
    }

    /// <summary>A family lists the content of its document. That is what the family owns: its content is reached through an
    /// element of the project that uses it, and through content that is reached, not through the family.</summary>
    [Fact]
    public void Reach_TakesTheContentOfAFamilyDocument_ThroughWhatUsesItAndNotThroughItsFamily()
    {
        const uint Family = 500, Symbol = 20, Listed = 30, Used = 31, UsedByContent = 32, OtherFamily = 600;
        var state = new ParsingState { FamilyDocumentElements = new() { [Listed] = 500, [Used] = 500, [UsedByContent] = 500 } };
        foreach (uint id in new[] { Family, Symbol, Listed, Used, UsedByContent, OtherFamily }) state.ElemTable[id] = 0;
        state.Records[Family] = new ElementRecord { ElemId = Family, References = [Listed, Used, UsedByContent] };
        state.Records[Symbol] = new ElementRecord { ElemId = Symbol, References = [Used] };
        state.Records[Used] = new ElementRecord { ElemId = Used, References = [UsedByContent] };

        Assert.Empty(RvtFileReader.ReachOutsideTheElementTable(state, [new Element { Id = (int)Family, References = [(int)Listed] }], [], [Family]));
        Assert.Equal([Used, UsedByContent], RvtFileReader.ReachOutsideTheElementTable(state, [], [], [Family, Symbol]).Order());
        // another family that lists it is no owner of it
        state.Records[OtherFamily] = new ElementRecord { ElemId = OtherFamily, References = [Listed] };
        Assert.Equal([Listed], RvtFileReader.ReachOutsideTheElementTable(state, [], [], [Family, OtherFamily]));
    }

    /// <summary>An element of a family document that an element of the project refers to is built in its place among the
    /// elements of the table; the one nothing refers to is left out with the records outside the table nothing refers to.</summary>
    [Fact]
    public void Build_TakesAnElementOfAFamilyDocumentOnlyWhenReferredTo_InItsPlaceInTheTable()
    {
        var state = new ParsingState { FamilyDocumentElements = new() { [20] = 999, [30] = 999 } };
        foreach (uint id in new uint[] { 10, 20, 30, 40 }) state.ElemTable[id] = 0;
        var elements = new List<Element> { new() { Id = 10, References = [30, 5] }, new() { Id = 40 } };
        var waves = new List<uint[]>();

        var leftOut = RvtFileReader.BuildReferredToOutsideTheTable(state, elements, [5, 51, 20, 30], ids =>
        {
            waves.Add([.. ids]);
            return ids.Select(id => new Element { Id = (int)id });
        });

        Assert.Equal([[5u, 30u]], waves);
        // the elements of the table by id, then the record outside it, whatever its id
        Assert.Equal([10, 30, 40, 5], elements.Select(element => element.Id));
        Assert.Equal([20u, 51u], leftOut.Order());
    }

    /// <summary>The walk reads the family ids, so it is the walk that knows the elements of family documents: the block of one
    /// that the block of an element of the project places is decoded, the block of one nothing refers to is not, and what
    /// only that one refers to is not kept either. The blocks are decoded from both passes of the block scan.</summary>
    [Fact]
    public void Geometry_OfAnElementOfAFamilyDocument_IsDecodedOnlyWhenSomethingKeptRefersToIt()
    {
        const uint Element = 10, Placed = 9988502, Unused = 77, UsedByTheUnused = 78;
        byte[] block = ScaledInstanceComponentTests.SymbolBlock(); // one instance of the symbol 9988502
        uint size = BitConverter.ToUInt32(block, 8);
        var state = new ParsingState { RecordsNotReferredTo = [UsedByTheUnused] };
        foreach (uint id in new[] { Element, Placed, Unused }) state.ElemTable[id] = 0;
        state.NativeParams[500] = Native(("1773:m_inPlace", 0));
        state.NativeParams[Placed] = Native(("m_famId", 500));
        state.NativeParams[Unused] = Native(("m_famId", 500));
        // a record outside the table that the element nothing refers to refers to
        state.Records[Unused] = new ElementRecord { ElemId = Unused, References = [UsedByTheUnused] };
        state.Records[UsedByTheUnused] = new ElementRecord { ElemId = UsedByTheUnused };
        state.CollectedGReps =
        [
            [new(block, Element, 0, size, false), new(block, Unused, 0, size, false)],
            [new(block, Placed, 0, size, false), new(block, UsedByTheUnused, 0, size, false)],
        ];

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal([Unused, Placed], state.FamilyDocumentElements!.Keys.Order());
        Assert.Equal([Element, Placed], state.GrepBlocks.Keys.Order());
        Assert.Equal([Unused, UsedByTheUnused], state.RecordsNotReferredTo.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialGeometryTargetsIncludeRoomsAndRecordlessReferencesOnlyForTheCurrentWave(bool defer)
    {
        var state = new ParsingState { AllKnownIds = [1, 2, 3, 4], RecordsNotReferredTo = defer ? [3, 5, 6, 7] : null };
        state.GrepBlocks.Set(1, new GRepData { Instances = [new GRepInstance { SymbolElemId = 5 }, new GRepInstance { SymbolElemId = 8 }] });
        state.GrepBlocks.Set(2, new GRepData());
        state.RoomNameSource[2] = (1, null);
        state.RoomNameSource[6] = (1, null);
        state.Records[7] = new ElementRecord { ElemId = 7, References = [9] };
        state.Records[10] = new ElementRecord { ElemId = 10, References = [0, 1, 3, 5, 11, 11] };

        var actual = RvtFileReader.InitialGeometryTargets(state);

        uint[] expected = defer ? [2, 4, 8, 10, 11] : [2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
        Assert.Equal(expected, actual.Order());
    }

    private static TfBlockDeserializer.NativeParams Native(params (string Name, int Value)[] fields)
    {
        var native = new TfBlockDeserializer.NativeParams();
        foreach (var (name, value) in fields) native.Fields[name] = value;
        return native;
    }

    /// <summary>Once the elements are built, the state the read holds for a record that was not built goes. Of the parsed
    /// parameters, what a later pass can still ask for under such an id stays: those of an id of the element table or of the
    /// workset table (it ends as an empty element), of a record that names the group instance it defines, of the definition of
    /// a family parameter, of id 0 and of an id above the positive integers, and those of whatever one of these holds, or an
    /// id of the two tables that is none of the records left out, or an element no reach followed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Release_DropsTheStateOfTheRecordsLeftOut_ButForWhatALaterPassCanStillAskFor(bool archived)
    {
        const uint Built = 10, OfTheTable = 20, OfTheWorksets = 21, OfTheWorksetsAlone = 22, OfTheTableAlone = 23, Template = 30,
            ParameterDefinition = 31, BlockAlone = 40, Dropped = 50, HeldByTheDropped = 51, Zero = 0, AboveTheIntegers = 0x8000_0001;
        // each held by one that stays: in a field, among the element ids or among the integers of its parsed parameters
        const uint HeldByTheTableId = 60, HeldTwoSteps = 61, HeldByTheWorksetId = 62, HeldByTheWorksetIdAlone = 63, HeldByTheTemplate = 64,
            HeldByTheDefinition = 65, HeldByZero = 66, HeldAboveTheIntegers = 67, HeldByTheBlockAlone = 68, HeldByTheNegativeId = 69,
            HeldByTheTableIdAlone = 70;
        const int NegativeId = -5;
        uint[] held = [HeldByTheTableId, HeldTwoSteps, HeldByTheWorksetId, HeldByTheWorksetIdAlone, HeldByTheTemplate, HeldByTheDefinition,
            HeldByZero, HeldAboveTheIntegers, HeldByTheBlockAlone, HeldByTheNegativeId, HeldByTheTableIdAlone];
        uint[] leftOut = [OfTheTable, OfTheWorksets, Template, ParameterDefinition, Dropped, HeldByTheDropped, Zero, AboveTheIntegers, .. held];
        // not among the records left out: a built element, a definition that is a block alone, an element whose id is not
        // positive, and an id only the workset table or only the element table knows, which has no record and got no element
        uint[] withoutARecord = [OfTheWorksetsAlone, OfTheTableAlone];
        uint[] others = [Built, BlockAlone, unchecked((uint)NegativeId), .. withoutARecord];
        uint[] all = [.. others, .. leftOut];
        using var scratch = new MemoryStream();
        var state = new ParsingState
        {
            RecordsNotReferredTo = [Dropped],
            NativeParams = new(archived ? new PartitionChunks.Backing(scratch) : null),
        };
        state.ElemTable[Built] = 0;
        state.ElemTable[OfTheTable] = 0;
        state.ElemTable[OfTheTableAlone] = 0;
        state.ElemWorksets[OfTheWorksets] = 0;
        state.ElemWorksets[OfTheWorksetsAlone] = 0;
        state.BlockOnlyIds.Add(BlockAlone);
        foreach (uint id in all)
        {
            state.NativeParams[id] = Native();
            if (!withoutARecord.Contains(id)) state.Records[id] = new ElementRecord { ElemId = id };
            state.HeaderCategories[id] = 1;
            state.HeaderDesignOptions[id] = 1;
            state.HeaderBoundingBoxes[id] = null;
        }
        state.NativeParams[OfTheTable] = Native(("602:m_idSegment", (int)HeldByTheTableId));
        state.NativeParams[HeldByTheTableId] = Native(("3170:m_typeId", (int)HeldTwoSteps));
        state.NativeParams[OfTheWorksets] = Native(("m_any", (int)HeldByTheWorksetId));
        state.NativeParams[OfTheWorksetsAlone] = Native(("3556#0:m_idSystem", (int)HeldByTheWorksetIdAlone));
        state.NativeParams[OfTheTableAlone] = Native(("3556#0:m_idSystem", (int)HeldByTheTableIdAlone));
        state.NativeParams[Template] = Native(("1333:m_definingGroupInstId", 7), ("m_any", (int)HeldByTheTemplate));
        state.NativeParams[ParameterDefinition] = Native(("2870:m_pParamDef.class", 2866), ("m_any", (int)HeldByTheDefinition));
        state.NativeParams[Zero] = Native(("m_any", (int)HeldByZero));
        state.NativeParams[AboveTheIntegers] = Native(("m_any", (int)HeldAboveTheIntegers));
        state.NativeParams[BlockAlone] = new() { ElementIds = { (1, (int)HeldByTheBlockAlone) } };
        state.NativeParams[unchecked((uint)NegativeId)] = new() { Ints = { (1, (int)HeldByTheNegativeId) } };
        state.NativeParams[Dropped] = Native(("m_any", (int)HeldByTheDropped));

        int dropped = RvtFileReader.ReleaseRecordsLeftOut(state, [.. leftOut],
            [new Element { Id = (int)Built }, new Element { Id = (int)BlockAlone }, new Element { Id = NegativeId }]);

        Assert.Equal(2, dropped);
        Assert.Equal(all.Except([Dropped, HeldByTheDropped]).Order(), state.NativeParams.Keys.Order());
        Assert.Equal(others.Except(withoutARecord).Order(), state.Records.Keys.Order());
        Assert.Equal(others.Concat([OfTheTable, OfTheWorksets]).Order(), state.HeaderBoundingBoxes.Keys.Order());
        Assert.Empty(state.HeaderCategories);
        Assert.Empty(state.HeaderDesignOptions);
        Assert.Null(state.RecordsNotReferredTo);
    }

    /// <summary>The element of id 0 is no source of the reach, which follows positive ids: what its parsed parameters hold
    /// stays.</summary>
    [Fact]
    public void Release_KeepsWhatTheElementOfIdZeroHolds()
    {
        var state = new ParsingState();
        state.NativeParams[0] = Native(("m_any", 60));
        state.NativeParams[60] = Native();
        state.NativeParams[61] = Native();

        Assert.Equal(1, RvtFileReader.ReleaseRecordsLeftOut(state, [60, 61], [new Element { Id = 0 }]));
        Assert.Equal([0u, 60u], state.NativeParams.Keys.Order());
    }

    /// <summary>A pass of the finalization returns early when no record was parsed: a table that held records keeps them
    /// rather than become empty.</summary>
    [Fact]
    public void Release_DoesNotEmptyTheTableOfParsedRecords()
    {
        var state = new ParsingState();
        state.NativeParams[50] = Native();
        state.NativeParams[51] = Native();

        Assert.Equal(0, RvtFileReader.ReleaseRecordsLeftOut(state, [50, 51], []));
        Assert.Equal([50u, 51u], state.NativeParams.Keys.Order());
    }

    /// <summary>An id outside the table is reached through the type of an element, its references, an integer parameter, the
    /// ids its records name, a symbol its geometry places and the material of a face; an id of the table is not.</summary>
    [Fact]
    public void Reach_TakesEveryIdAnElementRefersTo_OutsideTheTableOnly()
    {
        var state = new ParsingState();
        state.ElemTable[10] = 0;
        state.ElemTable[11] = 0;
        state.FamilyInstanceSymbolIds[10] = (1, 109);
        state.HostCuttingElementIds[10] = [110, 11];
        // the block of a definition that is no element yet
        state.GrepBlocks[200] = new GRepData { SymbolElemId = 111 };
        var block = new GRepData { SymbolElemId = 105 };
        block.Instances.Add(new GRepInstance { SymbolElemId = 106 });
        block.Faces.Add(new GRepFace { RenderStyleId = 107 });
        state.GrepBlocks[10] = block;
        // the block of a reached symbol places a nested one
        state.GrepBlocks[105] = new GRepData { SymbolElemId = 108 };
        var element = new Element { Id = 10, TypeId = 101, References = [102, 11, -1, 0] };
        element.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.Integer, 103));
        element.Parameters.Add(BipHelpers.MakeBipParam(-1001300, "TEXT", StorageType.String, "104"));

        // what an element is created with: the references and integers of its record, the integers of its blocks, its base
        // fields and its own parameter records
        state.Records[10] = new ElementRecord { ElemId = 10, References = [112], BipParams = [new(-1002050, null, 0, 113)] };
        state.ElemBipInts[10] = new() { [-1002050] = 114 };
        state.ElemBaseFields[10] = new()
        {
            FamId = 115, AssocLevelId = 119, CreatedPhaseId = 120, DemolishedPhaseId = 121, BaseDesignOptionId = 122,
        };
        state.RebarBars[10] = new RebarBars(123, 0, null, []);
        var native = new TfBlockDeserializer.NativeParams();
        native.ElementIds.Add((-1002050, 116));
        native.Ints.Add((-1001000, 117));
        native.Fields["m_masterSymbolId"] = 118;
        state.NativeParams[10] = native;

        var reached = new HashSet<uint>();
        var added = RvtFileReader.ReachOutsideTheElementTable(state, [element], reached, [200]);

        Assert.Equal(Enumerable.Range(101, 23).Where(id => id != 104).Select(id => (uint)id), added.Order());
        // the same from the reader state alone, before any element exists
        Assert.Equal(Enumerable.Range(105, 19).Select(id => (uint)id),
            RvtFileReader.ReachOutsideTheElementTable(state, [], [], [10, 200]).Order());
        Assert.Equal(added.Order(), reached.Order());
        // a second pass over the same elements adds nothing
        Assert.Empty(RvtFileReader.ReachOutsideTheElementTable(state, [element], reached, [200]));
    }

    /// <summary>The references of the built elements are followed as they are stored: the compact array of a scene read and the
    /// list a scene read keeps in scratch stay in the element. An editable list in their place would be held by every element
    /// for the rest of the read, and would bring a list kept in scratch back into memory.</summary>
    [Fact]
    public void Reach_ReadsTheReferencesAsStored()
    {
        var state = new ParsingState();
        var compact = new Element { Id = 10 };
        compact.SetReferences([102, 103], editable: false);
        var archived = new Element { Id = 11 };
        archived.SetReferences(Enumerable.Range(200, 40), editable: false);
        archived.ArchiveReferences(values => values.AsReadOnly());
        var compactReferences = compact.ReadReferences;
        var archivedReferences = archived.ReadReferences;
        Assert.IsType<int[]>(compactReferences);
        Assert.IsNotType<int[]>(archivedReferences);

        var added = RvtFileReader.ReachOutsideTheElementTable(state, [compact, archived], []);

        Assert.Equal([102u, 103u, .. Enumerable.Range(200, 40).Select(id => (uint)id)], added.Order());
        Assert.Same(compactReferences, compact.ReadReferences);
        Assert.Same(archivedReferences, archived.ReadReferences);
    }

    /// <summary>A real file of Revit 2022 holds the content of its loaded families outside the element table and, as elements
    /// with a family id, in it. With the option fewer elements are built; every element of the table that is no content of a
    /// family document is there with the same category and geometry, and so is the content that something refers to; the
    /// content nothing refers to is an id without a record; and no element that was built refers to an id that was left out,
    /// but a family to its own content.</summary>
    [SkippableFact]
    public void Test2022_LeavesOutWhatTheProjectDoesNotReach()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var all = new RvtFileReader().Read(path);
        var reader = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true });
        var project = reader.Read(path);
        var state = reader.LastParsingState!;

        // the geometry of what was left out was not decoded, and nothing was built without its geometry
        Assert.NotEmpty(state.RecordsNotReferredTo!);
        Assert.Equal(0, state.BuiltWithoutDecodedGeometry);
        Assert.True(all.ElemTableIsExact);
        Assert.Contains(all.Elements, element => element.IsDiscovered);
        Assert.True(project.Elements.Count < all.Elements.Count / 2);

        // the content of the documents of loaded families in the table: what the full read gives the id of such a family
        var families = all.Elements.ToDictionary(element => element.Id);
        var content = all.Elements.Where(element => !element.IsDiscovered && element.SerializedFamilyId is > 0 and int family
                && state.NativeParams.TryGetValue((uint)family, out var owner) && owner.Fields.GetValueOrDefault("1773:m_inPlace", 1) == 0)
            .Select(element => (uint)element.Id).ToHashSet();
        Assert.Equal(content.Order(), state.FamilyDocumentElements!.Keys.Order());
        Assert.All(state.FamilyDocumentElements.Values.Distinct(), family => Assert.Equal("Family", families[family].RootClassName));
        var leftOutContent = content.Where(state.RecordsNotReferredTo!.Contains).ToHashSet();
        Assert.True(leftOutContent.Count > 0 && leftOutContent.Count < content.Count, $"{leftOutContent.Count} of {content.Count} left out");
        Assert.Equal(all.Elements.Where(element => !element.IsDiscovered && !leftOutContent.Contains((uint)element.Id)).Select(Shape),
            project.Elements.Where(element => !element.IsDiscovered && !leftOutContent.Contains((uint)element.Id)).Select(Shape));
        // what stands for an id of the table that was not read has no category and no geometry
        Assert.Equal(leftOutContent.Count, project.Elements.Count(element => leftOutContent.Contains((uint)element.Id)));
        Assert.All(project.Elements.Where(element => leftOutContent.Contains((uint)element.Id)),
            element => Assert.True(element.CategoryId == null && element.Geometry == null && element.SerializedFamilyId == null));

        var allIds = all.Elements.Select(element => element.Id).ToHashSet();
        var projectIds = project.Elements.Select(element => element.Id).ToHashSet();
        Assert.Subset(allIds, projectIds);
        var leftOut = allIds.Except(projectIds).Concat(leftOutContent.Select(id => (int)id)).ToHashSet();
        int FamilyOf(int id) => state.FamilyDocumentElements.GetValueOrDefault((uint)id, -1);
        Assert.DoesNotContain(project.Elements.Where(element => !leftOut.Contains(element.Id)), element => leftOut.Contains(element.TypeId)
            || element.References?.Any(reference => leftOut.Contains(reference) && FamilyOf(reference) != element.Id) == true
            || element.Parameters.Any(parameter => parameter.StorageType == StorageType.ElementId
                && parameter.Value is int id && leftOut.Contains(id) && FamilyOf(id) != element.Id));
    }

    /// <summary>The scene of <see cref="RvtSceneReader.Read(string, RvtSceneOptions?)"/>, which reads the project only, has the
    /// elements, geometry, properties, levels and grids of the scene mapped from a document with every element. The name of a
    /// material can differ: whether a material takes the name of its appearance depends on what refers to it, and the content of
    /// the loaded families no longer does.</summary>
    [SkippableFact]
    public void Test2022_SceneIsTheSameAsFromADocumentWithEveryElement_ButForMaterialNames()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var everything = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
        everything.ProjectElementsOnly = false;
        var full = RvtSceneReader.Read(RvtDocument.Open(path, everything), new RvtSceneOptions { ModelKey = Path.GetFileName(path) });
        var project = RvtSceneReader.Read(path);

        Assert.NotEmpty(project.Document.Elements);
        Assert.Equal(full.Document.Materials.Select(material => (material.Id, material.Color)),
            project.Document.Materials.Select(material => (material.Id, material.Color)));
        Assert.Equal(SectionsButMaterials(full.Document), SectionsButMaterials(project.Document));
    }

    private static string[] SectionsButMaterials(SceneDocument scene)
    {
        using var json = JsonDocument.Parse(SceneJson.Write(scene));
        return json.RootElement.EnumerateObject().Where(section => section.Name != "Materials")
            .Select(section => section.Name + section.Value.GetRawText()).ToArray();
    }

    // What a consumer reads of an element.
    private static string Describe(Element element) => string.Join('|', Shape(element), element.Name, element.TypeId,
        string.Join(';', element.Parameters.Select(parameter =>
            $"{parameter.Id}={parameter.Value}:{parameter.HasNoRevitValue}:{parameter.HasResolvedZeroElementId}")));

    // The identity, category and geometry of an element: what does not depend on the other elements of the model.
    private static string Shape(Element element) => string.Join('|', element.Id, element.IsBlockOnly, element.CategoryId,
        element.UniqueId, element.Geometry?.Faces.Count, Numbers(element.Geometry?.BoundingBox ?? element.BoundingBox),
        element.CoarseSurfaceArea);

    private static string Numbers(double[]? values) => values == null ? "-" : string.Join(',', values);

    [Fact]
    public void SceneReadUsesTheSceneOnlyPath()
    {
        Assert.False(new RvtReaderOptions().SceneOnly);
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).SceneOnly);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SceneReadKeepsMaterialStylesWithoutBuildingPrintViews(bool sceneOnly, bool archived)
    {
        using var scratch = new MemoryStream();
        var state = new ParsingState { NativeParams = new(archived ? new PartitionChunks.Backing(scratch) : null) };
        state.GraphicsStyles[42] = (1, 15, -2000011);
        state.ElemClassIdx[10] = 3546;
        state.NativeParams[10] = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["3546:m_sectionHeadFamilyTagId"] = 11, ["3546:m_sectionTailFamilyTagId"] = 12 },
        };
        var info = new RevitFileInfo();
        ElementBuilder.PostProcess(info, state, sceneOnly: sceneOnly);

        Assert.Equal((15, -2000011), info.GraphicsStyles![42]);
        if (sceneOnly)
        {
            Assert.Null(info.SectionMarkerSymbols);
            Assert.Null(info.PlanElevationMarks);
            Assert.Null(info.PlanDimensions);
            Assert.Null(info.ViewHiddenElements);
        }
        else
        {
            Assert.Equal((11, 12), info.SectionMarkerSymbols![10]);
            Assert.NotNull(info.PlanElevationMarks);
            Assert.NotNull(info.PlanDimensions);
            Assert.NotNull(info.ViewHiddenElements);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchivedReferencesExcludeOnlyTheOwningFamilyAndSurviveFurtherWaves(bool familyFirst)
    {
        var state = new ParsingState { FamilyDocumentElements = new() { [20] = 500, [30] = 500, [40] = 500 } };
        foreach (uint id in new uint[] { 10, 20, 30, 40, 500 }) state.ElemTable[id] = 0;
        using var scratch = new WriteOnlyScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var references = new HashSet<int>();
        var family = ElementWithValues(500, 20, 30, 40);
        var instance = ElementWithValues(10, 0, -1, 500, 30, 30, "20", 40.0);
        List<Element> elements = familyFirst ? [family, instance] : [instance, family];
        foreach (var element in elements) Collect(element);
        Assert.Equal(30, Assert.Single(references));
        var waves = new List<uint[]>();

        var leftOut = RvtFileReader.BuildReferredToOutsideTheTable(state, elements, [20, 30, 40, 60], ids =>
        {
            waves.Add([.. ids]);
            var built = ids.Select(id => ElementWithValues((int)id, id switch { 30 => 40, 40 => 60, _ => 30 })).ToList();
            foreach (var element in built) Collect(element);
            return built;
        }, references);

        Assert.Equal([[30u], [40u], [60u]], waves);
        Assert.Equal([10, 30, 40, 500, 60], elements.Select(e => e.Id));
        Assert.Equal([20u], leftOut);
        Assert.Empty(references);

        void Collect(Element element)
        {
            RvtFileReader.CollectParameterReferences(state, element, references);
            archive.Archive(element);
        }

        static Element ElementWithValues(int id, params object[] values) =>
            new() { Id = id, Parameters = values.Select(value => new Parameter { Value = value }).ToList() };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FamilyParameterStorageUsesCurrentDefinitionsWithoutReadingScratch(bool archived)
    {
        using var scratch = new WriteOnlyScratch();
        var store = new NativeParameterStore(archived ? new PartitionChunks.Backing(scratch) : null);
        const string field = "2870:m_pParamDef.class";
        var definition = Native((field, 2866), ("m_famId", 500)).Stored(new NativeFieldLayouts());
        Assert.Equal(StorageType.None, store.FamilyParameterStorage(10));
        store[10] = definition;
        Assert.Equal(StorageType.Integer, store.FamilyParameterStorage(10));
        definition.Fields[field] = 2781;
        Assert.Equal(archived ? StorageType.Integer : StorageType.ElementId, store.FamilyParameterStorage(10));

        store[10] = Native((field, 2781), (NativeParameterStore.DefiningGroupInstanceField, 0));
        Assert.True(store.IsProjectDefinition(10));
        Assert.Equal(StorageType.ElementId, store.FamilyParameterStorage(10));
        store[10] = Native((field, 606));
        Assert.True(store.IsProjectDefinition(10));
        Assert.Equal(StorageType.None, store.FamilyParameterStorage(10));
        store[10] = Native((NativeParameterStore.DefiningGroupInstanceField, -1));
        Assert.True(store.IsProjectDefinition(10));
        Assert.Equal(StorageType.None, store.FamilyParameterStorage(10));
        store.Remove(10);
        Assert.False(store.IsProjectDefinition(10));
        Assert.Equal(StorageType.None, store.FamilyParameterStorage(10));
    }

    [Fact]
    public void ReleaseUsesCurrentDefinitionFieldsAndFollowsCompactReferences()
    {
        using var scratch = new MemoryStream();
        var state = new ParsingState { NativeParams = new(new PartitionChunks.Backing(scratch)) };
        var layouts = new NativeFieldLayouts();
        state.NativeParams[10] = Native(("1333:m_definingGroupInstId", 0), ("held", 30)).Stored(layouts);
        state.NativeParams[20] = Native(("2870:m_pParamDef.class", -1));
        state.NativeParams[30] = Native();
        state.NativeParams[40] = Native(("1333:m_definingGroupInstId", 22));
        state.NativeParams[40] = Native(("held", 50));
        state.NativeParams[50] = Native();

        Assert.Equal(2, RvtFileReader.ReleaseRecordsLeftOut(state, [10, 20, 30, 40, 50], []));
        Assert.Equal(new uint[] { 10, 20, 30 }, state.NativeParams.Keys.Order());
    }

    [Fact]
    public void ReleaseChecksResidentDefinitionFieldsAfterMutation()
    {
        var state = new ParsingState();
        state.NativeParams[10] = Native();
        state.NativeParams[20] = Native(("1333:m_definingGroupInstId", 10));
        state.NativeParams[10].Fields["2870:m_pParamDef.class"] = 0;
        state.NativeParams[20].Fields.Remove("1333:m_definingGroupInstId");

        Assert.Equal(1, RvtFileReader.ReleaseRecordsLeftOut(state, [10, 20], []));
        Assert.Equal(10u, Assert.Single(state.NativeParams.Keys));
    }

    private sealed class WriteOnlyScratch : MemoryStream
    {
        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("Reopened archived parameters.");
    }

    [Fact]
    public void BuildUsesParameterReferencesCollectedBeforeEachWaveWasArchived()
    {
        var state = new ParsingState();
        state.ElemTable[10] = 0;
        var elements = new List<Element> { new() { Id = 10 } };
        var parameterReferences = new HashSet<int> { 42 };
        var waves = new List<uint[]>();

        var leftOut = RvtFileReader.BuildReferredToOutsideTheTable(state, elements, [40, 41, 42], ids =>
        {
            waves.Add([.. ids]);
            if (ids.Contains(42u)) parameterReferences.Add(40);
            return ids.Select(id => new Element { Id = (int)id });
        }, parameterReferences);

        Assert.Equal([[42u], [40u]], waves);
        Assert.Equal([10, 40, 42], elements.Select(element => element.Id));
        Assert.Equal([41u], leftOut);
        Assert.Empty(parameterReferences);
    }

    [Fact]
    public void Reach_UsesStoredGeometryReferencesWithCurrentStylesAndMergedInstances()
    {
        var state = new ParsingState();
        state.GrepBlocks.RecordProjectReferences = true;
        using var stream = new MemoryStream();
        var backing = new PartitionChunks.Backing(stream);
        // A replay would fail on this block, so the reach must use the retained references.
        var archived = new PartitionChunks.Block([0], 0, 1, backing);
        state.GrepBlocks.Set(10, new GRepData
        {
            Instances = [new GRepInstance { SymbolElemId = 101 }],
            Faces = [new GRepFace { RenderStyleId = 102, GeometryStyle = 17 }],
            Coarse = new GRepData { SymbolElemId = 103 },
            Medium = new GRepData { Instances = [new GRepInstance { SymbolElemId = 104 }] },
            CoarseQuantities = new GRepData { SymbolElemId = 110 },
        }, archived, 1);
        state.GrepBlocks.MergeInstances(10, [new GRepInstance { SymbolElemId = 105 }]);
        state.GraphicsStyles[17] = (1, 106, 0);
        var reached = new HashSet<uint>();

        RvtFileReader.ReachOutsideTheElementTable(state, [], reached, [10]);

        Assert.Equal(new uint[] { 101, 102, 103, 104, 105, 106 }, reached.Order());
    }

}
