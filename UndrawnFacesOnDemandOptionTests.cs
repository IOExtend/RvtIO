using System.Runtime.CompilerServices;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: an element that is never drawn, that no element places whole
/// and whose geometry is the faces of its own block does not keep them, and gives the same geometry when it is read.</summary>
public class UndrawnFacesOnDemandOptionTests
{
    private const uint InTable = 1, Outside = 40, FamilyContent = 10, Family = 11, Defining = 20, Member = 21;
    private static readonly double[] Identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
    private static readonly double[] Rescaled = [0.01, 0, 0, 0, 0.01, 0, 0, 0, 0.01, 0, 0, 0];

    /// <summary>A real geometry block: a wall with a doorway.</summary>
    private static (byte[] Bytes, uint Size) Block()
    {
        byte[] bytes = Convert.FromBase64String(WallFaceLoopTests.Fixture);
        return (bytes, BitConverter.ToUInt32(bytes, 8));
    }

    [Fact]
    public void OffByDefault_AndASceneReadTurnsItOn()
    {
        Assert.False(new RvtReaderOptions().UndrawnFacesOnDemand);
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).UndrawnFacesOnDemand);
    }

    /// <summary>The faces come back by a second decode: a block decoded from a copy of its bytes alone, at offset 0, is the
    /// block decoded in the stream it lay in, field by field, whatever stands before and after it there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlockDecodedAgainFromACopyOfItsBytes_IsTheSameBlock(bool shareEqualVertices)
    {
        var (bytes, size) = Block();
        byte[] stream = Enumerable.Repeat((byte)0xAB, bytes.Length + 91).ToArray();
        bytes.CopyTo(stream, 37);

        var first = GRepParserV2.Parse(stream, 37, size, shareEqualVertices: shareEqualVertices, keepSource: true)!;
        var source = first.Source!.Value;
        byte[] copy = GRepParserV2.BlockBytes(source.Data, source.Start, source.Size);
        var again = GRepParserV2.Parse(copy, 0, source.Size, shareEqualVertices: shareEqualVertices)!;

        Assert.Same(stream, source.Data);
        Assert.Equal((37, size), (source.Start, source.Size));
        // the block and the 54 bytes the stream has behind it: fewer than the decoder may look at beyond a block
        Assert.Equal(GRepParserV2.BlockLength(stream, 37, size) + 54, copy.Length);
        Assert.True(copy.AsSpan().SequenceEqual(stream.AsSpan(37, copy.Length)));
        Assert.Equal(GRepParserV2.BlockLength(stream, 37, size) + 256,
            GRepParserV2.BlockBytes([.. stream, .. new byte[1000]], 37, size).Length);
        Assert.True(first.Faces.Count > 4);
        Assert.Null(DeepDifference.Of(first, again));
        Assert.Null(again.Source);
        // the comparison sees a change of one coordinate
        again.Faces[^1].Vertices![0][2] += 1e-9;
        Assert.NotNull(DeepDifference.Of(first, again));
    }

    [Fact]
    public void TheDecoderRemembersWhereTheBytesLie_OnlyWhenAsked()
    {
        var (bytes, size) = Block();
        Assert.Null(GRepParserV2.Parse(bytes, 0, size)!.Source);
        Assert.Null(GRepParserV2.Parse(bytes, 0, size, shareEqualVertices: true)!.Source);
    }

    /// <summary>The faces and the three lists of the block go together and come back together, from one rebuild, whichever of
    /// them is read first; until then the facts answer.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void GeometryLeftToDemand_ComesBackWhole_WhicheverOfItsListsIsReadFirst(int first)
    {
        var geometry = Whole();
        var again = Whole();
        var facts = new GeometryData.FaceFacts(1, true, false, null);
        int rebuilt = 0;

        geometry.LeaveGeometryToDemand(facts, () => { rebuilt++; return again; });

        Assert.Equal(facts, geometry.FacesOnDemand);
        Assert.Equal(0, rebuilt);
        object? read = first switch { 0 => geometry.Faces, 1 => geometry.InactiveFaces, 2 => geometry.MeshNodes, _ => geometry.NodeMeasures };
        Assert.NotNull(read);
        Assert.Null(geometry.FacesOnDemand);
        Assert.Same(again.Faces, geometry.Faces);
        Assert.Same(again.InactiveFaces, geometry.InactiveFaces);
        Assert.Same(again.MeshNodes, geometry.MeshNodes);
        Assert.Same(again.NodeMeasures, geometry.NodeMeasures);
        Assert.Equal(1, rebuilt);
    }

    /// <summary>A block that does not decode the second time to the faces it gave the first time is not passed off as the
    /// geometry: the read of the faces fails, the geometry stays left to demand, and a later read asks again.</summary>
    [Fact]
    public void GeometryLeftToDemand_ThatDoesNotComeBackAsItWas_FailsTheRead()
    {
        var geometry = Whole();
        var again = Whole();
        var other = Whole();
        other.Faces.Add(new GeoFace());
        var facts = new GeometryData.FaceFacts(1, true, false, null);
        int rebuilt = 0;
        geometry.LeaveGeometryToDemand(facts, () => ++rebuilt switch { 1 => null, 2 => other, _ => again });

        Assert.Throws<InvalidOperationException>(() => geometry.Faces);
        Assert.Throws<InvalidOperationException>(() => geometry.MeshNodes);
        Assert.Equal(facts, geometry.FacesOnDemand);
        Assert.Same(again.NodeMeasures, geometry.NodeMeasures);
        Assert.Same(again.Faces, geometry.Faces);
        Assert.Equal(3, rebuilt);
    }

    /// <summary>While the faces are left to demand the geometry holds none of the four lists.</summary>
    [Fact]
    public void GeometryLeftToDemand_HoldsNeitherTheFacesNorTheListsOfTheBlock()
    {
        var geometry = Whole();
        geometry.LeaveGeometryToDemand(new GeometryData.FaceFacts(1, true, false, null), Whole);

        object? Field(string name) => typeof(GeometryData).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(geometry);
        Assert.Empty((List<GeoFace>)Field("_faces")!);
        Assert.Null(Field("_inactiveFaces"));
        Assert.Null(Field("_meshNodes"));
        Assert.Null(Field("_nodeMeasures"));
        Assert.NotNull(geometry.FacesOnDemand);
    }

    /// <summary>A list of the block set by a caller while the geometry is left to demand stays, and the rest comes back as it
    /// was: the rebuild runs before the list is set, not over it.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AListOfTheBlockSetByACaller_Stays_AndTheRestComesBack(int which)
    {
        var geometry = Whole();
        var again = Whole();
        var set = Whole();
        int rebuilt = 0;
        geometry.LeaveGeometryToDemand(new GeometryData.FaceFacts(1, true, false, null), () => { rebuilt++; return again; });

        if (which == 1) geometry.InactiveFaces = set.InactiveFaces;
        if (which == 2) geometry.MeshNodes = set.MeshNodes;
        if (which == 3) geometry.NodeMeasures = set.NodeMeasures;

        Assert.Null(geometry.FacesOnDemand);
        Assert.Same(again.Faces, geometry.Faces);
        Assert.Same((which == 1 ? set : again).InactiveFaces, geometry.InactiveFaces);
        Assert.Same((which == 2 ? set : again).MeshNodes, geometry.MeshNodes);
        Assert.Same((which == 3 ? set : again).NodeMeasures, geometry.NodeMeasures);
        Assert.Equal(1, rebuilt);
    }

    /// <summary>Readers of the four lists on many threads get the lists of one rebuild.</summary>
    [Fact]
    public void GeometryLeftToDemand_IsBuiltOnce_AlsoWhenManyThreadsReadItsLists()
    {
        var geometry = Whole();
        var again = Whole();
        int rebuilt = 0;
        geometry.LeaveGeometryToDemand(new GeometryData.FaceFacts(1, true, false, null), () =>
        {
            Interlocked.Increment(ref rebuilt);
            Thread.Sleep(50);
            return again;
        });
        var read = new object?[16];

        Parallel.For(0, read.Length, new ParallelOptions { MaxDegreeOfParallelism = read.Length }, reader => read[reader] = (reader % 4) switch
        {
            0 => geometry.Faces, 1 => geometry.InactiveFaces, 2 => geometry.MeshNodes, _ => geometry.NodeMeasures,
        });

        Assert.Equal(1, rebuilt);
        for (int reader = 0; reader < read.Length; reader++)
            Assert.Same((reader % 4) switch { 0 => again.Faces, 1 => again.InactiveFaces, 2 => again.MeshNodes, _ => (object?)again.NodeMeasures }, read[reader]);
    }

    /// <summary>A caller sets the faces of a geometry left to demand: its list stays, and the lists of the block, which it did
    /// not set, are there as they were.</summary>
    [Fact]
    public void FacesSetByACaller_Stay_AndTheListsOfTheBlockComeBack()
    {
        var geometry = Whole();
        var again = Whole();
        int rebuilt = 0;
        geometry.LeaveGeometryToDemand(new GeometryData.FaceFacts(1, true, false, null), () => { rebuilt++; return again; });
        var set = new List<GeoFace>();

        geometry.Faces = set;

        Assert.Null(geometry.FacesOnDemand);
        Assert.Same(set, geometry.Faces);
        Assert.Same(again.InactiveFaces, geometry.InactiveFaces);
        Assert.Same(again.MeshNodes, geometry.MeshNodes);
        Assert.Same(again.NodeMeasures, geometry.NodeMeasures);
        Assert.Equal(1, rebuilt);
    }

    private static GeometryData Whole() => new()
    {
        Faces = [new GeoFace()], InactiveFaces = [new GeoFace()], MeshNodes = [], NodeMeasures = [],
    };

    /// <summary>The owners that are never drawn are known before an element is built: the content of the documents of loaded
    /// families, the instance that defines a group and its members, and, when the element table is exact, every owner of a
    /// block outside it.</summary>
    [Fact]
    public void OwnersNeverDrawn_AreFamilyContent_GroupTemplates_AndWhatLiesOutsideAnExactTable()
    {
        var state = new ParsingState { ElemTable = new() { [InTable] = 0, [FamilyContent] = 0, [Defining] = 0, [Member] = 0 } };
        state.FamilyDocumentElements = new() { [FamilyContent] = (int)Family };
        state.NativeParams[300] = Native(("1333:m_definingGroupInstId", (int)Defining));
        state.NativeParams[301] = Native(("1333:m_definingGroupInstId", 0));
        state.GroupMembers[Defining] = [(int)Member, 22];
        state.GroupMembers[77] = [78];
        state.GrepBlocks[InTable] = new GRepData();
        state.GrepBlocks[Outside] = new GRepData();

        Assert.Equal(new HashSet<int> { (int)Defining, (int)Member, 22 }, ElementBuilder.GroupTemplateIds(state));
        Assert.Equal(new HashSet<uint> { FamilyContent, Defining, Member, 22, Outside }, ElementBuilder.OwnersNeverDrawn(state, elemTableIsExact: true));
        Assert.Equal(new HashSet<uint> { FamilyContent, Defining, Member, 22 }, ElementBuilder.OwnersNeverDrawn(state, elemTableIsExact: false));
        state.FamilyDocumentElements = null;
        Assert.Equal(new HashSet<uint> { Defining, Member, 22 }, ElementBuilder.OwnersNeverDrawn(state, elemTableIsExact: false));
    }

    /// <summary>A mesh extraction asks for the faces of the symbols that the elements it may draw place whole. A symbol of more
    /// faces than the budget at a rescaled placement is placed as its box; an element that is never drawn asks for nothing.</summary>
    [Fact]
    public void SymbolsPlacedWhole_AreThoseOfThePlacementsOfElementsThatMayBeDrawn_ButForTheBoxes()
    {
        const int small = 50, large = 51, largeWhole = 52, byRecord = 53, largeByRecord = 54, ofTheNeverDrawn = 55, computed = 56, first = 57;
        var state = new ParsingState();
        foreach (int id in new[] { large, largeWhole, largeByRecord }) state.GrepBlocks[(uint)id] = Faces(ElementBuilder.ScaledComponentFaceBudget + 1);
        state.GrepBlocks[small] = Faces(ElementBuilder.ScaledComponentFaceBudget);
        state.GrepBlocks[InTable] = new GRepData
        {
            SymbolElemId = first,
            Instances =
            [
                new GRepInstance { SymbolElemId = small, Transform = Rescaled },
                new GRepInstance { SymbolElemId = large, Transform = Rescaled },
                new GRepInstance { SymbolElemId = largeWhole, Transform = Identity },
                new GRepInstance { SymbolElemId = 0, Transform = Identity },
            ],
        };
        state.GrepBlocks[Outside] = new GRepData { Instances = [new GRepInstance { SymbolElemId = ofTheNeverDrawn, Transform = Identity }] };
        state.FamilyInstanceTransforms[2] = new FamilyInstanceData { SymbolId = byRecord, Trf = Identity };
        state.FamilyInstanceTransforms[3] = new FamilyInstanceData { SymbolId = largeByRecord, Trf = Rescaled };
        state.FamilyInstanceTransforms[Member] = new FamilyInstanceData { SymbolId = ofTheNeverDrawn, Trf = Identity };
        state.ComputedFamilySymbols[4] = (1, new TfBlockDeserializer.ComputedFamilySymbol(computed, 0, 0, 0) { Transform = Identity });

        var placed = ElementBuilder.SymbolsPlacedWhole(state, [Outside, Member]);

        Assert.Equal(new HashSet<int> { first, small, largeWhole, byRecord, computed }, placed);
        // the same placements by elements that may be drawn
        Assert.Contains(ofTheNeverDrawn, ElementBuilder.SymbolsPlacedWhole(state, []));
    }

    private static GRepData Faces(int count) => new() { Faces = Enumerable.Repeat(new GRepFace(), count).ToList() };

    /// <summary>The choice takes the block of an owner that is never drawn when the block is faces alone, was decoded from
    /// bytes that are known, and no element that may be drawn places it whole; and every block forgets where its bytes lay.
    /// The bytes are kept only where they are few for the faces they give: the wall of the fixture is 17 thousand bytes for
    /// a few faces.</summary>
    [Fact]
    public void TheChoice_TakesTheBlocksOfFacesAlone_OfOwnersNeverDrawnThatNothingPlacesWhole()
    {
        const uint placedWhole = 41, withPlacements = 42, withoutBytes = 43, empty = 44, placedAsABox = 45, namesASymbol = 46,
            beyondTheIntegers = (uint)int.MaxValue + 7;
        var (bytes, size) = Block();
        GRepData Decoded() => GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 } };
        state.GrepBlocks[InTable] = Decoded();
        state.GrepBlocks[Outside] = Decoded();
        state.GrepBlocks[placedWhole] = Decoded();
        state.GrepBlocks[withPlacements] = Decoded();
        state.GrepBlocks[withPlacements].Instances.Add(new GRepInstance { SymbolElemId = 999, Transform = Identity });
        state.GrepBlocks[withoutBytes] = GRepParserV2.Parse(bytes, 0, size)!;
        state.GrepBlocks[namesASymbol] = Decoded();
        state.GrepBlocks[namesASymbol].SymbolElemId = 999;
        state.GrepBlocks[beyondTheIntegers] = Decoded();
        state.GrepBlocks[empty] = new GRepData { Source = (bytes, 0, size) };
        state.GrepBlocks[placedAsABox] = Decoded();
        state.GrepBlocks[placedAsABox].Faces.AddRange(Enumerable.Repeat(new GRepFace(), ElementBuilder.ScaledComponentFaceBudget));
        state.GrepBlocks[2] = new GRepData
        {
            Source = (bytes, 0, size),
            Instances =
            [
                new GRepInstance { SymbolElemId = (int)placedWhole, Transform = Identity },
                new GRepInstance { SymbolElemId = (int)placedAsABox, Transform = Rescaled },
            ],
        };
        state.ElemTable[2] = 0;

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);

        Assert.Equal(new uint[] { Outside, placedAsABox }, chosen.Blocks.Keys.Order());
        Assert.Equal(GRepParserV2.BlockBytes(bytes, 0, size), chosen.Blocks[Outside].Bytes);
        Assert.Equal(size, chosen.Blocks[Outside].Size);
        Assert.All(state.GrepBlocks.Values, block => Assert.Null(block.Source));
        void Remember()
        {
            foreach (var (owner, block) in state.GrepBlocks)
                if (owner != withoutBytes) block.Source = (bytes, 0, size);
        }
        // the bytes of the wall are more than its faces are worth; those of the block of many faces are not
        Remember();
        Assert.True(bytes.Length >= ElementBuilder.UndrawnBlockBytesPerFace * state.GrepBlocks[Outside].Faces.Count);
        Assert.Equal(new uint[] { placedAsABox }, ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true).Blocks.Keys);
        int enough = bytes.Length / state.GrepBlocks[Outside].Faces.Count;
        Remember();
        Assert.Equal(new uint[] { placedAsABox }, ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: enough).Blocks.Keys);
        Remember();
        Assert.Equal(new uint[] { Outside, placedAsABox },
            ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: enough + 1).Blocks.Keys.Order());
        // without an exact table an owner outside it may be drawn
        Remember();
        Assert.Empty(ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: false, bytesPerFace: int.MaxValue).Blocks);
    }

    /// <summary>An element that is never drawn, built by the element builder of the reader as a read builds it: with the option
    /// it gives up its faces and the lists of its block, the facts answer what the faces of a read without the option answer,
    /// and the geometry that comes back is the geometry of that read, field by field.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void AnElementNeverDrawn_BuiltByTheReader_GivesUpItsFaces_AndGivesTheGeometryOfAReadWithoutTheOption(int kind, bool shareEqualVertices)
    {
        var kept = Built(kind, onDemand: false, shareEqualVertices).Element;
        var (left, state) = Built(kind, onDemand: true, shareEqualVertices);

        Assert.Null(kept.Geometry!.FacesOnDemand);
        Assert.True(kept.Geometry.Faces.Count > 4);
        var facts = left.Geometry!.FacesOnDemand;
        Assert.NotNull(facts);
        Assert.Equal(kept.Geometry.Faces.Count, facts.Count);
        Assert.Equal(kept.Geometry.Faces.Any(face => face.GeometryNode > 0), facts.AnyTakenNode);
        Assert.Equal(ProductRules.HasOnlyUnfilledFaces(kept), ProductRules.HasOnlyUnfilledFaces(left));
        Assert.False(facts.ShellMeasured);
        // everything of the element but what was given up is there, and none of the questions above brought it back
        Assert.Null(DeepDifference.Of(kept, left, "_faces", "_facesOnDemand", "_factsOnDemand", "_restOnDemand", "_inactiveFaces", "_meshNodes", "_nodeMeasures"));
        Assert.NotNull(left.Geometry.FacesOnDemand);
        Assert.Equal((1, (long)kept.Geometry.Faces.Count, 0), (state.UndrawnFaces!.Left.Value, state.UndrawnFaces.LeftFaces.Value, state.UndrawnFaces.Rebuilt.Value));

        // the shell was not measured when the faces went: asking for it brings them back and measures them
        Assert.Equal(SolidQuantities.OfSingleClosedShell(kept.Geometry), SolidQuantities.OfSingleClosedShell(left.Geometry));
        Assert.Null(left.Geometry.FacesOnDemand);
        Assert.Equal(kept.Geometry.Faces.Count, left.Geometry.Faces.Count);
        Assert.Null(DeepDifference.Of(kept, left, "_restOnDemand"));
        Assert.Equal(1, state.UndrawnFaces.Rebuilt.Value);
        // the second decode shares the equal vertices exactly when the first did
        Assert.Equal(Arrays(kept.Geometry), Arrays(left.Geometry));
        Assert.Equal(shareEqualVertices, Arrays(left.Geometry) < Arrays(Built(kind, onDemand: false, shareEqualVertices: false).Element.Geometry!));
    }

    private static int Arrays(GeometryData geometry) => geometry.Faces
        .SelectMany(face => new[] { face.OuterVertices ?? [] }.Concat(face.InnerVertices ?? []))
        .SelectMany(ring => ring).Distinct(ReferenceEqualityComparer.Instance).Count();

    /// <summary>An element that may be drawn, or that an element places whole, keeps its faces.</summary>
    [Fact]
    public void AnElementThatMayBeDrawnOrIsPlacedWhole_KeepsItsFaces()
    {
        var (bytes, size) = Block();
        var state = new ParsingState { ElemTable = new() { [InTable] = 0, [2] = 0 }, KeepBlockSources = true };
        state.GrepBlocks[InTable] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        state.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        state.GrepBlocks[2] = new GRepData { Instances = [new GRepInstance { SymbolElemId = (int)Outside, Transform = Identity }] };
        state.UndrawnFaces = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);
        var info = new RevitFileInfo();

        ElementBuilder.BuildElemTableElement(InTable, 0, state, info);
        ElementBuilder.BuildBlockOnlyElement(Outside, state, info);

        Assert.All(info.Elements, element => Assert.Null(element.Geometry!.FacesOnDemand));
        Assert.All(info.Elements, element => Assert.True(element.Geometry!.Faces.Count > 4));
        Assert.Equal(0, state.UndrawnFaces.Left.Value);
    }

    /// <summary>The finalization reads the faces of a wall, a floor, a curtain panel, a mullion and a framing member whether
    /// the element is drawn or not: an element of one of those categories keeps its faces, one of another gives them up.</summary>
    [Theory]
    [InlineData(-2000011, true)]
    [InlineData(-2000032, true)]
    [InlineData(-2000170, true)]
    [InlineData(-2000171, true)]
    [InlineData(-2001320, false)]
    [InlineData(-2000151, false)]
    public void AnElementWhoseFacesTheFinalizationReads_KeepsThem(int category, bool keeps)
    {
        var (bytes, size) = Block();
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true };
        state.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        state.Records[Outside] = new ElementRecord { ElemId = Outside, CategoryId = category };
        state.UndrawnFaces = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);
        var info = new RevitFileInfo();

        ElementBuilder.BuildDiscoveredElement(Outside, state, info);

        var element = Assert.Single(info.Elements);
        Assert.Equal(category, element.CategoryId);
        Assert.Equal(keeps, element.Geometry!.FacesOnDemand == null);
        Assert.Equal(keeps ? 0 : 1, state.UndrawnFaces.Left.Value);
    }

    /// <summary>The finalization gives an element the category of its class or of its framed record whatever category it was
    /// built with: an element that will be a wall or a floor by that rule keeps its faces too.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AnElementThatItsClassMakesAWallOrAFloor_KeepsItsFaces(int by)
    {
        var (bytes, size) = Block();
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true };
        state.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        state.Records[Outside] = new ElementRecord { ElemId = Outside, CategoryId = -2000151 };
        ushort wallClass = TfClassRegistry.HighPurityClassCategory.First(pair => pair.Value == -2000011).Key;
        ushort otherClass = TfClassRegistry.HighPurityClassCategory.First(pair => pair.Value is not (-2000011 or -2000032 or -2000170 or -2000171)).Key;
        if (by == 0) state.ElemClassIdx[Outside] = wallClass;
        if (by == 1) state.CurrentFramedCategories[Outside] = -2000032;
        if (by == 2) state.ElemClassIdx[Outside] = otherClass;
        state.UndrawnFaces = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);
        var info = new RevitFileInfo();

        ElementBuilder.BuildDiscoveredElement(Outside, state, info);

        var element = Assert.Single(info.Elements);
        Assert.Equal(-2000151, element.CategoryId);
        Assert.Equal(by != 2, element.Geometry!.FacesOnDemand == null);
        Assert.Equal(by switch { 0 => -2000011, 1 => -2000032, _ => TfClassRegistry.HighPurityClassCategory[otherClass] }, ElementBuilder.CategoryOfClass(element, state));
    }

    /// <summary>A real read with the option: the reader asks the decoder to remember the bytes, makes its choice before the
    /// elements are built, and leaves no block remembering its stream; without the option none of it happens. The model and
    /// its scene are those of a read without the option.</summary>
    [Fact]
    public void SyntheticModel_TheOptionReachesTheDecoderAndTheChoice_AndTheModelAndTheSceneAreTheSame()
    {
        string path = TestFiles.Scratch($"undrawn-faces-{Guid.NewGuid():N}.rvt");
        SpatialPhaseTests.WriteSyntheticNativeR22ModelWithPhaseZero(path);
        try
        {
            var without = new RvtFileReader();
            var kept = without.Read(path);
            var with = new RvtFileReader(new RvtReaderOptions { UndrawnFacesOnDemand = true });
            var left = with.Read(path);

            Assert.Null(without.LastParsingState!.UndrawnFaces);
            Assert.False(without.LastParsingState.KeepBlockSources);
            Assert.NotNull(with.LastParsingState!.UndrawnFaces);
            Assert.True(with.LastParsingState.KeepBlockSources);
            Assert.Empty(with.LastParsingState.UndrawnFaces!.Blocks);
            Assert.NotEmpty(with.LastParsingState.GrepBlocks);
            Assert.All(with.LastParsingState.GrepBlocks.Values, block => Assert.Null(block.Source));
            Assert.All(without.LastParsingState.GrepBlocks.Values, block => Assert.Null(block.Source));
            Assert.Contains(kept.Elements, element => element.Geometry is { Faces.Count: > 0 });
            foreach (var element in left.Elements) _ = element.Geometry?.Faces;
            Assert.Null(DeepDifference.Of(kept.Elements, left.Elements, "_restOnDemand"));

            var options = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
            options.UndrawnFacesOnDemand = false;
            var expected = RvtSceneReader.Read(RvtDocument.Open(path, options), new RvtSceneOptions { ModelKey = "model" });
            var scene = RvtSceneReader.Read(RvtDocument.Open(path, RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null)), new RvtSceneOptions { ModelKey = "model" });
            Assert.NotEmpty(scene.Document.Elements);
            Assert.Equal(IOScene.SceneJson.Write(expected.Document), IOScene.SceneJson.Write(scene.Document));
        }
        finally { File.Delete(path); }
    }

    /// <summary>The geometry left to demand holds the bytes of its block and not the state of the read: it can be collected
    /// while the element lives, and the geometry comes back after that.</summary>
    [Fact]
    public void GeometryLeftToDemand_DoesNotHoldTheStateOfTheRead()
    {
        var (element, state) = Read();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(state.IsAlive, "the state of the read is still held");
        Assert.True(element.Geometry!.Faces.Count > 4);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (Element Element, WeakReference State) Read()
        {
            var (element, state) = Built(0, onDemand: true, shareEqualVertices: false);
            Assert.NotNull(element.Geometry!.FacesOnDemand);
            return (element, new WeakReference(state));
        }
    }

    /// <summary>One element with the real block, built by each of the three builds of the reader: a definition that is a block
    /// alone (0) and a record outside the exact element table (1), and an element of the table that is content of a family
    /// document (2). The reader then drops the blocks it decoded, as a scene read does.</summary>
    private static (Element Element, ParsingState State) Built(int kind, bool onDemand, bool shareEqualVertices)
    {
        var (bytes, size) = Block();
        // the block lies inside a stream, which is gone once the choice is made: the faces come back from the copy
        byte[] stream = [.. new byte[37], .. bytes, .. new byte[500]];
        uint owner = kind == 2 ? FamilyContent : Outside;
        var state = new ParsingState
        {
            ElemTable = new() { [InTable] = 0 }, KeepBlockSources = onDemand, SeparateFacesWithDistinctOpenings = true,
            ShareEqualVertices = shareEqualVertices,
        };
        state.GrepBlocks[owner] = GRepParserV2.Parse(stream, 37, size, shareEqualVertices: shareEqualVertices, keepSource: onDemand)!;
        if (kind == 1) state.Records[owner] = new ElementRecord { ElemId = owner };
        if (kind == 2)
        {
            state.ElemTable[owner] = 0;
            state.FamilyDocumentElements = new() { [owner] = (int)Family };
        }
        if (onDemand) state.UndrawnFaces = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);
        Array.Clear(stream);
        var info = new RevitFileInfo();
        switch (kind)
        {
            case 0: ElementBuilder.BuildBlockOnlyElement(owner, state, info); break;
            case 1: ElementBuilder.BuildDiscoveredElement(owner, state, info); break;
            default: ElementBuilder.BuildElemTableElement(owner, 0, state, info); break;
        }
        state.UndrawnFaces?.Blocks.Clear();
        state.ReleaseDecodedGeometry();
        return (info.Elements.Single(), state);
    }

    private static TfBlockDeserializer.NativeParams Native(params (string Name, int Value)[] fields)
    {
        var native = new TfBlockDeserializer.NativeParams();
        foreach (var (name, value) in fields) native.Fields[name] = value;
        return native;
    }
}
