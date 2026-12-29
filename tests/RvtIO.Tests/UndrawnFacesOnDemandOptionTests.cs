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

    [Theory]
    [InlineData(false, 1, false)]
    [InlineData(true, 0, false)]
    [InlineData(true, int.MaxValue, false)]
    [InlineData(true, 1, true)]
    public void WorkerReadsScratchOnlyForImmediateFaceDeferral(bool collected, int minimum, bool deferred)
    {
        var (bytes, size) = Block();
        var block = GRepParserV2.Parse(bytes, 0, size)!;
        int faces = block.FaceCount;
        using (var scratch = new MemoryStream())
        {
            var backing = new PartitionChunks.Backing(scratch);
            var job = new BlockParser.PendingGRep([], Outside, 0, size, false)
            {
                Stored = new PartitionChunks.Block(backing, backing.Add(bytes), 0, bytes.Length),
            };
            var state = new ParsingState
            {
                Chunks = new PartitionChunks(backing), KeepBlockSources = true,
                UndrawnFaces = new() { LeaveBlocks = true }, CollectedGReps = [[job]],
            };
            state.Records[Outside] = new ElementRecord { ElemId = Outside };
            if (minimum > 0) ElementBuilder.LeaveBlocksAtDecode(state, minimum, int.MaxValue);
            scratch.Position = 0;

            BlockParser.PrepareWorkerGeometry(state, job, block, collected);

            Assert.Equal(deferred ? bytes.Length : 0, scratch.Position);
            Assert.Equal(deferred, block.FacesOnDemand != null);
            Assert.Null(block.Source);
        }
        Assert.Equal(faces, block.Faces.Count);
    }

    [Fact]
    public void WorkerKeepsResidentSourceForTheLaterFaceChoice()
    {
        var (bytes, size) = Block();
        var block = GRepParserV2.Parse(bytes, 0, size)!;
        var job = new BlockParser.PendingGRep(bytes, Outside, 0, size, false);

        BlockParser.PrepareWorkerGeometry(new ParsingState { KeepBlockSources = true }, job, block, collected: true);

        Assert.Same(bytes, block.Source!.Value.Data);
        Assert.Equal(size, block.Source.Value.Size);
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

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void StoredPlacementLinksRespectTheFaceBudgetAndTheBlockBeingDecoded(int extra, bool whole)
    {
        var state = new ParsingState();
        var stored = new PartitionChunks.Block([], 0, 0, null);
        state.GrepBlocks.Set(1, new GRepData(), stored);
        state.GrepBlocks.MergeInstances(1, [new GRepInstance { SymbolElemId = 2, Transform = Rescaled }]);
        state.GrepBlocks.Set(2, Faces(ElementBuilder.ScaledComponentFaceBudget + extra), stored);

        Assert.Equal(whole, ElementBuilder.SymbolsPlacedWhole(state, []).Contains(2));
        Assert.Equal(whole, ElementBuilder.SymbolsReadByPlacements(state).Contains(2));
        Assert.Contains(2, ElementBuilder.SymbolsReadByPlacements(state, (2, Faces(1))));
        Assert.DoesNotContain(2, ElementBuilder.SymbolsPlacedWhole(state, [1]));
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
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(2, false, false)]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(2, true, false)]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(2, true, true)]
    public void AnElementNeverDrawn_BuiltByTheReader_GivesUpItsFaces_AndGivesTheGeometryOfAReadWithoutTheOption(int kind, bool shareEqualVertices,
        bool leaveBlocks)
    {
        var kept = Built(kind, onDemand: false, shareEqualVertices).Element;
        var (left, state) = Built(kind, onDemand: true, shareEqualVertices, leaveBlocks);
        // with the block left to demand the element took the geometry made before the faces went, and nothing was decoded twice
        Assert.Equal((leaveBlocks ? 1 : 0, 0), (state.UndrawnFaces!.BlocksLeft.Value, state.UndrawnFaces.BlocksDecodedAgain.Value));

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
        Assert.Equal(0, state.UndrawnFaces.BlocksDecodedAgain.Value);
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
        Assert.Equal(by switch { 0 => -2000011, 1 => -2000032, _ => TfClassRegistry.HighPurityClassCategory[otherClass] }, ElementBuilder.CategoryOfClass(element.Id, element.NativeHeaderCategoryId, state));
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

    /// <summary>A block gives up its faces, its inactive faces, its mesh nodes, their measures and its solids, and answers the
    /// number of its faces, the most frequent material and style and what the faces name from a summary. A read of any of
    /// the five decodes it again, once, and the block is the block it was, field by field.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ABlockLeftToDemand_AnswersFromItsSummary_AndComesBackWhole_WhicheverOfItsListsIsRead(int first)
    {
        var (bytes, size) = Block();
        var whole = GRepParserV2.Parse(bytes, 0, size)!;
        var block = GRepParserV2.Parse(bytes, 0, size)!;
        var summary = new GRepData.FaceSummary(block.Faces.Count, ElementBuilder.MostFrequentMaterialAndStyle(block).Material,
            ElementBuilder.MostFrequentMaterialAndStyle(block).Style, ElementBuilder.NamedByFaces(block.Faces).ToArray());
        int decoded = 0;

        block.LeaveFacesToDemand(summary, () => { decoded++; return GRepParserV2.Parse(bytes, 0, size); });

        Assert.Same(summary, block.FacesOnDemand);
        Assert.Equal(whole.Faces.Count, block.FaceCount);
        Assert.Equal(ElementBuilder.MostFrequentMaterialAndStyle(whole), ElementBuilder.MostFrequentMaterialAndStyle(block));
        Assert.Equal(whole.BoundingBox, block.BoundingBox);
        Assert.Equal(0, decoded);
        object? read = first switch { 0 => block.Faces, 1 => block.Solids, 2 => block.InactiveFaces, 3 => block.MeshNodes, _ => block.NodeMeasures };
        Assert.Equal(1, decoded);
        Assert.Null(block.FacesOnDemand);
        Assert.Equal(whole.Faces.Count, block.FaceCount);
        Assert.Null(DeepDifference.Of(whole, block, "_summary"));
        _ = block.Faces.Count + block.Solids.Count;
        Assert.Equal(1, decoded);
        GC.KeepAlive(read);
    }

    /// <summary>The block as the reader leaves it: its summary is the number of its faces, their most frequent material and
    /// style and what they name, and the bytes it is decoded from again are its own, giving the block it was.</summary>
    [Fact]
    public void ABlockLeftByTheReader_HasTheSummaryOfItsFaces_AndIsDecodedAgainFromItsOwnBytes()
    {
        var (bytes, size) = Block();
        var whole = GRepParserV2.Parse(bytes, 0, size)!;
        byte[] stream = [.. new byte[11], .. bytes, .. new byte[300]];
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true };
        state.GrepBlocks[Outside] = GRepParserV2.Parse(stream, 11, size, keepSource: true)!;
        state.GrepBlocks[Member] = GRepParserV2.Parse(stream, 11, size, keepSource: true)!;

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue, leaveBlocks: true);
        Array.Clear(stream);

        Assert.Equal(2, chosen.BlocksLeft.Value);
        Assert.Equal(new uint[] { Member, Outside }, chosen.Prebuilt.Keys.Order());
        var block = state.GrepBlocks[Outside];
        var summary = block.FacesOnDemand!;
        Assert.Equal(whole.Faces.Count, summary.Count);
        Assert.Equal(ElementBuilder.MostFrequentMaterialAndStyle(whole), (summary.Material, summary.Style));
        Assert.Equal(ElementBuilder.NamedByFaces(whole.Faces), summary.Named);
        Assert.Equal(0, chosen.BlocksDecodedAgain.Value);

        Assert.Equal(whole.Faces.Count, block.Faces.Count);
        Assert.Equal(1, chosen.BlocksDecodedAgain.Value);
        Assert.Null(DeepDifference.Of(whole, block, "_summary"));
        Assert.NotNull(state.GrepBlocks[Member].FacesOnDemand);
    }

    /// <summary>A large block of an owner that waits (a record outside the exact element table, content of a family document)
    /// gives up its faces in the decode itself, before it is stored: when it is the only block collected for its owner, and no
    /// placement of the blocks stored so far reads it. What the decode did not let go, the choice made when all blocks are
    /// decoded does, where it may; and the block that comes back is the block that was decoded.</summary>
    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    [InlineData(3, false, false)]
    [InlineData(4, false, true)]
    [InlineData(5, false, true)]
    [InlineData(6, false, true)]
    [InlineData(7, true, true)]
    [InlineData(8, true, true)]
    public void ALargeBlockOfAnOwnerThatWaits_GivesUpItsFacesAsSoonAsItIsDecoded(int why, bool atDecode, bool atTheChoice)
    {
        var (bytes, size) = Block();
        var state = new ParsingState
        {
            ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true, UndrawnFaces = new() { LeaveBlocks = true },
        };
        // 0: a record outside the table; 3: an owner of the table that is no content of a family document may be drawn;
        // 7: content of a family document
        uint owner = why switch { 3 => InTable, 7 => FamilyContent, _ => Outside };
        // 5: a definition that is a block alone is decoded with the blocks that place it, and waits for the choice
        if (why != 5) state.Records[owner] = new ElementRecord { ElemId = owner };
        if (why == 7)
        {
            state.ElemTable[owner] = 0;
            state.FamilyDocumentElements = new() { [owner] = (int)Family };
        }
        var job = new BlockParser.PendingGRep(bytes, owner, 0, size, false);
        // 1: two blocks were collected for the owner, and the second may replace the first; 8: a cutter of the family of the
        // same owner is no block of the owner
        state.CollectedGReps = [[job], why == 1 ? [job] : why == 8 ? [job with { IsFamilyCut = true }] : []];
        // 2: a block that is stored places it whole
        if (why == 2) state.GrepBlocks[Member] = new GRepData { Instances = [new GRepInstance { SymbolElemId = (int)owner, Transform = Identity }] };
        // 6: the own root of a wall, whose block the read may replace by the native body
        if (why == 6) state.OwnedElementClassRoots[owner] = new(1, 3524);
        // 4: it has fewer faces than the blocks that go at once
        ElementBuilder.LeaveBlocksAtDecode(state, minFaces: why == 4 ? int.MaxValue : 1, bytesPerFace: int.MaxValue);

        BlockParser.ApplyPendingGReps(state, state.CollectedGReps[0]);

        var undrawn = state.UndrawnFaces!;
        var block = state.GrepBlocks[owner];
        Assert.Equal(atDecode, block.FacesOnDemand != null);
        Assert.Equal(atDecode ? 1 : 0, undrawn.BlocksLeftAtDecode.Value);
        Assert.Equal(atDecode, undrawn.Prebuilt.ContainsKey(owner));
        Assert.Equal(atDecode, block.Source == null);

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);

        Assert.Same(undrawn, chosen);
        Assert.Null(chosen.AtDecode);
        Assert.All(state.GrepBlocks.Values, each => Assert.Null(each.Source));
        Assert.Equal(atTheChoice, block.FacesOnDemand != null);
        Assert.Equal(atTheChoice ? 1 : 0, chosen.BlocksLeft.Value);
        Assert.Equal(0, chosen.BlocksDecodedAgain.Value);

        // the element takes the geometry made when the faces went, and it is the element of a read without the option
        if (why is 0 or 7)
        {
            var plain = new ParsingState { ElemTable = new(state.ElemTable), FamilyDocumentElements = state.FamilyDocumentElements };
            plain.GrepBlocks[owner] = GRepParserV2.Parse(bytes, 0, size)!;
            plain.Records[owner] = new ElementRecord { ElemId = owner };
            var (kept, left) = (new RevitFileInfo(), new RevitFileInfo());
            if (why == 0) ElementBuilder.BuildDiscoveredElement(owner, plain, kept); else ElementBuilder.BuildElemTableElement(owner, 0, plain, kept);
            if (why == 0) ElementBuilder.BuildDiscoveredElement(owner, state, left); else ElementBuilder.BuildElemTableElement(owner, 0, state, left);
            Assert.NotNull(left.Elements.Single().Geometry!.FacesOnDemand);
            Assert.Empty(chosen.Prebuilt);
            Assert.Equal(kept.Elements.Single().Geometry!.Faces.Count, left.Elements.Single().Geometry!.Faces.Count);
            Assert.Null(DeepDifference.Of(kept.Elements.Single(), left.Elements.Single(), "_restOnDemand"));
            Assert.Equal((1, 0), (chosen.Rebuilt.Value, chosen.BlocksDecodedAgain.Value));
        }
        Assert.Null(DeepDifference.Of(GRepParserV2.Parse(bytes, 0, size)!, WithItsFaces(block), "_summary"));
        Assert.Equal(atTheChoice ? 1 : 0, chosen.BlocksDecodedAgain.Value);

        static GRepData WithItsFaces(GRepData block) { _ = block.Faces; return block; }
    }

    /// <summary>The blocks of a batch are decoded side by side, and each owner that waits lets its own block go: every one of
    /// them, once, with a geometry for its element.</summary>
    [Fact]
    public void TheBlocksOfABatch_GiveUpTheirFacesSideBySide()
    {
        var (bytes, size) = Block();
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true, UndrawnFaces = new() { LeaveBlocks = true } };
        var owners = Enumerable.Range(100, 64).Select(id => (uint)id).ToArray();
        foreach (uint owner in owners) state.Records[owner] = new ElementRecord { ElemId = owner };
        state.CollectedGReps = [owners.Select(owner => new BlockParser.PendingGRep(bytes, owner, 0, size, false)).ToList(), []];
        ElementBuilder.LeaveBlocksAtDecode(state, minFaces: 1, bytesPerFace: int.MaxValue);

        BlockParser.ApplyPendingGReps(state, state.CollectedGReps[0]);

        Assert.Equal(owners.Length, state.UndrawnFaces!.BlocksLeftAtDecode.Value);
        Assert.Equal(owners.Length, state.UndrawnFaces.BlocksLeft.Value);
        Assert.Equal(owners, state.UndrawnFaces.Prebuilt.Keys.Order());
        Assert.All(owners, owner => Assert.NotNull(state.GrepBlocks[owner].FacesOnDemand));
        Assert.All(owners, owner => Assert.Same(state.GrepBlocks[owner], state.UndrawnFaces.Prebuilt[owner].Block));
    }

    /// <summary>A geometry made ahead is the geometry of the block it was made from: when another block has taken the place of
    /// that one, the element is built from the block that is there.</summary>
    [Fact]
    public void AGeometryMadeAhead_IsNotTakenForABlockThatReplacedItsOwn()
    {
        var (bytes, size) = Block();
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true };
        state.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        state.UndrawnFaces = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue, leaveBlocks: true);
        Assert.True(state.UndrawnFaces.Prebuilt.ContainsKey(Outside));
        state.GrepBlocks[Outside] = new GRepData { Faces = [new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], Origin = [0, 0, 0], XVector = [0, 0, 1] }] };
        var info = new RevitFileInfo();

        ElementBuilder.BuildBlockOnlyElement(Outside, state, info);

        var geometry = info.Elements.Single().Geometry!;
        Assert.Null(geometry.FacesOnDemand);
        Assert.Single(geometry.Faces);
        Assert.Equal(0, state.UndrawnFaces.Left.Value);
    }

    /// <summary>A project read by its own class schema builds no element from a record outside the element table: the block of
    /// such an owner gives up its faces, and no geometry is made for an element that will not be. A definition that is a
    /// block alone is built, and gets its geometry.</summary>
    [Fact]
    public void ABlockWhoseOwnerGetsNoElement_GivesUpItsFaces_AndNoGeometryIsMadeForIt()
    {
        var (bytes, size) = Block();
        var state = new ParsingState
        {
            ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true, WideSchema = new FileSchema(new SchemaDocument()),
        };
        state.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        state.Records[Outside] = new ElementRecord { ElemId = Outside };
        state.GrepBlocks[Member] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue, leaveBlocks: true);

        Assert.Equal(2, chosen.BlocksLeft.Value);
        Assert.NotNull(state.GrepBlocks[Outside].FacesOnDemand);
        Assert.Equal(new uint[] { Member }, chosen.Prebuilt.Keys);
    }

    /// <summary>Each of the five lists set by a caller on a block left to demand stays, after the lists that went have come
    /// back: the second decode does not run over it.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AListSetByACallerOnABlockLeftToDemand_Stays_AndTheRestComesBack(int which)
    {
        var (bytes, size) = Block();
        var whole = GRepParserV2.Parse(bytes, 0, size)!;
        var block = GRepParserV2.Parse(bytes, 0, size)!;
        int decoded = 0;
        block.LeaveFacesToDemand(new GRepData.FaceSummary(block.Faces.Count, -1, -1, []), () => { decoded++; return GRepParserV2.Parse(bytes, 0, size); });
        var faces = new List<GRepFace>(); var inactive = new List<GRepFace>(); var nodes = new List<GeometryNode>();
        var measures = new List<MeshNodeMeasure>(); var solids = new List<GRepSolid>();

        switch (which)
        {
            case 0: block.Faces = faces; break;
            case 1: block.InactiveFaces = inactive; break;
            case 2: block.MeshNodes = nodes; break;
            case 3: block.NodeMeasures = measures; break;
            default: block.Solids = solids; break;
        }

        Assert.Equal(1, decoded);
        Assert.Null(block.FacesOnDemand);
        if (which == 0) Assert.Same(faces, block.Faces); else Assert.Equal(whole.Faces.Count, block.Faces.Count);
        if (which == 1) Assert.Same(inactive, block.InactiveFaces); else Assert.Equal(whole.InactiveFaces?.Count, block.InactiveFaces?.Count);
        if (which == 2) Assert.Same(nodes, block.MeshNodes); else Assert.Equal(whole.MeshNodes?.Count, block.MeshNodes?.Count);
        if (which == 3) Assert.Same(measures, block.NodeMeasures); else Assert.Equal(whole.NodeMeasures?.Count, block.NodeMeasures?.Count);
        if (which == 4) Assert.Same(solids, block.Solids); else Assert.Equal(whole.Solids.Count, block.Solids.Count);
        Assert.Equal(1, decoded);
    }

    /// <summary>A block that does not decode again to the faces it gave fails the read of its faces and stays left to demand;
    /// a list set by a caller stays, after the lists that went have come back.</summary>
    [Fact]
    public void ABlockLeftToDemand_ThatDoesNotComeBackAsItWas_FailsTheRead_AndAListSetByACallerStays()
    {
        var (bytes, size) = Block();
        var block = GRepParserV2.Parse(bytes, 0, size)!;
        var whole = GRepParserV2.Parse(bytes, 0, size)!;
        var summary = new GRepData.FaceSummary(block.Faces.Count, -1, -1, []);
        int decoded = 0;
        block.LeaveFacesToDemand(summary, () => ++decoded switch { 1 => null, 2 => new GRepData(), _ => GRepParserV2.Parse(bytes, 0, size) });

        Assert.Throws<InvalidOperationException>(() => block.Faces);
        Assert.Throws<InvalidOperationException>(() => block.Solids);
        Assert.Same(summary, block.FacesOnDemand);
        var set = new List<GRepSolid>();
        block.Solids = set;

        Assert.Same(set, block.Solids);
        Assert.Null(block.FacesOnDemand);
        Assert.Equal(whole.Faces.Count, block.Faces.Count);
        Assert.Equal(3, decoded);
    }

    /// <summary>What the faces name is what the reader follows from a block: each material and each graphics style once, in
    /// the order the faces first name them, the material of a face before its style.</summary>
    [Fact]
    public void NamedByFaces_AreTheMaterialsAndStyles_EachOnce_InTheOrderTheFacesFirstNameThem()
    {
        List<GRepFace> faces =
        [
            new() { RenderStyleId = 7, GeometryStyle = 3 }, new() { RenderStyleId = null, GeometryStyle = 0 },
            new() { RenderStyleId = 5, GeometryStyle = 3 }, new() { RenderStyleId = 7, GeometryStyle = 9 }, new() { RenderStyleId = -1, GeometryStyle = -1 },
        ];

        Assert.Equal(new[] { (false, 7), (true, 3), (false, 5), (true, 9) }, ElementBuilder.NamedByFaces(faces));
        var block = new GRepData { Faces = faces };
        Assert.Equal((7, 3), ElementBuilder.MostFrequentMaterialAndStyle(block));
        Assert.Equal((-1, -1), ElementBuilder.MostFrequentMaterialAndStyle(new GRepData { Faces = [new GRepFace()] }));
    }

    /// <summary>Symbols clipped to the box of the element that places them: an element that may be drawn is drawn from the
    /// clipped faces and keeps them; one that is never drawn gives them up, unless the finalization measures it or the blocks
    /// held to build them again have more faces than it gives up. The faces read later, after the read has dropped the
    /// blocks it decoded, are the faces a read without the options keeps.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void SymbolsClippedToTheBoxOfAnElement_AreLeftToDemand_WhenTheElementIsNeverDrawn(int why, bool left)
    {
        var kept = Placed(new ParsingState());
        // 0: an element that may be drawn
        var state = new ParsingState { PlacedFaces = new(), UndrawnFaces = new() { NeverDrawn = why == 0 ? [] : [Outside] } };
        var element = Placed(state);

        // 5: symbols placed whole are given up by every element, and are no clipped ones
        Assert.Equal(why != 5, kept.Geometry!.PlacedSymbolClipped);
        Assert.Single(kept.Geometry.Faces);
        Assert.Equal(left, element.Geometry!.FacesOnDemand != null);
        Assert.Equal(left && why != 5 ? 1 : 0, state.PlacedFaces.LeftClipped.Value);
        // a block is held for the faces that were given up, and for no others
        Assert.Equal(left ? new[] { InTable, Outside } : Array.Empty<uint>(), state.PlacedFaces.Blocks.Keys.Order());
        state.PlacedFaces.Detach(state);
        state.ReleaseDecodedGeometry();
        Assert.Equal(0, state.PlacedFaces.Rebuilt.Value);

        Assert.Single(element.Geometry.Faces);
        Assert.Null(DeepDifference.Of(kept, element));
        Assert.Equal(left ? 1 : 0, state.PlacedFaces.Rebuilt.Value);

        Element Placed(ParsingState of)
        {
            var symbol = new GRepData
            {
                Faces = [new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], Origin = [0, 0, 0], XVector = [0, 0, 1], RenderStyleId = 42 }],
            };
            // 4: a face of the symbol that the box cuts away: the block has more faces than the element would give up
            if (why == 4) symbol.Faces.Add(new GRepFace { Vertices = [[5, 0, 0], [6, 0, 0], [5, 1, 0]], Origin = [5, 0, 0], XVector = [0, 0, 1] });
            of.GrepBlocks[InTable] = symbol;
            of.GrepBlocks[Outside] = new GRepData
            {
                BoundingBox = why == 5 ? [-9, -9, -9, 9, 9, 9] : [0.5, 0, 0, 1, 1, 1],
                Instances = [new GRepInstance { SymbolElemId = (int)InTable, Transform = Identity }],
            };
            // 2: a mullion, which the finalization measures; 3: a wall by its class
            of.Records[Outside] = new ElementRecord { ElemId = Outside, CategoryId = why == 2 ? -2000171 : -2000151 };
            if (why == 3) of.ElemClassIdx[Outside] = TfClassRegistry.HighPurityClassCategory.First(pair => pair.Value == -2000011).Key;
            var info = new RevitFileInfo();
            ElementBuilder.BuildDiscoveredElement(Outside, of, info);
            return Assert.Single(info.Elements);
        }
    }

    /// <summary>The owners that are never drawn are remembered past the choice only for a read that leaves placed faces to
    /// demand: nothing else asks for them while the elements are built.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheChoice_RemembersTheOwnersNeverDrawn_OnlyForAReadThatLeavesPlacedFacesToDemand(bool placedFaces)
    {
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, PlacedFaces = placedFaces ? new ParsingState.PlacedFaceSource() : null };
        state.GrepBlocks[Outside] = Faces(1);

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true);

        if (placedFaces) Assert.Equal(new HashSet<uint> { Outside }, chosen.NeverDrawn);
        else Assert.Null(chosen.NeverDrawn);
    }

    /// <summary>The placements that read the faces of a symbol are found as the builder places: through nested symbols with the
    /// transforms composed, stopping at a box (a symbol of more faces than the budget at a rescaled placement) and at a symbol
    /// that places itself, from the blocks of every owner, the placement records and the computed symbols.</summary>
    [Fact]
    public void SymbolsReadByPlacements_AreFoundThroughNestedPlacements_WithComposedTransforms_ButForTheBoxes()
    {
        const int plain = 50, nesting = 51, large = 52, largeUnderAScale = 53, byRecord = 54, computed = 55, onlyBoxed = 56, self = 57, child = 58;
        double[] enlarged = [100, 0, 0, 0, 100, 0, 0, 0, 100, 0, 0, 0];
        var state = new ParsingState();
        foreach (int id in new[] { large, largeUnderAScale, onlyBoxed }) state.GrepBlocks[(uint)id] = Faces(ElementBuilder.ScaledComponentFaceBudget + 1);
        state.GrepBlocks[plain] = Faces(3);
        state.GrepBlocks[child] = Faces(3);
        // a symbol that places a large one rescaled (a box), another large one enlarged back to its size (read), and itself
        state.GrepBlocks[nesting] = new GRepData
        {
            Instances =
            [
                new GRepInstance { SymbolElemId = onlyBoxed, Transform = Rescaled },
                new GRepInstance { SymbolElemId = largeUnderAScale, Transform = enlarged },
                new GRepInstance { SymbolElemId = nesting, Transform = Identity },
            ],
        };
        state.GrepBlocks[self] = new GRepData { Instances = [new GRepInstance { SymbolElemId = self, Transform = Identity }, new GRepInstance { SymbolElemId = child, Transform = Identity }] };
        state.GrepBlocks[Outside] = new GRepData
        {
            Instances =
            [
                new GRepInstance { SymbolElemId = plain, Transform = Identity },
                new GRepInstance { SymbolElemId = nesting, Transform = Rescaled },
                new GRepInstance { SymbolElemId = large, Transform = Identity },
                new GRepInstance { SymbolElemId = 999, Transform = Identity },
                new GRepInstance { SymbolElemId = plain, Transform = [1, 0, 0] },
            ],
        };
        state.FamilyInstanceTransforms[2] = new FamilyInstanceData { SymbolId = byRecord, Trf = Identity };
        state.GrepBlocks[byRecord] = Faces(3);
        state.FamilyInstanceTransforms[3] = new FamilyInstanceData { SymbolId = self, Trf = Identity };
        state.ComputedFamilySymbols[4] = (1, new TfBlockDeserializer.ComputedFamilySymbol(computed, 0, 0, 0) { Transform = Identity });

        var read = ElementBuilder.SymbolsReadByPlacements(state);

        // under the placement rescaled by 0.01 the symbol enlarged by 100 is at its own size again, and the one rescaled once more is a box
        Assert.Equal(new HashSet<int> { plain, nesting, largeUnderAScale, large, byRecord, self, child, computed }, read);
    }

    /// <summary>A large symbol placed as its box is placed the same from a block that has given up its faces as from the block
    /// with its faces, and the block is not decoded for it.</summary>
    [Fact]
    public void ASymbolPlacedAsItsBox_IsPlacedTheSame_FromABlockLeftToDemand_WithoutDecodingIt()
    {
        var (bytes, size) = Block();
        var full = new ParsingState();
        var hollow = new ParsingState();
        int decoded = 0;
        foreach (var state in new[] { full, hollow })
        {
            var block = GRepParserV2.Parse(bytes, 0, size)!;
            block.Faces.AddRange(Enumerable.Range(0, ElementBuilder.ScaledComponentFaceBudget).Select(i => new GRepFace { RenderStyleId = 5 + i % 2, GeometryStyle = 3 }));
            state.GrepBlocks[Outside] = block;
        }
        var summarized = hollow.GrepBlocks[Outside];
        summarized.LeaveFacesToDemand(new GRepData.FaceSummary(summarized.Faces.Count, ElementBuilder.MostFrequentMaterialAndStyle(summarized).Material,
            ElementBuilder.MostFrequentMaterialAndStyle(summarized).Style, ElementBuilder.NamedByFaces(summarized.Faces).ToArray()), () => { decoded++; return null; });

        var boxed = new StrongBox<bool>();
        var expected = ElementBuilder.BuildPlacedSymbolGeometry((int)Outside, Rescaled, full, [], placedBox: new StrongBox<bool>());
        var actual = ElementBuilder.BuildPlacedSymbolGeometry((int)Outside, Rescaled, hollow, [], placedBox: boxed);

        Assert.True(boxed.Value);
        Assert.Equal(6, expected!.Faces.Count);
        Assert.Null(DeepDifference.Of(expected, actual));
        Assert.Equal(0, decoded);
        Assert.NotNull(summarized.FacesOnDemand);
    }

    /// <summary>A chosen block keeps its faces until its element is built when a placement reads them, when the block has
    /// another detail level, or when the element will have a category whose faces the read measures; its element still gives
    /// up its own faces afterwards.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void AChosenBlock_KeepsItsFaces_WhenAPlacementOrTheReadNeedsThem(int why)
    {
        var (bytes, size) = Block();
        var state = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true };
        state.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        // 0: nothing needs them
        if (why == 1) state.GrepBlocks[Member] = new GRepData { Instances = [new GRepInstance { SymbolElemId = (int)Outside, Transform = Identity }] };
        if (why == 1) state.NativeParams[300] = Native(("1333:m_definingGroupInstId", (int)Member));
        if (why == 2) state.GrepBlocks[Outside].Coarse = new GRepData();
        if (why == 3) state.Records[Outside] = new ElementRecord { ElemId = Outside, CategoryId = -2000038 };
        if (why == 4) state.CurrentFramedCategories[Outside] = -2000011;
        // a placement record of the owner itself: its symbol is placed into a geometry of fewer than three faces
        if (why == 5) state.FamilyInstanceTransforms[Outside] = new FamilyInstanceData { SymbolId = 999, Trf = Identity };
        // a face drawn from its envelope: the geometry then holds vertices and edges besides the faces
        if (why == 6) state.GrepBlocks[Outside].Faces.Add(new GRepFace { Envelope = [0, 0, 1, 1] });
        if (why == 7) state.GrepBlocks[Outside].Medium = new GRepData();

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue, leaveBlocks: true);

        Assert.Contains(Outside, chosen.Blocks.Keys);
        Assert.Equal(why == 0, state.GrepBlocks[Outside].FacesOnDemand != null);
        Assert.Equal(why == 0 ? 1 : 0, chosen.BlocksLeft.Value);
        Assert.Equal(why == 0, chosen.Prebuilt.ContainsKey(Outside));
        // without the request no block gives up its faces
        var again = new ParsingState { ElemTable = new() { [InTable] = 0 }, KeepBlockSources = true };
        again.GrepBlocks[Outside] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;
        Assert.Empty(ElementBuilder.ChooseUndrawnFaces(again, elemTableIsExact: true, bytesPerFace: int.MaxValue).Prebuilt);
        Assert.Null(again.GrepBlocks[Outside].FacesOnDemand);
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
    private static (Element Element, ParsingState State) Built(int kind, bool onDemand, bool shareEqualVertices, bool leaveBlocks = false)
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
        if (onDemand)
        {
            state.UndrawnFaces = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue, leaveBlocks: leaveBlocks);
            Assert.Equal(leaveBlocks, state.GrepBlocks[owner].FacesOnDemand != null);
            Assert.Equal(leaveBlocks ? [owner] : [], state.UndrawnFaces.Prebuilt.Keys);
        }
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
