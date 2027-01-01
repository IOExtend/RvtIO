using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class SolidQuantitiesTests
{
    private static List<double[]> Quad(double[] a, double[] b, double[] c, double[] d) => [a, b, c, d];

    /// <summary>Axis-aligned box with the six faces wound without regard to a common orientation (as decoded shells are).</summary>
    internal static GeometryData Box(double x0, double y0, double z0, double x1, double y1, double z1, params int[] reversedFaces)
    {
        double[] p000 = [x0, y0, z0], p100 = [x1, y0, z0], p110 = [x1, y1, z0], p010 = [x0, y1, z0];
        double[] p001 = [x0, y0, z1], p101 = [x1, y0, z1], p111 = [x1, y1, z1], p011 = [x0, y1, z1];
        var loops = new List<List<double[]>>
        {
            Quad(p000, p100, p110, p010), Quad(p001, p101, p111, p011), Quad(p000, p100, p101, p001),
            Quad(p010, p110, p111, p011), Quad(p000, p010, p011, p001), Quad(p100, p110, p111, p101),
        };
        foreach (int face in reversedFaces) loops[face].Reverse();
        return Geometry(loops.Select(loop => new GeoFace { OuterVertices = loop }).ToArray());
    }

    private static GeometryData Geometry(params GeoFace[] faces) => new()
    {
        Faces = faces.ToList(),
        BrepSolids = [new GeoBrepSolid { FaceIndices = Enumerable.Range(0, faces.Length).ToList(), IsClosed = true }],
    };

    [Theory]
    [InlineData()]
    [InlineData(0)]
    [InlineData(1, 4)]
    [InlineData(0, 1, 2, 3, 4, 5)]
    public void BoxGivesItsExactQuantitiesWhateverTheWindingOfItsFaces(params int[] reversed)
    {
        var shell = SolidQuantities.OfSingleClosedShell(Box(40, -41, -3.5, 42, -39, -2.5, reversed));
        Assert.NotNull(shell);
        Assert.Equal(4.0, shell.Value.Volume, 9);
        Assert.Equal(2 * (4 + 2 + 2), shell.Value.SurfaceArea, 9);
        Assert.Equal(4.0, shell.Value.LargestFaceArea, 9);
    }

    [Fact]
    public void QuantityCalculationsLeaveArchivedFacesInScratch()
    {
        var box = Box(0, 0, 0, 2, 3, 4, 1, 4);
        foreach (var face in box.Faces) face.PlaneSurface = true;
        var expected = SolidQuantities.OfSingleClosedShell(box);
        Assert.NotNull(expected);
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(new Element { Geometry = box });
        var archived = box.ReadFaces;
        Assert.True(scratch.Length > 0);

        Assert.Equal(expected, SolidQuantities.OfSingleClosedShell(box));
        Assert.Equal(expected, SolidQuantities.OfAllSolids(box));
        Assert.Equal(6, SolidQuantities.RoomPlanArea(box)!.Value, 9);
        Assert.Same(archived, box.ReadFaces);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScratchFacePageKeepsDeferredAxesAndPointLengths(bool compact)
    {
        var deferred = new GeoFace([0, 0, 0], [0, 0, 1])
        {
            OuterVertices = [[-0.0, 1, 2], [3, 4, 5], [6, 7, 8]],
            InnerVertices = [[[], [1, 2], [3, 4, 5, 6]], []],
        };
        var explicitAxes = new GeoFace([0, 0, 0], [0, 0, 1], includePlaneAxes: false)
        {
            XVector = [1, 2, 3],
            OuterVertices = [],
        };
        var geometry = Geometry(deferred, explicitAxes);
        using var scratch = new MemoryStream();

        new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact).Archive(new Element { Geometry = geometry });

        Assert.Same(GeoFace.DeferredAxis, deferred.StoredXVector);
        var restored = geometry.ReadFaces[0];
        Assert.Same(GeoFace.DeferredAxis, restored.StoredXVector);
        Assert.Same(GeoFace.DeferredAxis, restored.StoredYVector);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0),
            BitConverter.DoubleToInt64Bits(restored.OuterVertices![0][0]));
        for (int i = 0; i < deferred.OuterVertices!.Count; i++)
            Assert.Equal(deferred.OuterVertices[i], restored.OuterVertices[i]);
        Assert.Empty(restored.InnerVertices![0][0]);
        Assert.Equal(new double[] { 1, 2 }, restored.InnerVertices[0][1]);
        Assert.Equal(new double[] { 3, 4, 5, 6 }, restored.InnerVertices[0][2]);
        Assert.Empty(restored.InnerVertices[1]);

        var second = geometry.ReadFaces[1];
        Assert.Equal(new double[] { 1, 2, 3 }, second.XVector);
        Assert.Empty(second.YVector);
        Assert.Empty(second.OuterVertices!);
        Assert.NotSame(restored.XVector, restored.YVector);
        restored.XVector[0] = 10;
        Assert.Equal(0, restored.YVector[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScratchFaceOriginUsesOnlyBitIdenticalTriplesAndRemainsIndependent(bool compact)
    {
        double nan = BitConverter.Int64BitsToDouble(0x7FF8000000000001);
        double other = BitConverter.Int64BitsToDouble(0x7FF8000000000002);
        double[] point = [-0.0, nan, 2];

        (GeoFace Face, long Bytes) RoundTrip(double[] origin, double[] first)
        {
            var geometry = Geometry(new GeoFace(origin, [0, 0, 1]) { OuterVertices = [first, [3, 4, 5], [6, 7, 8]] });
            using var scratch = new MemoryStream();
            new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact).Archive(new Element { Geometry = geometry });
            var result = geometry.ReadFaces[0];
            Assert.Equal(origin.Select(BitConverter.DoubleToInt64Bits), result.Origin.Select(BitConverter.DoubleToInt64Bits));
            Assert.Equal(first.Select(BitConverter.DoubleToInt64Bits), result.OuterVertices![0].Select(BitConverter.DoubleToInt64Bits));
            Assert.NotSame(result.Origin, result.OuterVertices[0]);
            return (result, scratch.Length);
        }

        var shared = RoundTrip(point, point);
        var equal = RoundTrip([.. point], point);
        Assert.Equal(shared.Bytes, equal.Bytes);
        long full = shared.Bytes + (compact ? 3 * sizeof(double) : 0);
        Assert.Equal(full, RoundTrip([+0.0, nan, 2], point).Bytes);
        Assert.Equal(full, RoundTrip([-0.0, other, 2], point).Bytes);
        RoundTrip([1, 2], [1, 2]);
        RoundTrip([1, 2, 3], [1, 2]);
        shared.Face.Origin[2] = 5;
        Assert.Equal(2, shared.Face.OuterVertices![0][2]);
        equal.Face.OuterVertices![0][2] = 6;
        Assert.Equal(2, equal.Face.Origin[2]);
    }

    [Fact]
    public void CompactPlacementUsesTheRestoredPageSizeForLargeFaces()
    {
        (bool CanPlace, int Bytes) Measure(bool sameOrigin, int padding)
        {
            using var scratch = new MemoryStream();
            var geometry = Geometry(new GeoFace
            {
                Origin = [sameOrigin ? 0 : 1, 0, 0],
                OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]],
                Envelope = new double[padding],
            });
            new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact: true).Archive(new Element { Geometry = geometry });
            var placed = GeometryFaceStore.PlacedFaces(geometry.ReadFaces, 1, new RvtIO.Internal.GRepInstance(), null);
            return (placed != null, checked((int)scratch.Length));
        }

        const int limit = 2 * 64 * 1024;
        int last = (limit - Measure(false, 0).Bytes) / sizeof(double);
        Assert.True(Measure(true, last).CanPlace);
        Assert.False(Measure(false, last + 1).CanPlace);
        var packed = Measure(true, last + 1);
        Assert.True(packed.Bytes < limit);
        Assert.False(packed.CanPlace);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScratchFacePagePreservesUnsignedFieldsAcrossAnOversizedRing(bool compact)
    {
        var arc = new RvtIO.Internal.Arc([1, 2, 3], [1, 0, 0], [0, 1, 0], 5, -1, 2, uint.MaxValue);
        var face = new GeoFace
        {
            OuterVertices = Enumerable.Range(0, 6_000).Select(i => new double[] { i, -i, i + 1 }).ToList(),
            MeshArcs = [arc], SourceFace = uint.MaxValue, MeshMarker = 0x80000001, GInfoFlags = 0x80000000,
            NodeOrder = long.MaxValue, RenderStyleId = -1, NestedRenderStyleId = int.MinValue,
            Area = 1.5, QuadratureArea = -0.0, EdgeIndices = [1, -2],
        };
        var geometry = Geometry(face, new GeoFace { SourceFace = 17 });
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact).Archive(new Element { Geometry = geometry });

        Assert.Equal(17u, geometry.ReadFaces[1].SourceFace);
        var restored = geometry.ReadFaces[0];
        Assert.Equal(face.SourceFace, restored.SourceFace);
        Assert.Equal(face.MeshMarker, restored.MeshMarker);
        Assert.Equal(face.GInfoFlags, restored.GInfoFlags);
        Assert.Equal(face.NodeOrder, restored.NodeOrder);
        Assert.Equal(face.RenderStyleId, restored.RenderStyleId);
        Assert.Equal(face.NestedRenderStyleId, restored.NestedRenderStyleId);
        Assert.Equal(face.Area, restored.Area);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(restored.QuadratureArea!.Value));
        Assert.Equal(face.EdgeIndices, restored.EdgeIndices);
        Assert.Equal(arc.Edge, Assert.Single(restored.MeshArcs!).Edge);
        Assert.Equal<double[]>(face.OuterVertices!, restored.OuterVertices!);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(0)]
    [InlineData(int.MaxValue)]
    public void ScratchFacePageRejectsInvalidCountsAndTrailingBytes(int count)
    {
        // The edge index reads, when it is left unread, as a byte of the rare members that names a member there is none of.
        var geometry = Geometry(new GeoFace { EdgeIndices = [0x80] });
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact: true).Archive(new Element { Geometry = geometry });
        // The last array contains one edge index and the byte of the rare members follows it. A count of zero leaves its bytes unread.
        scratch.Position = scratch.Length - 2 * sizeof(int) - sizeof(byte);
        using var writer = new BinaryWriter(scratch, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(count);
        Assert.Throws<InvalidDataException>(() => geometry.ReadFaces[0]);
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void ScratchFacePageRejectsOversizedRingCounts(int count)
    {
        var geometry = Geometry(new GeoFace([], [], includePlaneAxes: false) { OuterVertices = [] });
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact: true).Archive(new Element { Geometry = geometry });
        // Field mask, absent style, four empty vectors and absent area precede the outer ring.
        scratch.Position = sizeof(ushort) + sizeof(byte) + 4 * sizeof(int) + sizeof(byte);
        using var writer = new BinaryWriter(scratch, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(count);
        Assert.Throws<InvalidDataException>(() => geometry.ReadFaces[0]);
    }

    [Fact]
    public void CompactOriginRequiresAnArchivedFirstCorner()
    {
        using var scratch = new MemoryStream();
        var geometry = Geometry(new GeoFace { Origin = [] });
        new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact: true).Archive(new Element { Geometry = geometry });
        // No style is present. The origin length follows the field mask and the style flag.
        scratch.Position = sizeof(ushort) + sizeof(byte);
        using var writer = new BinaryWriter(scratch, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(-2);
        Assert.Throws<InvalidDataException>(() => geometry.ReadFaces[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompactScratchFacePagesKeepAbsentFieldsAndSourceLoops(bool export)
    {
        List<double[]> firstLoop = [[0, 0, 0], [1, 0, 0], [0, 1, 0]];
        List<List<double[]>> sourceLoops = [firstLoop];
        var faces = new List<GeoFace>();
        for (int index = 0; index < 1_000; index++)
        {
            faces.Add(new GeoFace
            {
                GeometryNode = index,
                OuterVertices = firstLoop,
                Envelope = [],
                EdgeIndices = [],
                FirstSourceLoop = firstLoop,
                SourceLoops = sourceLoops,
            });
        }

        using var legacyStream = new MemoryStream();
        using var compactStream = new MemoryStream();
        Archive(legacyStream, compact: false);
        var compact = Archive(compactStream, compact: true);

        Assert.True(compactStream.Length < legacyStream.Length);
        Assert.Equal(faces.Count, compact.ReadFaces.Count);
        foreach (int index in new[] { faces.Count - 1, 0, faces.Count / 2 })
        {
            var face = compact.ReadFaces[index];
            Assert.Equal(index, face.GeometryNode);
            Assert.Empty(face.Envelope!);
            Assert.Empty(face.EdgeIndices!);
            Assert.Null(face.InnerLoops);
            Assert.Null(face.InnerVertices);
            Assert.Null(face.MeshArcs);
            Assert.Equal<double[]>(firstLoop, face.OuterVertices!);
            Assert.Equal<double[]>(firstLoop, face.FirstSourceLoop!);
            Assert.Single(face.SourceLoops!);
            if (export)
            {
                Assert.Same(firstLoop, face.FirstSourceLoop);
                Assert.Same(sourceLoops, face.SourceLoops);
            }
        }

        GeometryData Archive(Stream stream, bool compact)
        {
            var geometry = new GeometryData { Faces = new(faces) };
            var store = new GeometryFaceStore(new PartitionChunks.Backing(stream), compact);
            var element = new Element { Geometry = geometry };
            if (export) store.ArchiveForExport(element);
            else store.Archive(element);
            return geometry;
        }
    }

    [Fact]
    public void ScratchFacePagesStoreNothingForAnAbsentListAndKeepAnEmptyOne()
    {
        var empty = new GeoFace
        {
            Envelope = [], InnerLoops = [], OuterVertices = [], InnerVertices = [], AlternativeOuterVertices = [],
            AnalyticCylinderOrigin = [], AnalyticCylinderAxis = [], AnalyticCylinderReferenceDirection = [],
            MeshEdgeBounds = [], MeshPlaneEnvelopeCorners = [], MeshArcs = [], PlaneXAxis = [], PlaneYAxis = [],
            FirstSourceLoop = [], SourceLoops = [], EdgeIndices = [],
        };

        var bare = Restore(new GeoFace(), out long absentBytes);
        var hollow = Restore(empty, out long emptyBytes);

        Assert.All(Optional(bare), Assert.Null);
        Assert.All(Optional(hollow), value => Assert.Empty((System.Collections.IEnumerable)value!));
        // An absent field is a clear bit of the face's mask; an empty one still stores its count.
        Assert.Equal(Optional(bare).Length * sizeof(int), emptyBytes - absentBytes);

        static GeoFace Restore(GeoFace face, out long stored)
        {
            var geometry = Geometry(face);
            var scratch = new MemoryStream();
            new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact: true).Archive(new Element { Geometry = geometry });
            stored = scratch.Length;
            return geometry.ReadFaces[0];
        }

        static object?[] Optional(GeoFace face) =>
        [
            face.Envelope, face.InnerLoops, face.OuterVertices, face.InnerVertices, face.AlternativeOuterVertices,
            face.AnalyticCylinderOrigin, face.AnalyticCylinderAxis, face.AnalyticCylinderReferenceDirection,
            face.MeshEdgeBounds, face.MeshPlaneEnvelopeCorners, face.MeshArcs, face.PlaneXAxis, face.PlaneYAxis,
            face.FirstSourceLoop, face.SourceLoops, face.EdgeIndices,
        ];
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ScratchFacePagesRestoreEveryMemberOfAFace(bool forExport, bool compact)
    {
        var full = new GeoFace([1, 2, 3], [4, 5, 6], [7, 8, 9], [10, 11, 12])
        {
            Surface = RvtIO.Internal.ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2),
            ExcludedFromTopPlan = true,
            RenderStyleId = 21,
            ModelPattern = new RvtIO.Internal.ModelFacePattern(22, [1, 0, 0], [0, 1, 0], [0, 0, 1], 23),
            SurfaceRegions = [new RvtIO.Internal.SurfaceMaterialRegion(24, [[1, 1, 1], [2, 2, 2]], [[[4, 4, 4]]])],
            Envelope = [1, 2, 3, 4],
            Area = 25,
            InnerLoops = [[2, 2, 2]],
            OuterVertices = [[3, 3, 3]],
            InnerVertices = [[[4, 4, 4]]],
            AlternativeOuterVertices = [[5, 5, 5]],
            AnalyticCylinderOrigin = [6],
            AnalyticCylinderAxis = [7],
            AnalyticCylinderReferenceDirection = [8],
            AnalyticCylinderRadius = 26,
            MeshEdgeBounds = [9],
            MeshPlaneEnvelopeCorners = [10],
            MeshArcs = [new RvtIO.Internal.Arc([11, 0, 0], [1, 0, 0], [0, 1, 0], 11, 0, 1, 7)],
            QuadratureArea = 27,
            CurvedSurface = true,
            PolygonMesh = true,
            PolyMeshStyle = 28,
            PlaneSurface = true,
            PlaneXAxis = [12],
            PlaneYAxis = [13],
            SourceFace = 29,
            MeshMarker = 30,
            FirstSourceLoop = [[14, 14, 14]],
            SourceLoops = [[[15, 15, 15]]],
            GeometryNode = 31,
            NodeOrder = 32,
            GeometryStyle = 33,
            GInfoFlags = 34,
            GInfoTag = 35,
            PlacedFromRetired = true,
            PlacedFromHidden = true,
            PlacedFromUnfilled = true,
            VoidForm = true,
            VoidFormForUntakenNode = true,
            NestedRenderStyleId = 36,
            EdgeIndices = [37],
            StoredPoints = [[38, 38, 38], [39, 39, 39]],
            DrawnDuplicate = new GeoFace
            {
                OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], GeometryNode = 40, RenderStyleId = 41,
                Surface = RvtIO.Internal.ExactSurface.Cylinder([3, 2, 1], [1, 0, 0], [0, 1, 0], [0, 0, 1], 3),
            },
        };
        // A member added to GeoFace fails here until the face above gives it a value.
        var untouched = Members(new GeoFace());
        Assert.Empty(Members(full).Where(member => untouched[member.Key] == member.Value).Select(member => member.Key));

        var restored = Restore(full);
        Assert.Equal(Members(full), Members(restored));
        Assert.Equal(Members(full.DrawnDuplicate!), Members(restored.DrawnDuplicate!));
        Assert.Same(full.DrawnDuplicate!.Surface, restored.DrawnDuplicate!.Surface);
        Assert.Equal(untouched, Members(Restore(new GeoFace())));

        GeoFace Restore(GeoFace face)
        {
            var geometry = Geometry(face);
            var store = new GeometryFaceStore(new PartitionChunks.Backing(new MemoryStream()), compact);
            var element = new Element { Geometry = geometry };
            if (forExport) store.ArchiveForExport(element);
            else store.Archive(element);
            return geometry.ReadFaces[0];
        }

        // Every field of the face and of the object that holds its rare ones, as text that tells null from empty.
        static SortedDictionary<string, string> Members(GeoFace face)
        {
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var members = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in typeof(GeoFace).GetFields(all))
                if (field.Name != "_rare") members[field.Name] = Text(field.GetValue(face));
                else
                    foreach (var rare in field.FieldType.GetFields(all))
                        members[rare.Name] = Text(field.GetValue(face) is { } held ? rare.GetValue(held) : null);
            return members;
        }

        static string Text(object? value) => System.Text.Json.JsonSerializer.Serialize(value,
            new System.Text.Json.JsonSerializerOptions { IncludeFields = true });
    }

    [Fact]
    public void BoundaryFaceCountLeavesArchivedFacesInScratch()
    {
        var box = Box(0, 0, 0, 2, 3, 4);
        box.Faces.Add(new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0]] });
        Assert.Equal(6, box.BoundaryFaceCount);

        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = box });
        var archived = box.ReadFaces;

        Assert.Equal(6, box.BoundaryFaceCount);
        Assert.Same(archived, box.ReadFaces);
        box.Faces[0].OuterVertices = null;
        Assert.Equal(5, box.BoundaryFaceCount);
    }

    [Fact]
    public void HoleThroughAFacePairIsSubtracted()
    {
        // 4 x 4 x 1 plate with a 2 x 2 hole: the top and bottom faces carry the hole, four more faces line it.
        var plate = Box(0, 0, 0, 4, 4, 1);
        double[] h00 = [1, 1, 0], h10 = [3, 1, 0], h11 = [3, 3, 0], h01 = [1, 3, 0];
        double[] t00 = [1, 1, 1], t10 = [3, 1, 1], t11 = [3, 3, 1], t01 = [1, 3, 1];
        plate.Faces[0].InnerVertices = [[h00, h10, h11, h01]];
        plate.Faces[1].InnerVertices = [[t00, t10, t11, t01]];
        plate.Faces.AddRange([
            new GeoFace { OuterVertices = Quad(h00, h10, t10, t00) }, new GeoFace { OuterVertices = Quad(h10, h11, t11, t10) },
            new GeoFace { OuterVertices = Quad(h11, h01, t01, t11) }, new GeoFace { OuterVertices = Quad(h01, h00, t00, t01) }]);
        plate.BrepSolids![0].FaceIndices = Enumerable.Range(0, plate.Faces.Count).ToList();
        var shell = SolidQuantities.OfSingleClosedShell(plate);
        Assert.NotNull(shell);
        Assert.Equal(16 - 4, shell.Value.Volume, 9);
        Assert.Equal(2 * (16 - 4) + 4 * 4 + 4 * 2 * 1, shell.Value.SurfaceArea, 9); // top and bottom, outer sides, hole walls
        Assert.Equal(12, shell.Value.LargestFaceArea, 9);
    }

    [Fact]
    public void OpenShellGivesNothing()
    {
        var box = Box(0, 0, 0, 1, 1, 1);
        box.Faces.RemoveAt(5);
        box.BrepSolids![0].FaceIndices = Enumerable.Range(0, 5).ToList();
        Assert.Null(SolidQuantities.OfSingleClosedShell(box));
    }

    [Fact]
    public void ShellNotMarkedClosedGivesNothing()
    {
        var box = Box(0, 0, 0, 1, 1, 1);
        box.BrepSolids![0].IsClosed = false;
        Assert.Null(SolidQuantities.OfSingleClosedShell(box));
    }

    [Fact]
    public void SeveralShellsGiveNothing()
    {
        var box = Box(0, 0, 0, 1, 1, 1);
        box.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = [0, 1, 2], IsClosed = true });
        Assert.Null(SolidQuantities.OfSingleClosedShell(box));
    }

    [Fact]
    public void NoGeometryGivesNothing() => Assert.Null(SolidQuantities.OfSingleClosedShell(null));

    [Fact]
    public void TwoFacesOnOneEdgeInTheSameDirectionAreFlippedNotRejected()
    {
        // A wound-inside-out shell is the same shell: the volume is positive.
        var shell = SolidQuantities.OfSingleClosedShell(Box(0, 0, 0, 2, 3, 4, 0, 1, 2, 3, 4, 5));
        Assert.Equal(24, shell!.Value.Volume, 9);
    }

    [Fact]
    public void RoomAreaIsHalfTheProjectedAreaOfTheShell()
    {
        GeoFace Horizontal(double z, double width, double depth, double normalZ, double hole = 0) => new()
        {
            Normal = [0, 0, normalZ],
            OuterVertices = Quad([0, 0, z], [width, 0, z], [width, depth, z], [0, depth, z]),
            InnerVertices = hole == 0 ? null : [Quad([1, 1, z], [1 + hole, 1, z], [1 + hole, 1 + hole, z], [1, 1 + hole, z])],
        };
        var wall = new GeoFace { Normal = [1, 0, 0], OuterVertices = Quad([0, 0, 0], [0, 5, 0], [0, 5, 3], [0, 0, 3]) };
        // a floor with a hole and the ceiling above it: the hole is not part of the room
        var holed = new GeometryData { Faces = [Horizontal(3, 5, 5, -1, hole: 2), wall, Horizontal(0, 5, 5, 1, hole: 2)] };
        Assert.Equal(25 - 4, SolidQuantities.RoomPlanArea(holed)!.Value, 9);
        // a stepped floor: two floor levels under one ceiling are one plan area
        var stepped = new GeometryData { Faces = [Horizontal(3, 5, 3, -1), Horizontal(0, 3, 3, 1), Horizontal(0.5, 2, 3, 1)] };
        Assert.Equal(15, SolidQuantities.RoomPlanArea(stepped)!.Value, 9);
        Assert.Null(SolidQuantities.RoomPlanArea(new GeometryData()));
        Assert.Null(SolidQuantities.RoomPlanArea(null));
    }
}
