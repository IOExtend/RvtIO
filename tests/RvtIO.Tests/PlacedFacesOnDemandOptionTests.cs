using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using IOScene;
using RvtIO.Diff;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.PlacedFacesOnDemand"/>: an element whose geometry is exactly its symbols placed does not
/// keep the placed faces, and gives the same faces when they are read.</summary>
public class PlacedFacesOnDemandOptionTests
{
    private const int NestedId = 6, SymbolId = 5, InstanceId = 9;
    private static readonly double[] Identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];

    [Fact]
    public void OffByDefault_AndASceneReadTurnsItOn()
    {
        Assert.False(new RvtReaderOptions().PlacedFacesOnDemand);
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).PlacedFacesOnDemand);
    }

    /// <summary>A comparison of two files reads each with the options it is given: every yes-or-no option reaches its reader.</summary>
    [Fact]
    public void TheDifferReadsWithEveryYesOrNoOptionItIsGiven()
    {
        foreach (var option in typeof(RvtReaderOptions).GetProperties()
            .Where(property => property.PropertyType == typeof(bool) && property.CanWrite && property.GetCustomAttribute<ObsoleteAttribute>() == null))
        {
            var given = new RvtReaderOptions();
            bool changed = !(bool)option.GetValue(given)!;
            option.SetValue(given, changed);

            var read = RvtRevisionDiffer.CloneReaderOptions(given, new RvtReadDiagnostics());

            Assert.True(changed == (bool)option.GetValue(read)!, option.Name);
        }
    }

    [Fact]
    public void FacesLeftToDemand_AreBuiltOnceWhenRead_AndTheFactsAnswerUntilThen()
    {
        var face = new GeoFace();
        var geometry = new GeometryData { Faces = [face] };
        int built = 0;

        geometry.LeaveFacesToDemand(new GeometryData.FaceFacts(1, true, false, null), () => { built++; return [face]; });

        Assert.Equal(new GeometryData.FaceFacts(1, true, false, null), geometry.FacesOnDemand);
        Assert.Equal(0, built);
        Assert.Same(face, Assert.Single(geometry.Faces));
        Assert.Same(face, Assert.Single(geometry.Faces));
        Assert.Equal(1, built);
        Assert.Null(geometry.FacesOnDemand);
    }

    /// <summary>Readers on many threads get one list: one of them builds it, the others wait.</summary>
    [Fact]
    public void FacesLeftToDemand_AreBuiltOnce_AlsoWhenManyThreadsReadThem()
    {
        var geometry = new GeometryData();
        int built = 0;
        geometry.LeaveFacesToDemand(new GeometryData.FaceFacts(1, false, false, null), () =>
        {
            Interlocked.Increment(ref built);
            Thread.Sleep(50);
            return [new GeoFace()];
        });
        var read = new List<GeoFace>[16];

        Parallel.For(0, read.Length, new ParallelOptions { MaxDegreeOfParallelism = read.Length }, reader => read[reader] = geometry.Faces);

        Assert.Equal(1, built);
        Assert.All(read, faces => Assert.Same(read[0], faces));
    }

    [Fact]
    public void FacesSetByACaller_ReplaceTheOnesLeftToDemand()
    {
        var geometry = new GeometryData();
        geometry.LeaveFacesToDemand(new GeometryData.FaceFacts(1, false, false, null), () => throw new InvalidOperationException());

        geometry.Faces = [];

        Assert.Null(geometry.FacesOnDemand);
        Assert.Empty(geometry.Faces);
    }

    /// <summary>A caller sets the faces while a reader is building the ones left to demand: the list that was set stays.</summary>
    [Fact]
    public void FacesSetByACaller_Stay_AlsoWhenAReaderIsBuildingTheOnesLeftToDemand()
    {
        var geometry = new GeometryData();
        using var building = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        geometry.LeaveFacesToDemand(new GeometryData.FaceFacts(1, false, false, null), () =>
        {
            building.Set();
            finish.Wait();
            return [new GeoFace()];
        });
        var set = new List<GeoFace>();
        var reader = new Thread(() => _ = geometry.Faces);
        var caller = new Thread(() => geometry.Faces = set);

        reader.Start();
        building.Wait();
        caller.Start();
        // the caller either waits for the reader or has already set its list
        SpinWait.SpinUntil(() => !caller.IsAlive || caller.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(10));
        finish.Set();
        reader.Join();
        caller.Join();

        Assert.Same(set, geometry.Faces);
    }

    /// <summary>An instance built by the element builder of the reader, as a read builds it: with the option its placed faces
    /// are left to demand with the facts of the faces a read without the option keeps, and they are built, the same faces,
    /// from the blocks kept for them after the read has dropped its own.</summary>
    [Fact]
    public void AnInstanceBuiltByTheReader_LeavesItsPlacedFacesToDemand_AndGivesTheFacesOfAReadWithoutTheOption()
    {
        var kept = BuiltInstance(onDemand: false).Instance;
        var left = BuiltInstance(onDemand: true).Instance;

        Assert.Null(kept.Geometry!.FacesOnDemand);
        // two placements of the triangle of the symbol and of the triangle it places itself
        Assert.Equal(4, kept.Geometry.Faces.Count);
        var facts = left.Geometry!.FacesOnDemand;
        Assert.NotNull(facts);
        Assert.Equal(kept.Geometry.Faces.Count, facts.Count);
        Assert.Equal(kept.Geometry.Faces.Any(face => face.GeometryNode > 0), facts.AnyTakenNode);
        Assert.Equal(ProductRules.HasOnlyUnfilledFaces(kept), ProductRules.HasOnlyUnfilledFaces(left));
        Assert.Equal(SolidQuantities.OfSingleClosedShell(kept.Geometry), SolidQuantities.OfSingleClosedShell(left.Geometry));
        Assert.False(ProductRules.IsGeometrylessUnresolvedWall(left));
        Assert.Equal(Digest(kept, withFaces: false), Digest(left, withFaces: false));
        // none of the questions above built the faces
        Assert.NotNull(left.Geometry.FacesOnDemand);

        Assert.Equal(Digest(kept.Geometry.Faces), Digest(left.Geometry.Faces));
        Assert.Null(left.Geometry.FacesOnDemand);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CachedPlacementPreservesWholeTopologyAndFacesBeforeAndAfterDetach(bool detach)
    {
        Element Read(bool defer)
        {
            var state = new ParsingState
            {
                KeepExportProvenance = false, PlacedFaces = defer ? new() : null,
                GrepBlocks = new(new GeometryReplayArchive(new PartitionChunks.Backing(new MemoryStream()))),
            };
            var stored = new PartitionChunks.Block([], 0, 0, null);
            var symbol = new GRepData
            {
                Faces = [Triangle(0).Faces[0], Triangle(2).Faces[0], Triangle(4).Faces[0], Triangle(6).Faces[0]],
                Solids = [new GRepSolid { IsClosed = false, FaceIndices = [0, 1, 2, 3] }],
            };
            state.GrepBlocks.Set(SymbolId, symbol, stored);
            state.GrepBlocks.Set(NestedId, Triangle(100), stored);
            state.GrepBlocks.Set(InstanceId, new GRepData
            {
                BoundingBox = [0, 0, 0, 7, 1, 0],
                Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }],
            }, stored);
            state.Records[InstanceId] = new ElementRecord { ElemId = InstanceId };
            state.FamilyInstanceTransforms[InstanceId] = new FamilyInstanceData { SymbolId = NestedId, Trf = Identity };
            state.GrepBlocks.BeginFinePlacementCache(block => ElementBuilder.BuildGeometryData(block));
            var element = ElementBuilder.CreateElemTableElement(InstanceId, 0, state, []);
            state.GrepBlocks.EndFinePlacementCache();
            if (defer)
            {
                Assert.Equal(0, state.PlacedFaces!.Rebuilt.Value);
                Assert.Equal(4, element.Geometry!.FacesOnDemand!.Count);
                if (detach)
                {
                    state.PlacedFaces.Detach(state);
                    state.ReleaseDecodedGeometry();
                }
            }
            return element;
        }

        var ordinary = Read(false);
        var deferred = Read(true);
        Assert.Equal(Digest(ordinary, withFaces: false), Digest(deferred, withFaces: false));
        Assert.NotNull(deferred.Geometry!.FacesOnDemand);
        Assert.Equal(Digest(ordinary.Geometry!.Faces), Digest(deferred.Geometry.Faces));
        Assert.Null(deferred.Geometry.FacesOnDemand);
    }

    [Fact]
    public void WholePlacementChecksClippingAcrossAllFacesAfterDiscardingShortLoops()
    {
        double[] box = [0, 0, 0, 5, 1, 1];
        List<GeoFace> faces = [Polygon(0), Polygon(2), Polygon(6)];
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, box));

        faces[0].InnerVertices = [[[0.1, 0.1, 0], [0.2, 0.1, 0], [0.1, 0.2, 0]], [[8, 0, 0]]];
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, box));
        var placed = ElementBuilder.TransformGeometry(new GeometryData { Faces = faces }, Identity);
        Assert.Equal(2, ElementBuilder.ClipGeometryToBounds(placed!, box)!.Faces.Count);

        faces[0].InnerVertices![1].AddRange([[9, 0, 0], [8, 1, 0]]);
        var facts = ElementBuilder.WholePlacementFacts(faces, Identity, box);
        Assert.Equal(3, facts!.Count);
        placed = ElementBuilder.TransformGeometry(new GeometryData { Faces = faces }, Identity);
        Assert.Same(placed, ElementBuilder.ClipGeometryToBounds(placed!, box));
    }

    [Fact]
    public void WholePlacementRejectsDuplicateRingsCollapsedCornersAndNonFinitePoints()
    {
        List<GeoFace> faces = [Polygon(0), Polygon(2), Polygon(4)];
        faces[1].GeometryNode = 2;
        var facts = ElementBuilder.WholePlacementFacts(faces, Identity, null);
        Assert.True(facts!.AnyTakenNode);
        Assert.False(facts.OnlyUnfilled);
        Assert.False(facts.ShellMeasured);
        var shifted = (double[])Identity.Clone();
        shifted[9] = 18014398509481984d;
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, shifted, null));
        faces[2] = Polygon(0);
        faces[2].OuterVertices!.Reverse();
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, null));
        faces[2] = Polygon(double.NaN);
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, null));
        faces[2] = Polygon(4);
        faces[2].OuterVertices!.Add([4, -0.0, 0]);
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, null));
    }

    [Fact]
    public void WholePlacementCountsTheCornersKeptByClipping()
    {
        double[] box = [0, 0, 0, 5, 1, 1];
        List<GeoFace> faces = [Polygon(0), Polygon(2), Polygon(4)];
        var transform = (double[])Identity.Clone();
        transform[9] = -0.0;
        faces[0].OuterVertices = [[0, 0, 0], [-0.0, -0.0, -0.0], [0, 0, 0], [1, 0, 0], [0, 1, 0], [-0.0, -0.0, -0.0]];
        var facts = ElementBuilder.WholePlacementFacts(faces, transform, box);
        Assert.Equal(3, facts!.Count);
        var placed = ElementBuilder.TransformGeometry(new GeometryData { Faces = faces }, transform);
        var ring = placed!.Faces[0].OuterVertices!;
        Assert.False(double.IsNegative(ring[0][0]));
        Assert.True(double.IsNegative(ring[^1][0]));
        var kept = ElementBuilder.ClipGeometryToBounds(placed!, box, out bool clipped, ownsSource: true);
        Assert.False(clipped);
        Assert.Equal(3, kept!.Faces[0].OuterVertices!.Count);
        Assert.Equal(6, faces[0].OuterVertices!.Count);

        // A later hole can prevent even an earlier ring from being cleaned.
        faces[2].InnerVertices = [[[4, 0, 0], [4, 1, 0], [6, 0, 0]]];
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, box));
        faces[2] = Polygon(0);
        faces[2].OuterVertices!.Reverse();
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, transform, box));
        faces[2] = Polygon(4);
        faces[0].OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 0, 0], [0, 0, 0]];
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, box));
    }

    [Fact]
    public void WholePlacementChecksCyclicDuplicatesAndTheClosingEdge()
    {
        List<GeoFace> faces = [Polygon(0), Polygon(2), Polygon(4)];
        faces[2].OuterVertices = [[1, 0, 0], [0, 1, 0], [0, 0, 0]];
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, null));
        faces[2].OuterVertices = [[1, 0, 0], [0, 1, 0], [0, 0, 0], [1, 0, 0]];
        Assert.Null(ElementBuilder.WholePlacementFacts(faces, Identity, null));
        faces[2].OuterVertices = [[1, 1, 0], [-1, 0, 0], [1, 0, 0]];
        Assert.Equal(3, ElementBuilder.WholePlacementFacts(faces, Identity, null)!.Count);
    }

    [Fact]
    public void WholePlacementReusesCornersButTestsEveryIncidentFaceAgainstTheBox()
    {
        double[] a = [0, 0, 0], b = [1, 0, 0], c = [0, 1, 0], d = [0, 0, 1];
        var symbol = new GeometryData
        {
            Faces =
            [
                new() { OuterVertices = [a, b, c], GeometryNode = -1 },
                new() { OuterVertices = [a, b, d], GeometryNode = 2 },
                new() { OuterVertices = [a, c, d], InnerVertices = [[[0, 0.2, 0.2], [0, 0.3, 0.2], [0, 0.2, 0.3]]] },
                new() { OuterVertices = [b, c, d] },
            ],
        };
        var cache = new ElementBuilder.PlacementCornerCache();
        Assert.Null(cache.Get(symbol));
        var index = Assert.IsType<ElementBuilder.PlacementCornerCache.Index>(cache.Get(symbol));
        double[] box = [0, 0, 0, 1, 1, 1];
        var facts = cache.Check(symbol.Faces, Identity, box, index, out bool untaken, out bool bypass);
        Assert.Equal(ElementBuilder.WholePlacementFacts(symbol.Faces, Identity, box), facts);
        Assert.True(facts!.AnyTakenNode);
        Assert.True(untaken);
        Assert.False(bypass);

        // Only c is outside. Its second use is on the face with a hole, whose own points are inside.
        box[4] = 0.5;
        Assert.Equal(facts, cache.Check(symbol.Faces, Identity, box, index, out _, out bypass));
        Assert.True(bypass);
        box[4] = 1;
        box[3] = 0.5;
        Assert.Null(cache.Check(symbol.Faces, Identity, box, index, out _, out bypass));
        Assert.False(bypass);

        var shifted = (double[])Identity.Clone();
        shifted[9] = 18014398509481984d;
        Assert.Null(cache.Check(symbol.Faces, shifted, null, index, out _, out _));
        Assert.Equal(facts, cache.Check(symbol.Faces, Identity, null, index, out _, out _));
    }

    [Fact]
    public void WholePlacementPreservesSignedZeroAndReleasesScratchAfterDuplicateRings()
    {
        double[] a = [0, 0, 0], b = [1, 0, 0], c = [0, 1, 0], d = [0, 0, 1], zero = [-0.0, -0.0, -0.0];
        var symbol = new GeometryData
        {
            Faces =
            [
                new() { OuterVertices = [a, zero, b, c, zero] },
                new() { OuterVertices = [c, a, d] },
                new() { OuterVertices = [b, a, d] },
                new() { OuterVertices = [c, b, a] },
            ],
        };
        var transform = (double[])Identity.Clone();
        transform[9] = -0.0;
        double[] box = [0, 0, 0, 1, 1, 1];
        var cache = new ElementBuilder.PlacementCornerCache();
        Assert.Null(cache.Get(symbol));
        var slots = Assert.IsType<ElementBuilder.PlacementCornerCache.Index>(cache.Get(symbol));
        Assert.Null(cache.Check(symbol.Faces, transform, box, slots, out _, out _));

        var distinct = new GeometryData { Faces = [.. symbol.Faces.Take(3), new() { OuterVertices = [c, b, d] }] };
        Assert.Null(cache.Get(distinct));
        var index = Assert.IsType<ElementBuilder.PlacementCornerCache.Index>(cache.Get(distinct));
        var expected = ElementBuilder.WholePlacementFacts(distinct.Faces, transform, box);
        Assert.Equal(4, expected!.Count);
        Parallel.For(0, 64, i =>
        {
            Assert.Equal(expected, cache.Check(distinct.Faces, transform, box, index, out _, out _));
            Assert.Null(cache.Check(symbol.Faces, transform, box, slots, out _, out _));
        });
    }

    private static GeoFace Polygon(double x) => new()
    {
        OuterVertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]],
    };

    [Theory]
    [InlineData(false, -2000170, true)]
    [InlineData(false, -2000171, true)]
    [InlineData(false, -2000080, false)]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    public void PlacedShellCanBeMeasuredAfterTheSceneRead(bool provenance, int? category, bool measured)
    {
        static GRepFace Face(double[] a, double[] b, double[] c) => new()
        {
            Vertices = [a, b, c], Origin = a, XVector = [0, 0, 1], GeometryNode = 1,
        };
        double[] o = [0, 0, 0], x = [1, 0, 0], y = [0, 1, 0], z = [0, 0, 1];
        var symbol = new GRepData
        {
            Faces = [Face(o, y, x), Face(o, x, z), Face(o, z, y), Face(x, y, z)],
            Solids = [new GRepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3] }],
        };
        Element element;
        var placements = new ParsingState.PlacedFaceSource();
        using (var scratch = new MemoryStream())
        {
            var state = new ParsingState
            {
                KeepExportProvenance = provenance, PlacedFaces = placements,
                GrepBlocks = new(new GeometryReplayArchive(new PartitionChunks.Backing(scratch))),
            };
            var stored = new PartitionChunks.Block([], 0, 0, null);
            state.GrepBlocks.Set(SymbolId, symbol, stored);
            state.GrepBlocks.Set(InstanceId, new GRepData
            {
                Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }],
            }, stored);
            state.Records[InstanceId] = new ElementRecord { ElemId = InstanceId, CategoryId = category };
            element = ElementBuilder.CreateElemTableElement(InstanceId, 0, state, []);
            state.PlacedFaces.Detach(state);
            state.ReleaseDecodedGeometry();
        }

        var geometry = element.Geometry!;
        Assert.Equal(measured, geometry.FacesOnDemand!.ShellMeasured);
        if (category == null)
        {
            // The final category can come from the type after the placement was built.
            var type = new Element { Id = SymbolId, CategoryId = -2000170 };
            element.TypeId = SymbolId;
            ElementBuilder.PostProcess(new RevitFileInfo { Elements = [type, element] });
            Assert.Equal(type.CategoryId, element.CategoryId);
            double Value(int id) => Assert.IsType<double>(Assert.Single(element.Parameters, p => p.Id == id).Value);
            Assert.Equal(Math.Sqrt(3) / 2, Value(-1012805), 12);
            Assert.Equal(1.0 / 6, Value(-1012806), 12);
        }
        var shell = SolidQuantities.OfSingleClosedShell(geometry);
        Assert.NotNull(shell);
        Assert.Equal(1.0 / 6, shell.Value.Volume, 12);
        Assert.Equal((3 + Math.Sqrt(3)) / 2, shell.Value.SurfaceArea, 12);
        Assert.Equal(Math.Sqrt(3) / 2, shell.Value.LargestFaceArea, 12);
        Assert.Equal(measured, geometry.FacesOnDemand != null);
        Assert.Equal(shell, SolidQuantities.OfSingleClosedShell(geometry));
        Assert.Equal(measured ? 0 : 1, placements.Rebuilt.Value);
    }

    /// <summary>Until the reader detaches the source of the faces from the read, the faces left to demand are built from the
    /// state of the read itself: a reader of the faces between the two gets the same faces.</summary>
    [Fact]
    public void FacesLeftToDemand_AreBuiltFromTheStateOfTheRead_UntilTheSourceIsDetached()
    {
        var kept = BuiltInstance(onDemand: false).Instance;
        var (left, state) = BuiltInstance(onDemand: true, detach: false);

        Assert.Same(state, state.PlacedFaces!.State);
        Assert.NotNull(left.Geometry!.FacesOnDemand);
        Assert.Equal(Digest(kept.Geometry!.Faces), Digest(left.Geometry.Faces));
    }

    /// <summary>The faces left to demand hold the blocks they are built from and not the state of the read: it can be collected
    /// while the element lives, and the faces are built after that.</summary>
    [Fact]
    public void FacesLeftToDemand_DoNotHoldTheStateOfTheRead()
    {
        var (instance, state) = Read();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(state.IsAlive, "the state of the read is still held");
        Assert.Equal(4, instance.Geometry!.Faces.Count);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (Element Instance, WeakReference State) Read()
        {
            var (instance, state) = BuiltInstance(onDemand: true);
            Assert.NotNull(instance.Geometry!.FacesOnDemand);
            return (instance, new WeakReference(state));
        }
    }

    /// <summary>A read whose blocks are in its scratch, as a browser reads: the blocks kept for the faces left to demand are not
    /// held decoded, neither while the elements are built nor after, and the faces are built, the same faces, once the scratch
    /// is gone.</summary>
    [Fact]
    public void BlocksInTheScratchOfTheRead_AreNotHeldDecoded_AndGiveTheFacesOnceTheScratchIsGone()
    {
        var kept = BuiltInstance(onDemand: false).Instance;
        var scratch = new MemoryStream();
        var (instance, decoded) = Read(scratch);
        Assert.True(scratch.Length > 0, "the blocks are not in the scratch");
        scratch.Dispose();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.All(decoded, block => Assert.False(block.IsAlive, "a decoded block is still held"));
        Assert.NotNull(instance.Geometry!.FacesOnDemand);
        Assert.Equal(Digest(kept.Geometry!.Faces), Digest(instance.Geometry.Faces));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (Element Instance, WeakReference[] Decoded) Read(Stream scratch)
        {
            var (instance, state) = BuiltInstance(onDemand: true, detach: false, scratch: scratch);
            // the blocks the read decoded to build the elements, while anything holds them
            var decoded = new uint[] { NestedId, SymbolId, InstanceId }.Select(id => new WeakReference(state.GrepBlocks[id])).ToArray();
            state.PlacedFaces!.Detach(state);
            state.ReleaseDecodedGeometry();
            return (instance, decoded);
        }
    }

    /// <summary>A real file read as a browser reads it, with its blocks in the scratch of the read, which is gone when the read is
    /// done: the faces built on demand after that are the faces of a read without the option.</summary>
    [SkippableFact]
    public void Test2022_WithItsBlocksInScratch_TheFacesBuiltOnDemandAreTheFacesOfAReadWithoutTheOption()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var kept = Read(onDemand: false);
        var onDemand = Read(onDemand: true);

        int left = onDemand.Elements.Count(element => element.Geometry?.FacesOnDemand != null);
        Assert.True(left > 100, $"{left} elements left their faces to demand");
        Assert.Equal(kept.Elements.Select(element => Digest(element, withFaces: false)), onDemand.Elements.Select(element => Digest(element, withFaces: false)));
        Assert.Equal(kept.Elements.Select(element => Digest(element.Geometry?.Faces)), onDemand.Elements.Select(element => Digest(element.Geometry?.Faces)));
        Assert.DoesNotContain(onDemand.Elements, element => element.Geometry?.FacesOnDemand != null);

        RevitFileInfo Read(bool onDemand) => new RvtFileReader(new RvtReaderOptions
        {
            ReleasePartitions = true, DetailLevelQuantities = false, PlacedFacesOnDemand = onDemand,
            ReadSourceSceneGeometry = true, CreatePartitionScratch = () => new MemoryStream(),
        }).Read(path);
    }

    /// <summary>A real file with instances of families. With the option their faces are left to demand; nothing else of any
    /// element differs, the parameters measured from the faces included; the questions answered from the facts have the
    /// answers the faces give; and the faces built on demand are the faces of a read without the option, field by field.</summary>
    [SkippableFact]
    public void Test2022_ElementsAreTheSame_AndTheFacesBuiltOnDemandAreTheFacesOfAReadWithoutTheOption()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var kept = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true, DetailLevelQuantities = false }).Read(path);
        var onDemand = new RvtFileReader(new RvtReaderOptions
        {
            ReleasePartitions = true, DetailLevelQuantities = false, PlacedFacesOnDemand = true,
        }).Read(path);

        int left = onDemand.Elements.Count(element => element.Geometry?.FacesOnDemand != null);
        Assert.True(left > 100, $"{left} elements left their faces to demand");
        Assert.DoesNotContain(kept.Elements, element => element.Geometry?.FacesOnDemand != null);
        Assert.Equal(kept.Elements.Select(element => Digest(element, withFaces: false)), onDemand.Elements.Select(element => Digest(element, withFaces: false)));
        foreach (var (with, without) in onDemand.Elements.Zip(kept.Elements).Where(pair => pair.First.Geometry?.FacesOnDemand != null))
        {
            var facts = with.Geometry!.FacesOnDemand!;
            Assert.Equal(without.Geometry!.Faces.Count, facts.Count);
            Assert.Equal(without.Geometry.Faces.Any(face => face.GeometryNode > 0), facts.AnyTakenNode);
            Assert.Equal(ProductRules.HasOnlyUnfilledFaces(without), ProductRules.HasOnlyUnfilledFaces(with));
            Assert.Equal(SolidQuantities.OfSingleClosedShell(without.Geometry), SolidQuantities.OfSingleClosedShell(with.Geometry));
        }
        // nothing above read a face
        Assert.Equal(left, onDemand.Elements.Count(element => element.Geometry?.FacesOnDemand != null));

        Assert.Equal(kept.Elements.Select(element => Digest(element.Geometry?.Faces)), onDemand.Elements.Select(element => Digest(element.Geometry?.Faces)));
        Assert.DoesNotContain(onDemand.Elements, element => element.Geometry?.FacesOnDemand != null);
    }

    /// <summary>The scene of a document read with the option equals the scene of a document read without it, and making it
    /// reads the placed faces of next to none of the instances.</summary>
    [SkippableFact]
    public void Test2022_SceneIsTheSame_AndIsMadeWithoutThePlacedFaces()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var options = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
        var onDemand = RvtDocument.Open(path, options);
        options = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
        options.PlacedFacesOnDemand = false;
        var kept = RvtDocument.Open(path, options);
        int left = onDemand.RawData.Elements.Count(element => element.Geometry?.FacesOnDemand != null);

        var scene = RvtSceneReader.Read(onDemand, new RvtSceneOptions { ModelKey = "model" });
        var expected = RvtSceneReader.Read(kept, new RvtSceneOptions { ModelKey = "model" });

        Assert.NotEmpty(scene.Document.Elements);
        Assert.Equal(SceneJson.Write(expected.Document), SceneJson.Write(scene.Document));
        int still = onDemand.RawData.Elements.Count(element => element.Geometry?.FacesOnDemand != null);
        Assert.True(left > 100 && still >= left * 9 / 10, $"{still} of {left} instances kept their faces on demand through the scene");
    }

    /// <summary>A symbol of one triangle that places a nested symbol, and an instance that places the symbol twice: built by
    /// the element builder of the reader, which then drops the blocks it decoded, as a scene read does. Without
    /// <paramref name="detach"/> the state is left as the reader has it between building the elements and that. With
    /// <paramref name="scratch"/> the blocks are in the scratch of the read, as in a browser.</summary>
    private static (Element Instance, ParsingState State) BuiltInstance(bool onDemand, bool detach = true, Stream? scratch = null)
    {
        var state = new ParsingState
        {
            PlacedFaces = onDemand ? new() : null,
            GrepBlocks = scratch == null ? new() : new(new GeometryReplayArchive(new PartitionChunks.Backing(scratch))),
        };
        // where a block lies in the partitions, which a block in the scratch is not read from again
        PartitionChunks.Block? stored = scratch == null ? null : new PartitionChunks.Block([], 0, 0, null);
        state.GrepBlocks.Set(NestedId, Triangle(5), stored);
        state.GrepBlocks.Set(SymbolId, Triangle(0, NestedId), stored);
        state.GrepBlocks.Set(InstanceId, new GRepData
        {
            Instances =
            [
                new GRepInstance { SymbolElemId = SymbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 20, 30] },
                new GRepInstance { SymbolElemId = SymbolId, Transform = [0, 1, 0, -1, 0, 0, 0, 0, 1, -4, 0, 2] },
            ],
        }, stored);
        var info = new RevitFileInfo();
        foreach (int id in new[] { NestedId, SymbolId, InstanceId }) ElementBuilder.BuildBlockOnlyElement((uint)id, state, info);
        if (detach)
        {
            state.PlacedFaces?.Detach(state);
            state.ReleaseDecodedGeometry();
        }
        return (info.Elements.Single(element => element.Id == InstanceId), state);
    }

    private static GRepData Triangle(double x, params int[] nested) => new()
    {
        Faces = [new GRepFace { Vertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]], Origin = [x, 0, 0], XVector = [0, 0, 1], GeometryNode = 1 }],
        Instances = nested.Select(id => new GRepInstance { SymbolElemId = id, Transform = Identity }).ToList(),
    };

    /// <summary>A digest of everything an object holds, field by field through all it refers to; with
    /// <paramref name="withFaces"/> off, of everything but the faces of a geometry, which are then not read either.</summary>
    private static string Digest(object? value, bool withFaces = true)
    {
        var text = new StringBuilder();
        Write(value, text, new HashSet<object>(ReferenceEqualityComparer.Instance), withFaces, root: true);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void Write(object? value, StringBuilder text, HashSet<object> seen, bool withFaces, bool root = false)
    {
        switch (value)
        {
            case null: text.Append('-'); return;
            case double number: text.Append(number.ToString("R", CultureInfo.InvariantCulture)); return;
            case string or bool or Enum or IFormattable: text.Append(Convert.ToString(value, CultureInfo.InvariantCulture)); return;
            case Delegate or Type: return;
            // another element is named, not walked into
            case Element other when !root: text.Append('E').Append(other.Id); return;
        }
        if (!value.GetType().IsValueType && !seen.Add(value)) { text.Append('#'); return; }
        if (value is IEnumerable items)
        {
            text.Append('[');
            foreach (object? item in items) { Write(item, text, seen, withFaces); text.Append(','); }
            text.Append(']');
            return;
        }
        text.Append('{');
        for (var type = value.GetType(); type != null && type != typeof(object); type = type.BaseType)
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .OrderBy(field => field.Name, StringComparer.Ordinal))
            {
                // the three fields of the faces of a geometry: the list, and what stands for it while it is left to demand
                if (!withFaces && type == typeof(GeometryData) && field.Name is "_faces" or "_facesOnDemand" or "_factsOnDemand") continue;
                if (withFaces && type == typeof(GeometryData) && field.Name is "_facesOnDemand" or "_factsOnDemand") continue;
                text.Append(field.Name).Append('=');
                Write(field.GetValue(value), text, seen, withFaces);
                text.Append(';');
            }
        text.Append('}');
    }
}
