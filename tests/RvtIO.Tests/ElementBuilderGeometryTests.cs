using RvtIO.Model;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementBuilderGeometryTests
{
    [Fact]
    public void PlacedFaceAxesRemainIndependentlyWritableAfterConcurrentAccess()
    {
        var face = new GeoFace([1, 2, 3], [0, 0, 1]);
        var other = new GeoFace([1, 2, 3], [0, 0, 1]);
        var axes = new double[32][];
        Parallel.For(0, axes.Length, i => axes[i] = face.XVector);

        Assert.All(axes, axis => Assert.Same(face.XVector, axis));
        face.XVector[0] = 4;
        Assert.Equal(new double[3], face.YVector);
        Assert.Equal(new double[3], other.XVector);
        double[] assigned = [0, -1, 0];
        face.YVector = assigned;
        Assert.Same(assigned, face.YVector);
        face.YVector = null!;
        Assert.Null(face.YVector);

        var areaOnly = new GeoFace([], [], includePlaneAxes: false);
        Assert.Empty(areaOnly.XVector);
        Assert.Empty(areaOnly.YVector);
    }

    [Fact]
    public void SelectWallLocationCurveCandidate_RejectsVerticalExtrusionGenerator()
    {
        var locationCurve = new CurveDriverData
        {
            OriginPoint = [22.837701828863633, 7.868786159508579, 0],
            DirectionVector = [-1.67e-15, -1, 0],
            EndParams = [18.37270341207317, 68.248031496063],
        };
        var extrusionGenerator = new CurveDriverData
        {
            OriginPoint = [22.837701828863633, -60.37924533655442, -3.937],
            DirectionVector = [0, 0, 1],
            EndParams = [0, 12.795275590551181],
        };

        CurveDriverData selected = ElementBuilder.SelectWallLocationCurveCandidate(
            [locationCurve, extrusionGenerator], [0, 0, 1]);

        Assert.Same(locationCurve, selected);
    }

    [Fact]
    public void DeduplicateExactFaces_RemovesReorderedBitIdenticalFace()
    {
        var a = new[] { 0.0, 0.0, 0.0 };
        var b = new[] { 1.0, 0.0, 0.0 };
        var c = new[] { 0.0, 1.0, 0.0 };
        var geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace { OuterVertices = [a, b, c] },
                new GeoFace { OuterVertices = [c, a, b] },
            ],
        };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Single(geometry.Faces);
    }

    [Fact]
    public void DeduplicateExactFaces_RenumbersTheFacesOfASolidOnceEachInAscendingOrder()
    {
        static GeoFace Face(double z) => new() { OuterVertices = [[0, 0, z], [1, 0, z], [0, 1, z]] };
        var geometry = new GeometryData
        {
            // the third face is the first once more
            Faces = [Face(0), Face(1), Face(0), Face(2), Face(3), Face(4)],
            BrepSolids =
            [
                // numbers outside the faces are left out; 2 and 0 are one face after the removal
                new GeoBrepSolid { IsClosed = true, FaceIndices = [5, 2, 0, 1, 3, 4, 99, -1, 0] },
                // three faces after the removal: no solid
                new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 2, 1, 3] },
                // the faces of the first in another order: the same solid
                new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 3, 4, 5] },
                new GeoBrepSolid { IsClosed = false, FaceIndices = [4, 3, 1, 0, 5] },
            ],
        };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Equal(5, geometry.Faces.Count);
        Assert.Collection(geometry.BrepSolids!,
            solid => { Assert.True(solid.IsClosed); Assert.Equal([0, 1, 2, 3, 4], solid.FaceIndices); },
            solid => { Assert.False(solid.IsClosed); Assert.Equal([0, 1, 2, 3, 4], solid.FaceIndices); });
    }

    [Fact]
    public void DeduplicateExactFaces_PutsTheFacesOfALargeSolidInAscendingOrder()
    {
        const int Count = 60;
        var faces = new List<GeoFace>();
        for (int i = 0; i < Count; i++) faces.Add(new GeoFace { OuterVertices = [[0, 0, i], [1, 0, i], [0, 1, i]] });
        faces.Add(new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]] });
        var geometry = new GeometryData
        {
            Faces = faces,
            // from the copy of the first face down to the first face itself
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, Count + 1).Reverse()] }],
        };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Equal(Enumerable.Range(0, Count), Assert.Single(geometry.BrepSolids!).FaceIndices);
    }

    [Fact]
    public void ClipGeometryToBounds_RenumbersTheFacesOfASolidAndOpensTheSolidOfACutFace()
    {
        static GeoFace Face(params double[][] corners) => new() { OuterVertices = [.. corners] };
        double[] a = [0, 0, 0], b = [1, 0, 0], c = [1, 1, 0], d = [0, 1, 0];
        double[] e = [0, 0, 1], f = [1, 0, 1], g = [1, 1, 1], h = [0, 1, 1];
        static GeoFace Small(double z) => Face([0.2, 0.2, z], [0.4, 0.2, z], [0.2, 0.4, z]);
        var source = new GeometryData
        {
            Faces =
            [
                Face(a, b, c, d), Face(e, f, g, h),                                     // bottom, top
                Face(a, b, f, e), Face(b, c, g, f), Face(c, d, h, g), Face(d, a, e, h), // sides
                Small(0.1), Small(0.2), Small(0.3), Small(0.4),
            ],
            BrepSolids =
            [
                // the top goes, the sides are cut; 42 is no face and 5 comes twice
                new GeoBrepSolid { IsClosed = true, FaceIndices = [5, 4, 3, 2, 1, 0, 5, 42] },
                // wholly inside: stays closed
                new GeoBrepSolid { IsClosed = true, FaceIndices = [6, 7, 8, 9, 6] },
                // three faces are left of it: no solid
                new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 6, 7] },
            ],
        };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 0.5], out bool changed);

        Assert.True(changed);
        Assert.Equal(9, clipped!.Faces.Count);
        Assert.Collection(clipped.BrepSolids!,
            solid => { Assert.False(solid.IsClosed); Assert.Equal([4, 3, 2, 1, 0], solid.FaceIndices); },
            solid => { Assert.True(solid.IsClosed); Assert.Equal([5, 6, 7, 8], solid.FaceIndices); });
    }

    [Fact]
    public void DeduplicateExactFaces_PreservesOneBitCoordinateDifference()
    {
        double adjacent = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1.0) + 1);
        var geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace { OuterVertices = [[0.0, 0.0, 0.0], [1.0, 0.0, 0.0], [0.0, 1.0, 0.0]] },
                new GeoFace { OuterVertices = [[0.0, 0.0, 0.0], [adjacent, 0.0, 0.0], [0.0, 1.0, 0.0]] },
            ],
        };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Equal(2, geometry.Faces.Count);
    }

    [Fact]
    public void DeduplicateExactFaces_MatchesReorderedHolesAndKeepsTheirMultiplicity()
    {
        List<double[]> outline = [[0, 0, 0], [4, 0, 0], [4, 4, 0], [0, 4, 0]];
        List<double[]> first = [[1, 1, 0], [2, 1, 0], [1, 2, 0]];
        List<double[]> second = [[2, 2, 0], [3, 2, 0], [2, 3, 0]];
        var a = new GeoFace { OuterVertices = outline, InnerVertices = [first, second] };
        var b = new GeoFace { OuterVertices = outline, InnerVertices = [second, [first[2], first[0], first[1]]] };
        var c = new GeoFace { OuterVertices = outline, InnerVertices = [first, first] };
        var geometry = new GeometryData { Faces = [a, b, c] };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Equal([a, c], geometry.Faces);
    }

    [Fact]
    public void AddCurveLengths_LocationCurvePath_IsNotApproximate()
    {
        // A mullion with a decoded location curve takes the exact path (Location.Length),
        // never the bounding-box fallback, even though its category qualifies for that
        // fallback too.
        var elem = new Element
        {
            Id = 1,
            CategoryId = -2000171, // OST_CurtainWallMullions
            Location = new LocationCurve { Length = 10.0 },
            BoundingBox = [0, 0, 0, 1, 1, 100], // dominant dimension (99) deliberately
                                                 // disagrees with Location.Length (10) so a
                                                 // regression that prefers bbox would be caught
                                                 // by the length assertion below too.
        };
        var info = new RevitFileInfo();
        info.Elements.Add(elem);

        ElementBuilder.AddCurveLengths(info);

        var param = Assert.Single(elem.Parameters, p => p.Id == -1004005);
        Assert.Equal(10.0, (double)param.Value!, precision: 9);
        Assert.False(param.IsApproximate);
    }

    [Fact]
    public void AddCurveLengths_MullionBoundingBoxFallback_IsApproximate()
    {
        // No location curve: a curtain wall mullion falls back to the dominant bounding-box
        // dimension, which AddCurveLengths must flag as approximate so a consumer that
        // requires exactness (e.g. the IFC exporter's Pset_MemberCommon.Span) can tell it
        // apart from the exact Location.Length path above.
        var elem = new Element
        {
            Id = 2,
            CategoryId = -2000171, // OST_CurtainWallMullions
            BoundingBox = [0, 0, 0, 1, 1, 12], // dominant dimension = 12
        };
        var info = new RevitFileInfo();
        info.Elements.Add(elem);

        ElementBuilder.AddCurveLengths(info);

        var param = Assert.Single(elem.Parameters, p => p.Id == -1004005);
        Assert.Equal(12.0, (double)param.Value!, precision: 9);
        Assert.True(param.IsApproximate);
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(-1.0, true)]
    [InlineData(2.0, false)]
    public void TransformGeometry_PreservesStoredArcsThroughRigidPlacements(double axis, bool rigid)
    {
        var arc = new Arc([1, 2, 0], [1, 0, 0], [0, 1, 0], 2, 0, Math.PI / 2, Edge: 12);
        var geometry = new GeometryData
        {
            Faces = [new GeoFace { OuterVertices = [[1, 2, 0], arc.At(arc.First), arc.At(arc.Last)], MeshArcs = [arc] }],
        };
        var placed = ElementBuilder.TransformGeometry(geometry, [0, -1, 0, axis, 0, 0, 0, 0, 1, 10, 20, 3]);
        var face = Assert.Single(placed!.Faces);
        if (rigid)
        {
            var transformed = Assert.Single(face.MeshArcs!);
            Assert.Equal(arc.Edge, transformed.Edge);
            Assert.Equal(arc.Radius, transformed.Radius);
            Assert.Equal(new[] { 8, 20 + axis, 3 }, transformed.Centre);
            Assert.Equal(face.OuterVertices![1], transformed.At(transformed.First));
            Assert.Equal(face.OuterVertices[2], transformed.At(transformed.Last));

            var copied = ElementBuilder.ClipGeometryToBounds(placed, [0, 10, 2, 12, 25, 4], out bool wasClipped);
            Assert.False(wasClipped);
            Assert.Same(transformed, Assert.Single(Assert.Single(copied!.Faces).MeshArcs!));

            var clipped = ElementBuilder.ClipGeometryToBounds(placed, [7, 10, 2, 12, 25, 4], out wasClipped);
            Assert.True(wasClipped);
            Assert.Null(Assert.Single(clipped!.Faces).MeshArcs);
        }
        else Assert.Null(face.MeshArcs);
    }

    [Fact]
    public void ClipGeometryToBounds_UsesExactSerializedPlane()
    {
        var geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace
                {
                    OuterVertices =
                    [
                        [0.0, 0.0, 0.0], [1.0, 0.0, 0.0],
                        [1.0, 0.0, 2.0], [0.0, 0.0, 2.0],
                    ],
                },
            ],
        };

        var clipped = ElementBuilder.ClipGeometryToBounds(geometry, [0, -1, 0, 1, 1, 1.25]);

        Assert.NotNull(clipped);
        Assert.All(clipped!.Faces.SelectMany(face => face.OuterVertices!),
            point => Assert.InRange(point[2], 0, 1.25));
        Assert.Contains(clipped.Faces.SelectMany(face => face.OuterVertices!),
            point => BitConverter.DoubleToInt64Bits(point[2]) == BitConverter.DoubleToInt64Bits(1.25));
    }

    private static ViewFacingLine ProjectedLine(double x) => new([x, 0, 0], [x + 1, 0, 0], [0, 0, 1], 7);

    private static GeometryData SquareWithLines(params ViewFacingLine[] lines) => new()
    {
        Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]] }],
        ViewFacingLines = lines.ToList(),
    };

    [Fact]
    public void ClipGeometryToBounds_GivesTheResultItsOwnViewFacingLines()
    {
        var source = SquareWithLines(ProjectedLine(0));

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [-5, -5, -5, 5, 5, 5])!;
        // Appending a symbol to the clipped geometry must not reach back into the source it was cut from.
        ElementBuilder.AppendPlacedGeometry(clipped, SquareWithLines(ProjectedLine(10)));

        Assert.NotSame(source.ViewFacingLines, clipped.ViewFacingLines);
        Assert.Equal(2, clipped.ViewFacingLines!.Count);
        Assert.Single(source.ViewFacingLines!);
    }

    [Theory]
    [InlineData(0x00008204u, 0x00088204u, false)]
    [InlineData(0x00088204u, 0x00008204u, false)]
    [InlineData(0x00008204u, 0x00088204u, true)]
    [InlineData(0x00088204u, 0x00008204u, true)]
    public void OfTwoFacesWithOneOutline_TheFaceTheSolidStillHasIsKept(uint firstFlags, uint secondFlags, bool envelopeOnly)
    {
        List<double[]> outline = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        GRepFace Face(uint flags) => envelopeOnly
            ? new() { XVector = [1, 0, 0], YVector = [0, 1, 0], Envelope = [0, 0, 1, 1], GInfoFlags = flags }
            : new() { XVector = [0, 0, 1], Vertices = outline, GInfoFlags = flags };
        var grep = new GRepData { BoundingBox = [0, 0, 0, 1, 1, 0], Faces = [Face(firstFlags), Face(secondFlags)] };

        var face = Assert.Single(ElementBuilder.BuildGeometryData(grep)!.Faces);

        Assert.False(face.Retired);
    }

    // A curtain wall keeps an unfilled box where its body was, which no view draws.
    [Fact]
    public void AnUnfilledCopyDoesNotTakeThePlaceOfAnEarlierFace()
    {
        List<double[]> outline = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        GRepFace Face(uint flags) => new() { XVector = [0, 0, 1], Vertices = outline, GInfoFlags = flags };
        var grep = new GRepData { BoundingBox = [0, 0, 0, 1, 1, 0], Faces = [Face(0x00008204), Face(0x000880E4)] };

        var face = Assert.Single(ElementBuilder.BuildGeometryData(grep)!.Faces);

        Assert.True(face.Retired);
    }

    [Fact]
    public void ACutCopyOfAnEarlierFaceIsStillAnEarlierFace()
    {
        var source = new GeometryData
        {
            Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], GInfoFlags = 0x00008204 }],
        };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [-5, -5, -5, 5, 5, 5])!;

        Assert.True(Assert.Single(clipped.Faces).PlacedFromRetired);
    }

    [Fact]
    public void BuildGeometryData_GivesTheResultItsOwnViewFacingLines()
    {
        var grep = new GRepData { BoundingBox = [0, 0, 0, 1, 1, 0], ViewFacingLines = [ProjectedLine(0)] };

        var built = ElementBuilder.BuildGeometryData(grep)!;
        ElementBuilder.AppendPlacedGeometry(built, SquareWithLines(ProjectedLine(10)));

        Assert.NotSame(grep.ViewFacingLines, built.ViewFacingLines);
        Assert.Equal(2, built.ViewFacingLines!.Count);
        Assert.Single(grep.ViewFacingLines);
    }

    [Fact]
    public void EveryFaceCopy_KeepsTheGraphicsStyleOfThePolygonMeshNode()
    {
        var grep = new GRepData
        {
            Faces =
            [
                new GRepFace
                {
                    Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], Origin = [0, 0, 0], XVector = [0, 0, 1],
                    PolygonMesh = true, PolyMeshStyle = 293358,
                },
            ],
        };

        var built = ElementBuilder.BuildGeometryData(grep)!;
        var placed = ElementBuilder.TransformGeometry(built, [1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 0, 0])!;
        var appended = new GeometryData { Faces = [] };
        ElementBuilder.AppendPlacedGeometry(appended, placed);
        var clipped = ElementBuilder.ClipGeometryToBounds(appended, [-10, -10, -10, 10, 10, 10])!;

        Assert.All(new[] { built, placed, appended, clipped },
            geometry => Assert.Equal(293358, Assert.Single(geometry.Faces).PolyMeshStyle));
    }

    // The stored box and the stored corners of a face that lies on it differ in their last bits: nothing is cut there, where a cut
    // between two such corners would put a point anywhere along their side.
    [Fact]
    public void ClipGeometryToBounds_LeavesAFaceOnAPlaneUpToTheLastBits()
    {
        double below = Math.BitDecrement(1.0), above = Math.BitIncrement(Math.BitIncrement(1.0));
        List<double[]> outline = [[0, 0, above], [1, 0, below], [2, 0, 1], [1, 1, above]];
        var source = new GeometryData { Faces = [new GeoFace { OuterVertices = outline }] };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, 0, 1, 2, 1, 2], out bool changed);

        Assert.False(changed);
        Assert.Equal(outline, Assert.Single(clipped!.Faces).OuterVertices);
    }

    [Fact]
    public void ClipGeometryToBounds_CutsASideThatLeavesFromACornerOnThePlaneAtThatCorner()
    {
        double below = Math.BitDecrement(1.0);
        var source = new GeometryData { Faces = [new GeoFace { OuterVertices = [[0, 0, below], [1, 0, 2], [2, 0, below], [1, 0, 0]] }] };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, 0, 1, 2, 1, 2], out bool changed);

        Assert.True(changed);
        Assert.Equal([[0, 0, below], [1, 0, 2], [2, 0, below]], Assert.Single(clipped!.Faces).OuterVertices);
    }

    [Fact]
    public void ClipGeometryToBounds_CopiesAndDeduplicatesAnUncutFace()
    {
        double[] a = [0, 0, 0], b = [1, 0, 0], c = [1, 1, 1];
        var source = new GeometryData { Faces = [new GeoFace { OuterVertices = [a, a, b, c, a] }] };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 1], out bool changed);

        Assert.False(changed);
        Assert.NotNull(clipped);
        var polygon = Assert.Single(clipped.Faces).OuterVertices!;
        Assert.Equal([a, b, c], polygon);
        Assert.NotSame(a, polygon[0]);
        Assert.Equal(5, source.Faces[0].OuterVertices!.Count);
    }

    [Fact]
    public void ExactFaceDeduplicationKeepsBitwiseDistinctCornersAndTheFirstEquivalentFace()
    {
        double[] a = [0, 0, 0], b = [1, 0, 0], c = [0, 1, 0];
        var first = new GeoFace { OuterVertices = [a, b, c], InnerVertices = [[a], [b, c]] };
        var equivalent = new GeoFace { OuterVertices = [b, a, c], InnerVertices = [[c, b], [a]] };
        var distinct = new GeoFace { OuterVertices = [[-0.0, 0, 0], b, c], InnerVertices = [[a], [b, c]] };
        var noHoles = new GeoFace { OuterVertices = [a, b, c] };
        var emptyHole = new GeoFace { OuterVertices = [c, a, b], InnerVertices = [[]] };
        var data = new GeometryData { Faces = [first, equivalent, distinct, noHoles, emptyHole] };

        ElementBuilder.DeduplicateExactFaces(data);

        Assert.Collection(data.Faces, face => Assert.Same(first, face),
            face => Assert.Same(distinct, face), face => Assert.Same(noHoles, face));
    }

    [Fact]
    public void PlacedSymbol_ReusesLocalFacesAcrossClippedAndUnclippedInstances()
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var symbol = TriangleAt(0);
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<GRepData, Lazy<GeometryData?>>(ReferenceEqualityComparer.Instance);
        var state = new ParsingState { SymbolPlacementGeometry = cache };
        state.GrepBlocks[1] = symbol;
        state.GrepBlocks[2] = new GRepData
        {
            BoundingBox = [0.5, 0, 0, 1, 1, 1],
            Instances = [new GRepInstance { SymbolElemId = 1, Transform = identity }],
        };

        var info = new RevitFileInfo();
        ElementBuilder.BuildBlockOnlyElement(2, state, info);
        var clipped = Assert.IsType<GeometryData>(Assert.Single(info.Elements).Geometry);
        var clippedFace = Assert.Single(clipped.Faces);
        Assert.True(clipped.PlacedSymbolClipped);
        Assert.All(clippedFace.OuterVertices!, point => Assert.InRange(point[0], 0.5, 1));
        Assert.Equal(clippedFace.OuterVertices![0], clippedFace.Origin);
        Assert.NotSame(clippedFace.OuterVertices[0], clippedFace.Origin);
        Assert.Null(clippedFace.QuadratureArea);

        var localGeometry = Assert.IsType<GeometryData>(cache[symbol].Value);
        clippedFace.OuterVertices[0][0] = 100;
        var translated = (double[])identity.Clone();
        translated[9] = 10;
        var placed = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, translated, state, []));
        var placedFace = Assert.Single(placed.Faces);

        Assert.Same(localGeometry, Assert.Single(cache).Value.Value);
        Assert.Equal(0, Assert.Single(localGeometry.Faces).OuterVertices![0][0]);
        Assert.Equal([10, 0, 0, 11, 1, 0], placed.BoundingBox!);
        Assert.Equal(7.0, placedFace.QuadratureArea);
        Assert.Equal(42, placedFace.NestedRenderStyleId);
        Assert.NotSame(placedFace.OuterVertices![0], placedFace.Origin);
    }

    [Fact]
    public void PlacedSymbol_CachesEachSelectedDetailRepresentation()
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var fine = TriangleAt(0);
        fine.Coarse = TriangleAt(10);
        fine.Medium = TriangleAt(20);
        fine.CoarseQuantities = TriangleAt(30);
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<GRepData, Lazy<GeometryData?>>(ReferenceEqualityComparer.Instance);
        var state = new ParsingState { SymbolPlacementGeometry = cache };
        state.GrepBlocks[1] = fine;

        double Place(ElementBuilder.GeometryDetail detail = ElementBuilder.GeometryDetail.Fine) =>
            ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, [], detail: detail)!.Faces[0].OuterVertices![0][0];

        Parallel.Invoke(
            () => Assert.Equal(0, Place()),
            () => Assert.Equal(20, Place(ElementBuilder.GeometryDetail.Medium)),
            () => Assert.Equal(10, Place(ElementBuilder.GeometryDetail.Coarse)),
            () => Assert.Equal(30, Place(ElementBuilder.GeometryDetail.CoarseQuantities)));
        Assert.Equal(0, Place());
        Assert.Equal(4, cache.Count);
    }

    // Block 2 has a measured node of its own and places symbol 1, which has one too; element 3 places symbol 2. The elements of a
    // file are built in parallel, so element 3 can be built before or after element 2.
    [Fact]
    public void BuildingElements_LeavesTheNodeListsOfTheirBlocksAsDecoded()
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var state = new ParsingState { SymbolPlacementGeometry = new(ReferenceEqualityComparer.Instance) };
        state.GrepBlocks[1] = MeasuredTriangleAt(0, volume: 3);
        var block = MeasuredTriangleAt(10, volume: 7);
        block.Instances = [new GRepInstance { SymbolElemId = 1, Transform = identity }];
        state.GrepBlocks[2] = block;
        state.GrepBlocks[3] = new GRepData { Instances = [new GRepInstance { SymbolElemId = 2, Transform = identity }] };

        (List<(int, double)> Measures, List<int> Nodes) Build(uint id)
        {
            var info = new RevitFileInfo();
            ElementBuilder.BuildBlockOnlyElement(id, state, info);
            var geometry = Assert.Single(info.Elements).Geometry!;
            return (geometry.NodeMeasures!.Select(measure => (measure.Node, measure.Volume)).ToList(),
                geometry.MeshNodes!.Select(node => node.Node).ToList());
        }

        var placingBefore = Build(3);
        var first = Build(2);
        var second = Build(2);
        var placingAfter = Build(3);

        Assert.Equal([(1, 7d), (2, 3d)], first.Measures);
        Assert.Equal([1, 2], first.Nodes);
        Assert.Equal(first.Measures, second.Measures);
        Assert.Equal(first.Nodes, second.Nodes);
        Assert.Equal(placingBefore.Measures, placingAfter.Measures);
        Assert.Equal(placingBefore.Nodes, placingAfter.Nodes);
        Assert.Equal(7, Assert.Single(block.NodeMeasures!).Volume);
        Assert.Equal(1, Assert.Single(block.MeshNodes!).Node);
    }

    private static GRepData MeasuredTriangleAt(double x, double volume)
    {
        var block = TriangleAt(x);
        block.Faces[0] = block.Faces[0] with { GeometryNode = 1 };
        block.NodeMeasures = [new MeshNodeMeasure(1, 1, volume)];
        block.MeshNodes = [new GeometryNode(1, 0, [], 1)];
        return block;
    }

    [Fact]
    public void PlacedSymbol_KeepsTheFacesOfASolidOnceEachInTheOrderOfTheSolid()
    {
        var symbol = new GRepData
        {
            Faces = [.. Enumerable.Range(0, 5).Select(index => TriangleAt(index * 3).Faces[0])],
            // 4 comes twice; 99 and -1 are no faces
            Solids = [new GRepSolid { IsClosed = true, FaceIndices = [4, 3, 2, 1, 0, 4, 99, -1] }],
        };
        var state = new ParsingState();
        state.GrepBlocks[1] = symbol;

        // the geometry of the block, and the same geometry placed
        var own = ElementBuilder.BuildGeometryData(symbol)!;
        var placed = ElementBuilder.BuildPlacedSymbolGeometry(1, [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0], state, [])!;

        Assert.Equal(5, own.Faces.Count);
        Assert.Equal(5, placed.Faces.Count);
        foreach (var geometry in new[] { own, placed })
        {
            var solid = Assert.Single(geometry.BrepSolids!);
            Assert.True(solid.IsClosed);
            Assert.Equal([4, 3, 2, 1, 0], solid.FaceIndices);
        }
    }

    private static GRepData TriangleAt(double x) => new()
    {
        Faces = [new GRepFace
        {
            Vertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]],
            Origin = [x, 0, 0],
            XVector = [0, 0, 1],
            QuadratureArea = 7,
            RenderStyleId = 42,
        }],
    };
}
