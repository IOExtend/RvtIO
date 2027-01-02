using RvtIO.Model;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementBuilderGeometryTests
{
    [Theory]
    [InlineData(0, 1, 12.0)]
    // faces of its own, or more than one placement, do not say where the instance stands
    [InlineData(1, 1, null)]
    [InlineData(0, 2, null)]
    public void OnlyGraphicsThatAreOnePlacementGiveTheOriginHeight(int faces, int instances, double? z)
    {
        var graphics = new GRepData
        {
            Faces = [.. Enumerable.Range(0, faces).Select(_ => new GRepFace())],
            Instances = [.. Enumerable.Range(0, instances).Select(_ => new GRepInstance { Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 3, 4, 12] })],
        };
        Assert.Equal(z, ElementBuilder.PlacementOriginZ(graphics));
    }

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

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(8)]
    public void OwnedPlacementReusesItsFaceListOnlyUntilTheFirstDrop(int removed)
    {
        var source = new GeometryData();
        for (int i = 0; i < 9; i++)
        {
            double z = i == removed ? 3 : 0;
            source.Faces.Add(new GeoFace { OuterVertices = [[0, 0, z], [1, 0, z], [0, 1, z]] });
        }

        var result = ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 1], out bool changed, ownsSource: true)!;

        Assert.Equal(removed >= 0, changed);
        Assert.Equal(removed < 0, ReferenceEquals(source.Faces, result.Faces));
        if (removed >= 7) Assert.Equal(8, result.Faces.Capacity);
        Assert.Equal(source.Faces.Where((_, i) => i != removed), result.Faces);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClipGeometryToBounds_RenumbersTheFacesOfASolidAndOpensTheSolidOfACutFace(bool ownsSource)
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

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 0.5], out bool changed, ownsSource);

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

    [Fact]
    public void TransformGeometry_CopiesRunsAndCompactsOnlyConsecutiveIndices()
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var contiguous = new List<int> { 1, 2, 3, 4 };
        var source = new GeometryData
        {
            Faces = Enumerable.Range(0, 6).Select(z => new GeoFace { OuterVertices = [[0, 0, z], [1, 0, z], [0, 1, z]] }).ToList(),
            BrepSolids =
            [
                new() { FaceIndices = FaceIndexList.Run(2, 4), IsClosed = true },
                new() { FaceIndices = contiguous },
                new() { FaceIndices = [4, 2, 4, -1, 6, 1, 0] },
                new() { FaceIndices = FaceIndexList.Run(-1, 5) },
                new() { FaceIndices = FaceIndexList.Run(3, 4) },
            ],
        };

        var first = Assert.IsType<GeometryData>(ElementBuilder.TransformGeometry(source, identity));
        var second = Assert.IsType<GeometryData>(ElementBuilder.TransformGeometry(source, identity));
        var solids = first.BrepSolids!;
        Assert.Collection(solids,
            solid => { Assert.True(solid.IsClosed); Assert.Equal([2, 3, 4, 5], solid.FaceIndices); },
            solid => { Assert.False(solid.IsClosed); Assert.Equal([1, 2, 3, 4], solid.FaceIndices); },
            solid => Assert.Equal([4, 2, 1, 0], solid.FaceIndices),
            solid => Assert.Equal([0, 1, 2, 3], solid.FaceIndices));
        Assert.True(solids[0].FaceIndices.IsRun);
        Assert.True(solids[1].FaceIndices.IsRun);
        Assert.False(solids[2].FaceIndices.IsRun);

        var target = new GeometryData { Faces = [new()] };
        ElementBuilder.AppendPlacedGeometry(target, first);
        Assert.Equal([3, 4, 5, 6], target.BrepSolids![0].FaceIndices);
        target.BrepSolids[0].FaceIndices[1] = 0;
        Assert.Equal([2, 3, 4, 5], source.BrepSolids![0].FaceIndices);
        Assert.Equal([2, 3, 4, 5], second.BrepSolids![0].FaceIndices);
        Assert.Equal([1, 2, 3, 4], contiguous);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransformGeometry_RenumbersSolidsAfterShortAndNonfinitePolygons(bool shortFirst)
    {
        static GeoFace Triangle(double z) => new() { OuterVertices = [[0, 0, z], [1, 0, z], [0, 1, z]] };
        var line = new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0]] };
        var invalid = Triangle(double.NaN);
        var source = new GeometryData
        {
            Faces = [Triangle(0), Triangle(1), shortFirst ? line : invalid, Triangle(3), Triangle(4), Triangle(5), shortFirst ? invalid : line],
            BrepSolids =
            [
                new() { FaceIndices = FaceIndexList.Run(0, 7), IsClosed = true },
                new() { FaceIndices = [5, 2, 3, 1, 4, 6, 1] },
                new() { FaceIndices = FaceIndexList.Run(0, 4) },
            ],
        };

        var placed = Assert.IsType<GeometryData>(ElementBuilder.TransformGeometry(source, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]));
        Assert.Equal(5, placed.Faces.Count);
        Assert.Collection(placed.BrepSolids!,
            solid => { Assert.True(solid.IsClosed); Assert.True(solid.FaceIndices.IsRun); Assert.Equal([0, 1, 2, 3, 4], solid.FaceIndices); },
            solid => { Assert.False(solid.IsClosed); Assert.False(solid.FaceIndices.IsRun); Assert.Equal([4, 2, 1, 3], solid.FaceIndices); });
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
    [InlineData(false)]
    [InlineData(true)]
    public void BuildGeometryData_KeepsLongRunsBeforeAnOptionalFinalDuplicate(bool duplicate)
    {
        var indices = Enumerable.Range(1, 256).ToList();
        var block = new GRepData
        {
            Faces = [.. Enumerable.Range(0, 257).Select(i => TriangleAt(i).Faces[0])],
            Solids =
            [
                new() { FaceIndices = indices, IsClosed = true },
                new() { FaceIndices = [duplicate ? 257 : 1, 2, 3, 4] },
                new() { FaceIndices = [-1, 0, 1, 2, 3, int.MaxValue] },
                new() { FaceIndices = [254, 255, 256, 258] },
                new() { FaceIndices = [1, 2, 3] },
            ],
        };
        if (duplicate) block.Faces.Add(TriangleAt(1).Faces[0]);

        var built = Assert.IsType<GeometryData>(ElementBuilder.BuildGeometryData(block));
        Assert.Equal(257, built.Faces.Count);
        Assert.Collection(built.BrepSolids!,
            solid => { Assert.True(solid.IsClosed); Assert.True(solid.FaceIndices.IsRun); Assert.Equal<int>(indices, solid.FaceIndices); },
            solid => { Assert.False(solid.IsClosed); Assert.True(solid.FaceIndices.IsRun); Assert.Equal([1, 2, 3, 4], solid.FaceIndices); },
            solid => Assert.Equal([0, 1, 2, 3], solid.FaceIndices));
        built.BrepSolids![0].FaceIndices.Offset(10);
        Assert.Equal(1, indices[0]);
    }

    [Fact]
    public void BuildGeometryData_MapsDuplicateEnvelopesAndPolygonsWithoutLosingGhostNodes()
    {
        static GRepFace Polygon(int z) => new()
        {
            XVector = [0, 0, 1], Vertices = [[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]],
        };
        static GRepFace Envelope(int z) => new()
        {
            Origin = [0, 0, z], XVector = [1, 0, 0], YVector = [0, 1, 0], Envelope = [0, 0, 1, 1],
        };
        var block = new GRepData
        {
            Faces =
            [
                Polygon(0), Envelope(1), Polygon(2), Envelope(3),
                Envelope(0) with { GeometryNode = 9, SourceFace = 1, GeometryStyle = 7 },
                Polygon(1) with { GeometryNode = 9, SourceFace = 2, RenderStyleId = 8 },
                Envelope(2) with { GeometryNode = 9, SourceFace = 3 },
                Polygon(3) with { GeometryNode = 9, SourceFace = 4 },
                Envelope(4), Polygon(5),
            ],
            Solids =
            [
                new() { FaceIndices = [4, 5, 6, 7, 8, 9] },
                new() { FaceIndices = [7, 1, 8, 0, 4, 7, -1, 10], IsClosed = true },
                new() { FaceIndices = [4, 0, 5, 6] },
                new() { FaceIndices = [0, 4, 5, 6, 7, 8] },
            ],
        };

        var built = Assert.IsType<GeometryData>(ElementBuilder.BuildGeometryData(block, false, includeEdgesAndInstances: false));
        Assert.Equal(6, built.Faces.Count);
        Assert.Equal((9, 7, 8), Assert.Single(built.GhostNodes!));
        Assert.Collection(built.BrepSolids!,
            solid => { Assert.True(solid.FaceIndices.IsRun); Assert.Equal([0, 1, 2, 3, 4, 5], solid.FaceIndices); },
            solid => { Assert.True(solid.IsClosed); Assert.False(solid.FaceIndices.IsRun); Assert.Equal([3, 1, 4, 0], solid.FaceIndices); },
            solid => { Assert.True(solid.FaceIndices.IsRun); Assert.Equal([0, 1, 2, 3, 4], solid.FaceIndices); });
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

    // Two solids of one record can share an end cap. When Revit takes only one of them, the faces of the other are left out,
    // so a single copy of the cap would leave a hole in the one that is drawn.
    [Theory]
    [InlineData(-3, 5, "polygon")]
    [InlineData(5, -3, "polygon")]
    [InlineData(-3, 5, "envelope")]
    [InlineData(5, -3, "envelope")]
    [InlineData(-3, 5, "holed")]
    [InlineData(5, -3, "holed")]
    public void AFaceOfATakenNodeIsNotReplacedByTheOneOfAnUntakenNode(int firstNode, int secondNode, string kind)
    {
        List<double[]> outline = [[0, 0, 0], [3, 0, 0], [3, 3, 0], [0, 3, 0]];
        GRepFace Face(int node) => kind == "envelope"
            ? new() { XVector = [1, 0, 0], YVector = [0, 1, 0], Envelope = [0, 0, 3, 3], GeometryNode = node }
            : new()
            {
                XVector = [0, 0, 1], Vertices = outline, GeometryNode = node,
                InnerVertices = kind == "holed" ? [[[1, 1, 0], [1, 2, 0], [2, 2, 0], [2, 1, 0]]] : null,
            };
        // The third and fourth face repeat a face of their own kind.
        var grep = new GRepData
        {
            BoundingBox = [0, 0, 0, 3, 3, 0],
            Faces = [Face(firstNode), Face(secondNode), Face(firstNode * 2), Face(secondNode * 2)],
        };

        var faces = ElementBuilder.BuildGeometryData(grep, separateFacesWithDistinctOpenings: true)!.Faces;

        // The face of the taken node stands for a later one of an untaken node, but not the other way round.
        Assert.Equal(firstNode < 0 ? [firstNode, secondNode] : [firstNode], faces.Select(face => face.GeometryNode));
    }

    [Fact]
    public void ATakenSolidEqualToAnUntakenOneKeepsItsFacesAndIsNoGhostNode()
    {
        static GRepFace Face(int z, int node) => new()
        {
            XVector = [0, 0, 1], Vertices = [[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]], GeometryNode = node, SourceFace = (uint)(100 * Math.Abs(node) + z),
        };
        var grep = new GRepData
        {
            BoundingBox = [0, 0, 0, 1, 1, 3],
            Faces = [Face(0, -3), Face(1, -3), Face(2, -3), Face(3, -3), Face(0, 5), Face(1, 5), Face(2, 5), Face(3, 5)],
            Solids = [new() { FaceIndices = [0, 1, 2, 3], IsClosed = true }, new() { FaceIndices = [4, 5, 6, 7], IsClosed = true }],
        };

        var geometry = ElementBuilder.BuildGeometryData(grep)!;

        Assert.Null(geometry.GhostNodes);
        Assert.Collection(geometry.BrepSolids!,
            solid => Assert.All(solid.FaceIndices, index => Assert.Equal(-3, geometry.Faces[index].GeometryNode)),
            solid => Assert.All(solid.FaceIndices, index => Assert.Equal(5, geometry.Faces[index].GeometryNode)));
    }

    // Hidden, visible, hidden, visible: a hidden solid must not get the face of a visible one, or it would count as visible.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SolidsThatShareACapReferToTheCapOfTheirOwnKind(bool placed)
    {
        int[] nodes = [-3, 5, -7, 9];
        var heights = nodes.SelectMany((_, solid) => new[] { 0, 10 * solid + 1, 10 * solid + 2, 10 * solid + 3 }).ToList();
        static List<double[]> Outline(int z) => [[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]];
        GeometryData geometry;
        if (placed)
        {
            geometry = new GeometryData
            {
                Faces = heights.Select((z, i) => new GeoFace { OuterVertices = Outline(z), GeometryNode = nodes[i / 4] }).ToList(),
                BrepSolids = nodes.Select((_, solid) => new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(4 * solid, 4).ToList() }).ToList(),
            };
            ElementBuilder.DeduplicateExactFaces(geometry);
        }
        else
        {
            geometry = ElementBuilder.BuildGeometryData(new GRepData
            {
                BoundingBox = [0, 0, 0, 1, 1, 33],
                Faces = heights.Select((z, i) => new GRepFace { XVector = [0, 0, 1], Vertices = Outline(z), GeometryNode = nodes[i / 4] }).ToList(),
                Solids = nodes.Select((_, solid) => new GRepSolid { IsClosed = true, FaceIndices = Enumerable.Range(4 * solid, 4).ToList() }).ToList(),
            })!;
        }

        Assert.Equal(14, geometry.Faces.Count);   // 16 less the third and fourth cap
        Assert.Equal([-1, 1, -1, 1], geometry.BrepSolids!.Select(solid =>
            Assert.Single(solid.FaceIndices.Select(index => Math.Sign(geometry.Faces[index].GeometryNode)).Distinct())));
    }

    [Theory]
    [InlineData(-3, 5)]
    [InlineData(5, -3)]
    public void DeduplicateExactFaces_KeepsAFaceOfATakenNodeThatRepeatsOneOfAnUntakenNode(int firstNode, int secondNode)
    {
        static GeoFace Face(double z, int node) => new() { OuterVertices = [[0, 0, z], [1, 0, z], [0, 1, z]], GeometryNode = node };
        var geometry = new GeometryData { Faces = [Face(0, firstNode), Face(0, secondNode), Face(0, firstNode), Face(0, secondNode)] };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Equal(firstNode < 0 ? [firstNode, secondNode] : [firstNode], geometry.Faces.Select(face => face.GeometryNode));
    }

    // Two solids that touch along a whole face each have it, and it looks out of both: with one copy the other solid is open.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SolidsThatTouchAlongAWholeFaceEachKeepIt(bool placed)
    {
        // Three boxes in a row, the last one beside the repeat of its own cap that a second representation leaves.
        static List<double[]> Cap(int x) => [[x, 0, 0], [x, 1, 0], [x, 1, 1], [x, 0, 1]];
        var faces = new List<(List<double[]> Ring, double[] Normal, int Node)>();
        foreach (int x in new[] { 0, 1, 2 })
        {
            faces.Add((Cap(x), [-1, 0, 0], x + 1));
            faces.Add((Cap(x + 1), [1, 0, 0], x + 1));
            faces.Add(([[x, 0, 0], [x + 1, 0, 0], [x + 1, 1, 0], [x, 1, 0]], [0, 0, -1], x + 1));
            faces.Add(([[x, 0, 1], [x + 1, 0, 1], [x + 1, 1, 1], [x, 1, 1]], [0, 0, 1], x + 1));
        }
        faces.Add((Cap(3), [1, 0, 0], 4));
        GeometryData geometry;
        if (placed)
        {
            geometry = new GeometryData
            {
                Faces = [.. faces.Select(face => new GeoFace([0, 0, 0], face.Normal) { OuterVertices = face.Ring, GeometryNode = face.Node })],
                BrepSolids = [.. Enumerable.Range(0, 3).Select(solid => new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(4 * solid, 4).ToList() })],
            };
            ElementBuilder.DeduplicateExactFaces(geometry);
        }
        else
        {
            geometry = ElementBuilder.BuildGeometryData(new GRepData
            {
                BoundingBox = [0, 0, 0, 3, 1, 1],
                Faces = [.. faces.Select(face => new GRepFace { XVector = face.Normal, Vertices = face.Ring, GeometryNode = face.Node })],
                Solids = [.. Enumerable.Range(0, 3).Select(solid => new GRepSolid { IsClosed = true, FaceIndices = Enumerable.Range(4 * solid, 4).ToList() })],
            })!;
        }

        Assert.Equal([1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3], geometry.Faces.Select(face => face.GeometryNode));
        Assert.Equal([1, 2, 3], geometry.BrepSolids!.Select(solid =>
            Assert.Single(solid.FaceIndices.Select(index => geometry.Faces[index].GeometryNode).Distinct())));
    }

    [Fact]
    public void AFacePlacedForItsAreaAloneIsMerged()
    {
        static GeoFace Face(int node) => new() { Normal = [], OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], GeometryNode = node };
        var geometry = new GeometryData { Faces = [Face(1), Face(2)] };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Single(geometry.Faces);
    }

    // Only what is drawn needs its own copy: a hidden or void face, or one of a curved surface, is merged as before.
    [Theory]
    [InlineData(5, "plain", 2)]
    [InlineData(2, "plain", 1)]
    [InlineData(5, "same way", 1)]
    [InlineData(5, "curved", 1)]
    [InlineData(5, "void", 1)]
    public void AnOpposedFaceIsKeptOnlyForAnotherDrawnSolid(int node, string kind, int kept)
    {
        GRepFace Face(int of, double side) => new()
        {
            XVector = [0, 0, side], Vertices = [[0, 0, 0], [3, 0, 0], [3, 3, 0]], GeometryNode = of, CurvedSurface = kind == "curved",
            // The style of a void form, whose faces are not filled.
            RenderStyleId = kind == "void" && of == node ? -4000010 : null,
            GInfoFlags = kind == "void" ? ProductRules.FaceActiveFlag | (of == node ? 0 : ProductRules.FaceFillFlag) : null,
        };
        var grep = new GRepData { BoundingBox = [0, 0, 0, 3, 3, 0], Faces = [Face(2, 1), Face(node, kind == "same way" ? 1 : -1)] };

        Assert.Equal(kept, ElementBuilder.BuildGeometryData(grep)!.Faces.Count);
    }

    // Two unit boxes touch on x = 1, and a visibility-hidden copy of the left cap of the second one coincides with that cap. Whichever
    // record comes first, the second box keeps its own cap with its own normal, so both sides of the interface are drawn.
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public void AHiddenTouchingCapKeepsItsOwnShell(bool placed, bool hiddenFirst, bool sameNode)
    {
        var faces = new List<(List<double[]> Ring, double[] Normal, int Node, bool Hidden)>();
        void Box(double x0, int node)
        {
            double x1 = x0 + 1;
            faces.Add(([[x0, 0, 0], [x0, 1, 0], [x0, 1, 1], [x0, 0, 1]], [-1, 0, 0], node, false));
            faces.Add(([[x1, 0, 0], [x1, 1, 0], [x1, 1, 1], [x1, 0, 1]], [1, 0, 0], node, false));
            faces.Add(([[x0, 0, 0], [x1, 0, 0], [x1, 1, 0], [x0, 1, 0]], [0, 0, -1], node, false));
            faces.Add(([[x0, 0, 1], [x1, 0, 1], [x1, 1, 1], [x0, 1, 1]], [0, 0, 1], node, false));
            faces.Add(([[x0, 0, 0], [x1, 0, 0], [x1, 0, 1], [x0, 0, 1]], [0, -1, 0], node, false));
            faces.Add(([[x0, 1, 0], [x1, 1, 0], [x1, 1, 1], [x0, 1, 1]], [0, 1, 0], node, false));
        }
        Box(0, 1);
        Box(1, 2);
        List<double[]> hiddenRing = [[1, 0, 0], [1, 1, 0], [1, 1, 1], [1, 0, 1]];
        var hidden = (hiddenRing, new double[] { -1, 0, 0 }, 2, true);
        if (hiddenFirst) faces.Insert(0, hidden);
        else faces.Add(hidden);
        List<int> Solid(int node) => faces.Select((face, index) => (face, index))
            .Where(item => item.face.Node == node).Select(item => item.index).ToList();
        int Node(int node) => sameNode ? 1 : node;

        GeometryData geometry;
        if (placed)
        {
            geometry = new GeometryData
            {
                Faces = [.. faces.Select(face => new GeoFace([0, 0, 0], face.Normal)
                {
                    OuterVertices = face.Ring, GeometryNode = Node(face.Node), PlacedFromHidden = face.Hidden, PlaneSurface = true,
                })],
                BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = Solid(1) }, new GeoBrepSolid { IsClosed = true, FaceIndices = Solid(2) }],
            };
            ElementBuilder.DeduplicateExactFaces(geometry);
        }
        else
        {
            geometry = ElementBuilder.BuildGeometryData(new GRepData
            {
                BoundingBox = [0, 0, 0, 2, 1, 1],
                Faces = [.. faces.Select(face => new GRepFace
                {
                    XVector = face.Normal, Vertices = face.Ring, GeometryNode = Node(face.Node), PlaneSurface = true,
                    GInfoFlags = face.Hidden ? ProductRules.FaceActiveFlag | 0xE0u : null,
                })],
                Solids = [new GRepSolid { IsClosed = true, FaceIndices = Solid(1) }, new GRepSolid { IsClosed = true, FaceIndices = Solid(2) }],
            })!;
        }

        var (volume, plusX, minusX) = MeasureFaces(geometry.Faces);
        Assert.Equal(2, plusX);
        Assert.Equal(2, minusX);
        Assert.Equal(2.0, volume, 9);
        Assert.Equal(12, geometry.Faces.Count);
        Assert.Equal(2, geometry.BrepSolids!.Count);
        foreach (var (solid, shell) in geometry.BrepSolids.Select((solid, shell) => (solid, shell)))
        {
            var boundary = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
            Assert.Equal(6, boundary.Length);
            var cap = Assert.Single(boundary, face => face.OuterVertices is { } ring && ring.All(vertex => vertex[0] == 1));
            Assert.Equal(shell == 0 ? 1 : -1, cap.DisplayFace.Normal[0]);

            static (double, double, double) Point(double[] p) => (p[0], p[1], p[2]);
            var edges = boundary.Select(face => Assert.IsType<List<double[]>>(face.OuterVertices)).SelectMany(ring => ring.Select((p, i) =>
            {
                var a = Point(p);
                var b = Point(ring[(i + 1) % ring.Count]);
                return a.CompareTo(b) < 0 ? (a, b) : (b, a);
            })).GroupBy(edge => edge).ToArray();
            Assert.Equal(12, edges.Length);
            Assert.All(edges, edge => Assert.Equal(2, edge.Count()));
        }
        Assert.Equal(2.0, SolidQuantities.OfAllSolids(geometry)!.Value.Volume, 9);
    }

    // The symbol's own build keeps a hidden copy of its left cap as the boundary and draws it with the live record. Placed beside
    // the element's box, that cap is still the other side of the shared face.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATouchingCapOfAPlacedSymbolStaysBesideItsHiddenCopy(bool hiddenFirst)
    {
        static GRepFace Read((List<double[]> Ring, double[] Normal) face, uint? flags = null) =>
            new() { XVector = face.Normal, Vertices = face.Ring, GeometryNode = 1, GInfoFlags = flags };
        var box = UnitBox(0);
        var records = box.Select(face => Read(face)).ToList();
        records.Insert(hiddenFirst ? 0 : records.Count, Read(box[0], ProductRules.FaceActiveFlag | 0xE0u));
        int first = hiddenFirst ? 1 : 0;
        GeometryData Build(List<GRepFace> faces, int start) => ElementBuilder.BuildGeometryData(new GRepData
        {
            BoundingBox = [0, 0, 0, 1, 1, 1],
            Faces = faces,
            Solids = [new GRepSolid { IsClosed = true, FaceIndices = Enumerable.Range(start, 6).ToList() }],
        })!;

        var element = Build(box.Select(face => Read(face)).ToList(), 0);
        var symbol = Build(records, first);
        ElementBuilder.AppendPlacedGeometry(element,
            ElementBuilder.TransformGeometry(symbol, [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0])!);
        ElementBuilder.DeduplicateExactFaces(element);

        var (volume, plusX, minusX) = MeasureFaces(element.Faces);
        Assert.Equal(2, plusX);
        Assert.Equal(2, minusX);
        Assert.Equal(2.0, volume, 9);
        Assert.Equal([6, 6], element.BrepSolids!.Select(solid => solid.FaceIndices.Count));
    }

    // The reader takes the Geometry node of a face apart from the solids it builds from the edges, so two touching solids can be of
    // one node. Repeats of both caps follow the boxes.
    [Theory]
    [InlineData(1, "two solids", 12)]
    [InlineData(0, "two solids", 12)]
    [InlineData(1, "loose copy first", 12)]
    [InlineData(1, "hidden copy first", 12)]
    [InlineData(1, "one solid", 11)]
    [InlineData(1, "no solids", 11)]
    public void TouchingSolidsOfOneNodeEachKeepTheirCap(int node, string kind, int kept)
    {
        var boxes = UnitBox(0).Concat(UnitBox(1)).ToList();
        var faces = boxes.Select(face => (face.Ring, face.Normal, Hidden: false)).ToList();
        faces.Add((boxes[1].Ring, boxes[1].Normal, false));
        faces.Add((boxes[6].Ring, boxes[6].Normal, false));
        int first = kind is "loose copy first" or "hidden copy first" ? 1 : 0;
        if (kind == "loose copy first") faces.Insert(0, (boxes[1].Ring, boxes[1].Normal, false));
        if (kind == "hidden copy first") faces.Insert(0, (boxes[6].Ring, boxes[6].Normal, true));
        List<int> left = Enumerable.Range(first, 6).ToList(), right = Enumerable.Range(first + 6, 6).ToList();
        if (kind == "hidden copy first") right.Add(0);
        List<List<int>> solids = kind switch { "no solids" => [], "one solid" => [[.. left, .. right]], _ => [left, right] };

        var placed = new GeometryData
        {
            Faces = [.. faces.Select(face => new GeoFace([0, 0, 0], face.Normal)
            {
                OuterVertices = face.Ring, GeometryNode = node, PlacedFromHidden = face.Hidden,
            })],
            BrepSolids = [.. solids.Select(solid => new GeoBrepSolid { IsClosed = true, FaceIndices = [.. solid] })],
        };
        ElementBuilder.DeduplicateExactFaces(placed);
        var read = ElementBuilder.BuildGeometryData(new GRepData
        {
            BoundingBox = [0, 0, 0, 2, 1, 1],
            Faces = [.. faces.Select(face => new GRepFace
            {
                XVector = face.Normal, Vertices = face.Ring, GeometryNode = node,
                GInfoFlags = face.Hidden ? ProductRules.FaceActiveFlag | 0xE0u : null,
            })],
            Solids = [.. solids.Select(solid => new GRepSolid { IsClosed = true, FaceIndices = solid })],
        })!;

        foreach (var geometry in new[] { placed, read })
        {
            Assert.Equal(kept, geometry.Faces.Count);
            if (kept != 12) continue;
            var (volume, plusX, minusX) = MeasureFaces(geometry.Faces);
            Assert.Equal(2, plusX);
            Assert.Equal(2, minusX);
            Assert.Equal(2.0, volume, 9);
        }
    }

    // A same-facing control exercises ordinary deduplication with the same shell membership.
    [Theory]
    [InlineData(false, "curved")]
    [InlineData(true, "curved")]
    [InlineData(false, "same solid")]
    [InlineData(true, "same solid")]
    [InlineData(false, "different node")]
    [InlineData(true, "different node")]
    public void ALateRepeatDoesNotTrackUnrelatedShellFaces(bool placed, string kind)
    {
        const int boxes = 1_000;
        var faces = Enumerable.Range(0, boxes).SelectMany(box => UnitBox(2 * box)).ToList();
        var cap = faces[^6];
        // An earlier duplicate makes the late candidate's kept index differ from its source index.
        faces.Insert(1, faces[0]);
        var control = Prepare(opposite: false);
        var repeat = Prepare(opposite: true);

        Run(Prepare(opposite: false));
        Run(Prepare(opposite: true));
        long ordinary = Measure(control, boxes * 6);
        long opposed = Measure(repeat, boxes * 6 + (kind == "different node" ? 1 : 0));
        Assert.True(opposed <= ordinary + 128_000, $"Late opposed repeat: {opposed:N0} bytes; same-facing control: {ordinary:N0} bytes.");

        (GRepData? Block, GeometryData? Placed) Prepare(bool opposite)
        {
            var normal = opposite ? new double[] { 1, 0, 0 } : cap.Normal;
            int node = kind == "different node" ? 2 : 1;
            bool curved = kind == "curved";
            List<int> Indices(int box) => box switch
            {
                0 => Enumerable.Range(0, 7).ToList(),
                boxes - 1 => [.. Enumerable.Range(6 * box + 1, 6), faces.Count],
                _ => Enumerable.Range(6 * box + 1, 6).ToList(),
            };
            if (placed)
                return (null, new GeometryData
                {
                    Faces = [.. faces.Select(face => new GeoFace([0, 0, 0], face.Normal) { OuterVertices = face.Ring, GeometryNode = 1 }),
                        new GeoFace([0, 0, 0], normal) { OuterVertices = cap.Ring, GeometryNode = node, CurvedSurface = curved }],
                    BrepSolids = [.. Enumerable.Range(0, boxes).Select(box => new GeoBrepSolid { IsClosed = true, FaceIndices = [.. Indices(box)] })],
                });
            return (new GRepData
            {
                BoundingBox = [0, 0, 0, 2 * boxes, 1, 1],
                Faces = [.. faces.Select(face => new GRepFace { XVector = face.Normal, Vertices = face.Ring, GeometryNode = 1 }),
                    new GRepFace { XVector = normal, Vertices = cap.Ring, GeometryNode = node, CurvedSurface = curved }],
                Solids = [.. Enumerable.Range(0, boxes).Select(box => new GRepSolid { IsClosed = true, FaceIndices = Indices(box) })],
            }, null);
        }

        static GeometryData Run((GRepData? Block, GeometryData? Placed) input)
        {
            if (input.Block != null) return ElementBuilder.BuildGeometryData(input.Block)!;
            ElementBuilder.DeduplicateExactFaces(input.Placed!);
            return input.Placed!;
        }

        static long Measure((GRepData? Block, GeometryData? Placed) input, int expectedFaces)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var result = Run(input);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(expectedFaces, result.Faces.Count);
            Assert.Equal(boxes, result.BrepSolids!.Count);
            return bytes;
        }
    }

    // The faces of the unit box from x0 along X, the caps on the planes x0 and x0 + 1 first.
    private static List<(List<double[]> Ring, double[] Normal)> UnitBox(double x0)
    {
        double x1 = x0 + 1;
        return
        [
            ([[x0, 0, 0], [x0, 1, 0], [x0, 1, 1], [x0, 0, 1]], [-1, 0, 0]),
            ([[x1, 0, 0], [x1, 1, 0], [x1, 1, 1], [x1, 0, 1]], [1, 0, 0]),
            ([[x0, 0, 0], [x1, 0, 0], [x1, 1, 0], [x0, 1, 0]], [0, 0, -1]),
            ([[x0, 0, 1], [x1, 0, 1], [x1, 1, 1], [x0, 1, 1]], [0, 0, 1]),
            ([[x0, 0, 0], [x1, 0, 0], [x1, 0, 1], [x0, 0, 1]], [0, -1, 0]),
            ([[x0, 1, 0], [x1, 1, 0], [x1, 1, 1], [x0, 1, 1]], [0, 1, 0]),
        ];
    }

    // A curved patch keeps its flag through placement, so two coincident patches that look opposite ways still merge as before.
    [Fact]
    public void ACurvedPatchStaysCurvedThroughPlacement()
    {
        static GeoFace Patch(int node, double[] normal) => new([0, 0, 0], normal)
        {
            OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], GeometryNode = node, CurvedSurface = true,
        };
        var symbol = new GeometryData { Faces = [Patch(1, [0, 0, 1]), Patch(2, [0, 0, -1])] };
        var placed = ElementBuilder.TransformGeometry(symbol, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0])!;
        var target = new GeometryData();
        ElementBuilder.AppendPlacedGeometry(target, placed);
        Assert.All(target.Faces, face => Assert.True(face.CurvedSurface));
        ElementBuilder.DeduplicateExactFaces(target);

        Assert.Single(target.Faces);
        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate(target.Faces, _ => 0);
        Assert.Equal(0, failed);
        Assert.Equal(2, meshes.Sum(mesh => mesh.Indices.Length / 3));
    }

    // The signed volume of the triangles, and how many triangles of the plane x = 1 face +X and -X.
    private static (double Volume, int PlusX, int MinusX) MeasureFaces(IReadOnlyList<GeoFace> faces)
    {
        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate(faces, _ => 0);
        Assert.Equal(0, failed);
        double volume = 0;
        int plusX = 0, minusX = 0;
        foreach (var mesh in meshes)
        {
            double[] At(int vertex) => [mesh.Positions[3 * vertex], mesh.Positions[3 * vertex + 1], mesh.Positions[3 * vertex + 2]];
            for (int t = 0; t < mesh.Indices.Length; t += 3)
            {
                int a = mesh.Indices[t], b = mesh.Indices[t + 1], c = mesh.Indices[t + 2];
                var pa = At(a);
                var pb = At(b);
                var pc = At(c);
                volume += (pa[0] * (pb[1] * pc[2] - pb[2] * pc[1]) + pa[1] * (pb[2] * pc[0] - pb[0] * pc[2])
                    + pa[2] * (pb[0] * pc[1] - pb[1] * pc[0])) / 6;
                if (pa[0] != 1 || pb[0] != 1 || pc[0] != 1) continue;
                double nx = mesh.Normals[3 * a];
                if (nx > 0) plusX++;
                else if (nx < 0) minusX++;
            }
        }
        return (volume, plusX, minusX);
    }

    // A curtain wall keeps an unfilled box where its body was, which no view draws.
    [Theory]
    [InlineData(0x000880E4u)]
    [InlineData(0x00088004u)]
    public void AnUnfilledCopyDoesNotTakeThePlaceOfARetiredFace(uint copyFlags)
    {
        List<double[]> outline = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        GRepFace Face(uint flags) => new() { XVector = [0, 0, 1], Vertices = outline, GInfoFlags = flags };
        var grep = new GRepData { BoundingBox = [0, 0, 0, 1, 1, 0], Faces = [Face(0x00008204), Face(copyFlags)] };

        var face = Assert.Single(ElementBuilder.BuildGeometryData(grep)!.Faces);

        Assert.True(face.Retired);
    }

    // The drawn face of the two is kept, whichever comes first.
    [Theory]
    [InlineData(0x000882E4, 0x00088204)]
    [InlineData(0x00088204, 0x000882E4)]
    public void AHiddenFaceDoesNotTakeThePlaceOfTheDrawnFaceWithItsOutline(uint first, uint second)
    {
        List<double[]> outline = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        GRepFace Face(uint flags) => new() { XVector = [0, 0, 1], Vertices = outline, GInfoFlags = flags };
        var grep = new GRepData { BoundingBox = [0, 0, 0, 1, 1, 0], Faces = [Face(first), Face(second)] };

        var face = Assert.Single(ElementBuilder.BuildGeometryData(grep)!.Faces);

        Assert.Equal(first, face.GInfoFlags);
        Assert.Equal(0x00088204u, face.DisplayFace.GInfoFlags);
    }

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, -3)]
    public void DeduplicateExactFaces_KeepsTheDrawnFaceOfAPlacedPair(bool firstHidden, bool secondHidden, int secondNode)
    {
        static GeoFace Placed(bool hidden, int node) => new()
        {
            OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], PlacedFromHidden = hidden, GeometryNode = node,
        };
        var geometry = new GeometryData { Faces = [Placed(firstHidden, 0), Placed(secondHidden, secondNode)] };

        ElementBuilder.DeduplicateExactFaces(geometry);

        var face = Assert.Single(geometry.Faces);
        // A drawn face of a node Revit does not take is left out with its node, so it does not stand for the pair.
        Assert.Equal(firstHidden, face.EarlierState);
        Assert.Equal(secondNode < 0, face.DisplayFace.EarlierState);
    }

    // A placed symbol repeats the uncut faces of a cut solid without flags. It may draw a face the visibility bits hide,
    // never one the cut retired, also when that face was placed, clipped or archived on the way.
    [Theory]
    [InlineData(0x00008204u, "direct", false)]
    [InlineData(0x00008204u, "placed", false)]
    [InlineData(0x00008204u, "clipped", false)]
    [InlineData(0x00008204u, "archived", false)]
    [InlineData(0x000082E4u, "placed", false)]
    [InlineData(0x000882E4u, "direct", true)]
    [InlineData(0x000882E4u, "placed", true)]
    [InlineData(0x000882E4u, "clipped", true)]
    [InlineData(0x000882E4u, "archived", true)]
    public void DeduplicateExactFaces_DrawsACopyOfAHiddenFaceButNotOfARetiredOne(uint flags, string step, bool drawn)
    {
        var source = new GeometryData
        {
            Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], GInfoFlags = flags, GeometryNode = 1 }],
        };
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var own = step == "direct" ? source
            : step == "clipped" ? ElementBuilder.ClipGeometryToBounds(source, [-5, -5, -5, 0.5, 5, 5])!
            : ElementBuilder.TransformGeometry(source, identity)!;
        using var scratch = new MemoryStream();
        if (step == "archived")
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(new Element { Geometry = own });
        var face = Assert.Single(own.ReadFaces);
        var copy = new GeoFace { OuterVertices = face.OuterVertices, GeometryNode = 2 };
        var geometry = new GeometryData { Faces = [face, copy] };

        ElementBuilder.DeduplicateExactFaces(geometry);

        Assert.Equal(drawn, !Assert.Single(geometry.Faces).DisplayFace.EarlierState);
    }

    [Theory]
    [InlineData(0x00008204, true)]
    [InlineData(0x000882E4, true)]
    [InlineData(0x00088204, false)]
    public void ACutOrPlacedCopyOfAFaceThatIsNotDrawnIsNotDrawnEither(uint flags, bool undrawn)
    {
        var source = new GeometryData
        {
            Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], GInfoFlags = flags }],
        };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [-5, -5, -5, 5, 5, 5])!;
        var placed = ElementBuilder.TransformGeometry(source, [1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 0, 0])!;

        Assert.Equal(undrawn, Assert.Single(clipped.Faces).EarlierState);
        Assert.Equal(undrawn, Assert.Single(placed.Faces).EarlierState);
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
    public void ClipGeometryToBounds_KeepsRingOrderWhenOnlyTheLastPlaneCuts()
    {
        double[] a = [0, 0, 0], b = [1, 0, 0], c = [1, 0, 2], d = [0, 0, 2];
        var source = new GeometryData { Faces = [new GeoFace { OuterVertices = [a, a, b, c, d, a] }] };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, -1, 0, 1, 1, 1], out bool changed);

        Assert.True(changed);
        var polygon = Assert.Single(clipped!.Faces).OuterVertices!;
        Assert.Equal([[0, 0, 1], a, b, [1, 0, 1]], polygon);
        Assert.NotSame(a, polygon[1]);
        Assert.Equal([a, a, b, c, d, a], source.Faces[0].OuterVertices);
    }

    [Fact]
    public void ClipGeometryToBounds_KeepsSourceWhenAHoleCrossesAPlane()
    {
        var face = new GeoFace
        {
            OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]],
            InnerVertices = [[[0.25, 0.25, 0], [1.1, 0.5, 0], [0.25, 0.75, 0]]],
        };
        var source = new GeometryData { Faces = [face] };

        var clipped = ElementBuilder.ClipGeometryToBounds(source, [0, 0, -1, 1, 1, 1], out bool changed);

        Assert.Same(source, clipped);
        Assert.False(changed);
    }

    [Fact]
    public void ClipGeometryToBounds_RemapsFacesAndDropsMeasuresOfCutNodes()
    {
        static GeoFace Triangle(double x, int node) => new()
        {
            GeometryNode = node,
            OuterVertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]],
        };
        var source = new GeometryData
        {
            Faces = [Triangle(-3, 1), Triangle(0, 2), Triangle(0, 2), Triangle(0, 2), Triangle(0.5, 1)],
            BrepSolids = [new() { IsClosed = true, FaceIndices = [-1, 0, 1, 2, 3, 4, 4, 5] }],
            NodeMeasures = [new(1, 1, 1), new(2, 2, 2)],
        };

        var result = Assert.IsType<GeometryData>(
            ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 1], out bool changed));

        Assert.True(changed);
        var solid = Assert.Single(result.BrepSolids!);
        Assert.Equal([0, 1, 2, 3], solid.FaceIndices);
        Assert.False(solid.IsClosed);
        Assert.Equal(2, Assert.Single(result.NodeMeasures!).Node);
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
        Assert.Equal([0.5, 0, 0, 1, 1, 1], clipped.BoundingBox!);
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

    [Theory]
    [InlineData(14, 5, true)]
    [InlineData(12.5, 5, false)]
    [InlineData(9.5, 4, false)]
    public void PlacedSymbolWithinOccurrenceBounds_KeepsOnlyTheValidTopology(
        double maxX, int faceCount, bool closed)
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var state = new ParsingState { SymbolPlacementGeometry = new(ReferenceEqualityComparer.Instance) };
        var block = MeasuredTriangleAt(0, volume: 7);
        for (int index = 1; index < 5; index++)
            block.Faces.Add(TriangleAt(index * 3).Faces[0] with { GeometryNode = 1 });
        block.Solids = [new GRepSolid { IsClosed = true, FaceIndices = [4, 3, 2, 1, 0, 4, -1, 99] }];
        state.GrepBlocks[1] = block;
        state.GrepBlocks[2] = new GRepData
        {
            BoundingBox = [0, 0, 0, maxX, 1, 1],
            Instances = [new GRepInstance { SymbolElemId = 1, Transform = identity }],
        };

        var info = new RevitFileInfo();
        ElementBuilder.BuildBlockOnlyElement(2, state, info);

        var geometry = Assert.Single(info.Elements).Geometry!;
        var solid = Assert.Single(geometry.BrepSolids!);
        Assert.Equal(faceCount, geometry.Faces.Count);
        Assert.Equal(closed, solid.IsClosed);
        Assert.Equal(Enumerable.Range(0, faceCount).Reverse(), solid.FaceIndices);
        Assert.Equal(!closed, geometry.PlacedSymbolClipped);
        if (closed)
            Assert.Equal(7, Assert.Single(geometry.NodeMeasures!).Volume);
        else
            Assert.Null(geometry.NodeMeasures);
        Assert.Equal([4, 3, 2, 1, 0, 4, -1, 99], Assert.Single(block.Solids).FaceIndices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScratchPlacementsKeepSharedCornersInsideTheirOwnTransform(bool share)
    {
        double[] a = [1, 2], b = [-0.0, 0, 0], other = [0, 0, 0];
        var local = new GeometryData
        {
            Faces =
            [
                new() { OuterVertices = [a, b, [0, 1, 0]] },
                new() { OuterVertices = [a, b] },
                new() { OuterVertices = [[double.NaN, 0, 0], a, b] },
                new() { OuterVertices = [other, a, b] },
            ],
        };
        var state = new ParsingState
        {
            ShareEqualVertices = share,
            ScratchSymbolPlacementGeometry = _ => local,
            ScratchPlacementCorners = share ? new() : null,
        };
        state.GrepBlocks[1] = TriangleAt(0);

        GeometryData Place(double x) => Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(
            1, [1, 0, 0, 0, 1, 0, 0, 0, 1, x, 3, 4], state, []));
        var first = Place(0);
        var second = Place(10);
        var third = Place(20);
        Assert.Equal(2, second.Faces.Count);
        var left = second.Faces[0].OuterVertices!;
        var right = second.Faces[1].OuterVertices!;
        Assert.Equal([11, 5, 4], right[1]);
        Assert.Equal([10, 3, 4], right[2]);
        Assert.Equal(share, ReferenceEquals(left[0], right[1]));
        Assert.Equal(share, ReferenceEquals(left[1], right[2]));
        Assert.NotSame(right[0], right[2]);
        Assert.NotSame(left[0], second.Faces[0].Origin);
        left[0][0] = 100;
        Assert.Equal(1, a[0]);
        Assert.Equal(1, first.Faces[0].OuterVertices![0][0]);
        Assert.Equal(21, third.Faces[0].OuterVertices![0][0]);
    }

    [Fact]
    public void ScratchPlacementIndexSkipsDistinctAndOversizedRings()
    {
        var cache = new ElementBuilder.PlacementCornerCache();
        var unique = new GeometryData
        {
            Faces =
            [
                new() { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]] },
                new() { OuterVertices = [[0, 0, 0], [1, 1, 0], [0, 1, 0]] },
            ],
        };
        Assert.Null(cache.Get(unique));
        Assert.Null(cache.Get(unique));

        var oversized = new GeometryData
        {
            Faces =
            [
                new() { OuterVertices = Enumerable.Repeat(new double[3],
                    PartitionChunks.Backing.CacheLimit / (sizeof(int) + IntPtr.Size) + 1).ToList() },
                new(),
            ],
        };
        Assert.Null(cache.Get(oversized));
        Assert.Null(cache.Get(oversized));
    }

    [Fact]
    public void ScratchPlacementIndexSkipsOneRepeatedCornerAmongDistinctOnes()
    {
        double[] same = [0, 0, 0];
        var local = new GeometryData
        {
            Faces =
            [
                new() { OuterVertices = [same, [1, 0, 0], [1, 1, 0]] },
                new() { OuterVertices = [same, [-1, 0, 0], [-1, 1, 0]] },
            ],
        };
        var cache = new ElementBuilder.PlacementCornerCache();
        Assert.Null(cache.Get(local));
        Assert.Null(cache.Get(local));
    }

    [Fact]
    public void ConcurrentCornerIndexesKeepSeparateKeysAndDenseSlots()
    {
        var cache = new ElementBuilder.PlacementCornerCache();
        double[] a = [0, 0, 0], b = [1, 1, 1], c = [2, 2, 2];
        Parallel.For(0, 128, i =>
        {
            var local = new GeometryData
            {
                Faces =
                [
                    new() { OuterVertices = [a, b, c] },
                    new() { OuterVertices = [c, b, a] },
                    new() { OuterVertices = [a, c, b] },
                ],
            };
            Assert.Null(cache.Get(local));
            var index = Assert.IsType<ElementBuilder.PlacementCornerCache.Index>(cache.Get(local));
            Assert.Equal(3, index.Count);
            Assert.Equal([0, 1, 2, 2, 1, 0, 0, 2, 1], index.Slots);
            Assert.Same(index, cache.Get(local));
        });
    }

    [Fact]
    public void ScratchPlacementCacheReusesEachRepresentationWithoutChangingPlacedFaces()
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var fine = TriangleAt(0);
        var coarse = TriangleAt(10);
        fine.Coarse = coarse;
        var cache = ElementBuilder.CacheScratchSymbolGeometry(false);
        var state = new ParsingState { ScratchSymbolPlacementGeometry = cache };
        state.GrepBlocks[1] = fine;

        var local = Assert.IsType<GeometryData>(cache(fine));
        Assert.Same(local, cache(fine));
        Assert.NotSame(local, cache(coarse));
        Assert.Equal(10, Assert.Single(cache(coarse)!.Faces).OuterVertices![0][0]);
        var placed = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, []));
        Assert.Single(placed.Faces).OuterVertices![0][0] = 100;
        Assert.Equal(0, Assert.Single(local.Faces).OuterVertices![0][0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlacedFacesCanKeepOriginalBytesOrDecodedGeometryWhenTheEncodedBodyDoesNotFit(bool keepSourceBytes)
    {
        var bytes = Convert.FromBase64String(WallFaceLoopTests.Fixture);
        uint size = BitConverter.ToUInt32(bytes, 8);
        var original = Assert.IsType<GRepData>(GRepParserV2.Parse(bytes, 0, size));
        GRepBlockStore held;
        using (var scratch = new PlacementReadStream())
        {
            var backing = new PartitionChunks.Backing(scratch);
            var blocks = new GRepBlockStore(new GeometryReplayArchive(backing));
            // A slice bypasses the whole-chunk cache, so reading after disposal requires a detached copy.
            var chunk = backing.Add([0, .. bytes, 0]);
            var stored = new PartitionChunks.Block(backing, chunk, 1, bytes.Length);
            blocks.Set(1, original, stored, size, encoded: new byte[4 * 1024 * 1024 + 1]);
            blocks.MergeInstances(1, [new GRepInstance { SymbolElemId = 2 }]);
            Assert.True(GRepBlockStore.Kept.TryGet(blocks, 1, keepSourceBytes, out var kept));
            Assert.Equal(keepSourceBytes, scratch.BytesRead == 0);
            Assert.Equal(2, Assert.Single(kept.Instances).SymbolElemId);
            held = GRepBlockStore.Kept.Hold([new(1, kept)]);
            Assert.True(scratch.BytesRead > 0);
        }

        var restored = held[1];
        Assert.NotEmpty(restored.Faces);
        Assert.Equal(original.Faces.Count, restored.Faces.Count);
        Assert.Equal(original.BoundingBox, restored.BoundingBox);
        Assert.Equal(2, Assert.Single(restored.Instances).SymbolElemId);
        Assert.Equal(2, restored.SymbolElemId);
    }

    [Fact]
    public void UndrawnFaceSelectionUsesArchivedPlacementsWithoutRestoringTheirGeometry()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        var state = new ParsingState { GrepBlocks = blocks, ElemTable = new() { [1] = 0, [2] = 0 } };
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var stored = new PartitionChunks.Block([], 0, 0, null);
        blocks.Set(1, new GRepData { SymbolElemId = 3, InstanceTransform = identity }, stored);
        blocks.Set(2, TriangleAt(1), stored);
        blocks.MergeInstances(2, [new GRepInstance { SymbolElemId = 4, Transform = identity }]);
        blocks.Set(6, TriangleAt(6), stored);
        Assert.Empty(ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true).Blocks);

        var bytes = Convert.FromBase64String(WallFaceLoopTests.Fixture);
        uint size = BitConverter.ToUInt32(bytes, 8);
        for (uint id = 3; id <= 5; id++)
            blocks[id] = GRepParserV2.Parse(bytes, 0, size, keepSource: true)!;

        var chosen = ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact: true, bytesPerFace: int.MaxValue);

        Assert.Equal(new uint[] { 5 }, chosen.Blocks.Keys);
        Assert.All(blocks.ResidentBlocks(), pair => Assert.Null(pair.Value.Source));
        Assert.Equal(new HashSet<int> { 4 }, ElementBuilder.SymbolsReadByPlacements(state));
        Assert.Equal(0, scratch.BytesRead);
        Assert.Single(blocks[6].Faces);
        Assert.True(scratch.BytesRead > 0);
    }

    [Fact]
    public void ScratchPlacementOfFaceFreeSymbolUsesRetainedLinksAndStillReadsOtherDetail()
    {
        using var scratch = new PlacementReadStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var blocks = new GRepBlockStore(archive);
        var state = new ParsingState { GrepBlocks = blocks };
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        double[] translated = [1, 0, 0, 0, 1, 0, 0, 0, 1, 3, 0, 0];
        blocks.Set(1, new GRepData { Coarse = TriangleAt(20) }, new PartitionChunks.Block([], 0, 0, null));
        blocks[2] = TriangleAt(4);
        blocks.MergeInstances(1, [new GRepInstance { SymbolElemId = 2, Transform = translated }]);

        var fine = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, []));
        Assert.Equal(7, Assert.Single(fine.Faces).OuterVertices![0][0]);
        Assert.Equal(0, scratch.BytesRead);

        var coarse = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(
            1, identity, state, [], detail: ElementBuilder.GeometryDetail.Coarse));
        Assert.Equal(20, Assert.Single(coarse.Faces).OuterVertices![0][0]);
        Assert.True(scratch.BytesRead > 0);
    }

    [Fact]
    public void NarrowSceneGroupsPlacementsAndKeepsTheOriginalElementSlots()
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var blocks = new GRepBlockStore(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true));
        var state = new ParsingState
        {
            GrepBlocks = blocks, ReadSourceSceneGeometry = true, KeepExportProvenance = false,
            ScratchSymbolPlacementGeometry = ElementBuilder.CacheScratchSymbolGeometry(false),
        };
        var stored = new PartitionChunks.Block([], 0, 0, null);
        blocks.Set(4, TriangleAt(2), stored);
        blocks.Set(5, TriangleAt(3), stored);
        blocks.BeginFinePlacementCache(_ => throw new InvalidOperationException("The group already has local faces."));
        blocks[1] = Placement(5, 10);
        blocks[2] = Placement(4, 20);
        blocks[3] = Placement(5, 30);
        var store = new GeometryFaceStore(backing);
        List<int> archived = [];
        var elements = RvtFileReader.BuildSourceSceneTable(
            [new(1, 0), new(2, 0), new(3, 0), new(4, 0), new(5, 0)], state, null, element =>
            {
                archived.Add(element.Id);
                store.Archive(element);
            });

        Assert.Equal([4, 2, 5, 1, 3], archived);
        Assert.Equal([1, 2, 3, 4, 5], elements.Select(element => element.Id));
        Assert.Equal([13d, 22d, 33d, 2d, 3d],
            elements.Select(element => Assert.Single(element.Geometry!.ReadFaces).OuterVertices![0][0]));
    }

    [Fact]
    public void RecordsInTheStorageOfTheSceneAreHeldWithoutACopy()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch),
            sceneMeshFactsOnly: true, outlivesRead: true));
        blocks.Set(1, TriangleAt(2), new PartitionChunks.Block([], 0, 0, null));
        Assert.True(GRepBlockStore.Kept.TryGet(blocks, 1, keepSourceBytes: true, out var kept));

        var held = GRepBlockStore.Kept.Hold([new(1, kept)]);

        Assert.Equal(0, scratch.BytesRead);
        Assert.Equal(2d, Assert.Single(held[1].Faces).Vertices[0][0]);
        Assert.True(scratch.BytesRead > 0);
    }

    [Fact]
    public void NarrowSceneReusesLocalFacesForDeferredAndClippedPlacements()
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var blocks = new GRepBlockStore(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true));
        var state = new ParsingState
        {
            GrepBlocks = blocks, ReadSourceSceneGeometry = true, KeepExportProvenance = false,
            PlacedFaces = new(), ScratchPlacementCorners = new(),
        };
        var stored = new PartitionChunks.Block([], 0, 0, null);
        var symbol = MeasuredTriangleAt(2, volume: 5);
        symbol.IsOpenSurface = true;
        symbol.Faces.Add(TriangleAt(4).Faces[0]);
        symbol.Faces.Add(TriangleAt(6).Faces[0]);
        blocks.Set(3, symbol, stored);
        blocks.Set(1, Placement(3, -2), stored);
        var clipped = Placement(3, 10);
        clipped.BoundingBox = [12, 0, 0, 12.5, 1, 1];
        blocks.Set(2, clipped, stored);
        blocks.BeginFinePlacementCache(_ => throw new InvalidOperationException("The group already has local faces."));
        var store = new GeometryFaceStore(backing);
        var elements = RvtFileReader.BuildSourceSceneTable(
            [new(1, 0), new(2, 0), new(3, 0)], state, null, store.Archive);

        var whole = elements[0].Geometry!;
        Assert.Equal(3, whole.FacesOnDemand!.Count);
        Assert.Equal(5, Assert.Single(whole.NodeMeasures!).Volume);
        Assert.True(elements[1].Geometry!.PlacedSymbolClipped);
        Assert.Equal(12.5, Assert.Single(elements[1].Geometry!.ReadFaces).OuterVertices!.Max(p => p[0]));
        state.PlacedFaces.Detach(state);
        state.ReleaseDecodedGeometry();
        Assert.Equal([0d, 2d, 4d], whole.Faces.Select(face => face.OuterVertices![0][0]));
    }

    [Fact]
    public void NarrowSceneDoesNotPlaceFacesAddedToTheSymbolByItsTransformRecord()
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var state = new ParsingState
        {
            GrepBlocks = new(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true)),
            ReadSourceSceneGeometry = true, KeepExportProvenance = false,
        };
        state.GrepBlocks[1] = Placement(2, 10);
        state.GrepBlocks[2] = TriangleAt(1);
        state.GrepBlocks[3] = TriangleAt(5);
        state.FamilyInstanceTransforms[2] = new FamilyInstanceData
        {
            SymbolId = 3, Trf = [1, 0, 0, 0, 1, 0, 0, 0, 1, 20, 0, 0],
        };
        var store = new GeometryFaceStore(backing);
        var elements = RvtFileReader.BuildSourceSceneTable(
            [new(1, 0), new(2, 0), new(3, 0)], state, null, store.Archive);

        Assert.Equal([1d, 25d], elements[1].Geometry!.ReadFaces.Select(face => face.OuterVertices![0][0]));
        Assert.Equal(11, Assert.Single(elements[0].Geometry!.ReadFaces).OuterVertices![0][0]);
    }

    [Fact]
    public void NarrowSceneKeepsMissingAndOutOfTableSymbolsOnTheNormalPath()
    {
        var state = new ParsingState { ReadSourceSceneGeometry = true, KeepExportProvenance = false };
        var blocks = state.GrepBlocks;
        blocks[1] = Placement(9, 10);
        blocks[2] = Placement(8, 20);
        blocks[3] = Placement(1, 30);
        blocks[4] = Placement(9, 40);
        blocks[4].Instances[0].Transform[0] = 2;
        blocks[9] = TriangleAt(2);
        List<int> archived = [];
        var elements = RvtFileReader.BuildSourceSceneTable(
            [new(1, 0), new(2, 0), new(3, 0), new(4, 0)], state, null, element => archived.Add(element.Id));

        Assert.Equal([1, 2, 3, 4], archived);
        Assert.Equal(12, Assert.Single(elements[0].Geometry!.Faces).OuterVertices![0][0]);
        Assert.True(elements[1].Geometry!.UnresolvedSymbol);
        Assert.Equal(42, Assert.Single(elements[2].Geometry!.Faces).OuterVertices![0][0]);
        Assert.Equal(44, Assert.Single(elements[3].Geometry!.Faces).OuterVertices![0][0]);
    }

    [Fact]
    public void WideScenePlacesFromOneLocalSymbolAndArchivesEachElementOnceInTableSlots()
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var blocks = new GRepBlockStore(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true));
        var state = new ParsingState
        {
            GrepBlocks = blocks, WideSchema = new FileSchema(new SchemaDocument()),
            ReadSourceSceneGeometry = true, KeepExportProvenance = false,
        };
        var stored = new PartitionChunks.Block([], 0, 0, null);
        var symbol = MeasuredTriangleAt(2, volume: 5);
        symbol.MeshNodes = [new GeometryNode(1, 0, [], 1) { SourceMeasures = (12, 5) }];
        blocks.Set(3, symbol, stored);
        blocks.BeginFinePlacementCache(_ => throw new InvalidOperationException("The symbol was decoded for placement again."));
        blocks[1] = Placement(3, -2);
        blocks[4] = Placement(3, 10);
        blocks[4].BoundingBox = [12, 0, 0, 12.5, 1, 1];
        blocks[5] = Placement(3, 20);
        blocks[5].BoundingBox = [0, 0, 0, 1, 1, 1];
        var store = new GeometryFaceStore(backing);
        List<int> archived = [];
        var result = RvtFileReader.BuildSourceSceneTable(
            [new(1, 0), new(2, 0), new(3, 0), new(4, 0), new(5, 0)], state, null, element =>
            {
                archived.Add(element.Id);
                store.Archive(element);
            });

        Assert.Equal([1, 2, 3, 4, 5], result.Select(e => e.Id));
        Assert.Equal(result.Select(e => e.Id), archived.Order());
        Assert.Null(result[1].Geometry);
        var first = result[0].Geometry!;
        Assert.Equal(3, Assert.Single(first.ExactMappedInstances!).SymbolId);
        Assert.Equal(1, first.MeshNodeCount);
        Assert.True(first.TryGetMeshNodeMeasures(1, [], out var measures));
        Assert.Equal((12d, 5d), measures);
        Assert.Equal(5, Assert.Single(first.NodeMeasures!).Volume);
        var face = Assert.Single(first.ReadFaces);
        Assert.Equal(0, face.OuterVertices![0][0]);
        Assert.Equal(42, face.NestedRenderStyleId);
        Assert.Equal(2, Assert.Single(result[2].Geometry!.ReadFaces).OuterVertices![0][0]);
        Assert.True(result[3].Geometry!.PlacedSymbolClipped);
        Assert.Equal(12.5, Assert.Single(result[3].Geometry!.ReadFaces).OuterVertices!.Max(p => p[0]));
        Assert.Empty(result[4].Geometry!.ReadFaces);
        Assert.Null(result[4].Geometry!.ExactMappedInstances);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void DirectScenePlacementsShareOnlyTheStoredSymbolPages(bool compact, bool export)
    {
        using var scratch = new PlacementReadStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact);
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()),
            ReadSourceSceneGeometry = true, KeepExportProvenance = export,
        };
        var source = MeasuredTriangleAt(0, volume: 5);
        source.IsOpenSurface = true;
        source.ViewFacingLines = [ProjectedLine(1)];
        source.Solids = [new GRepSolid { IsClosed = true, FaceIndices = [599, 2, 1, 0] }];
        source.Faces[0].Surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);
        source.Faces[0].SourceFace = 7;
        source.Faces[0].NodeOrder = 3;
        source.Faces[0].Vertices = [[0, 0, 0], [1, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 0]];
        for (int i = 1; i < 600; i++) source.Faces.Add(TriangleAt(i).Faces[0]);
        var loop = source.Faces[0].Vertices!;
        List<List<double[]>> loops = [loop];
        source.Faces[0] = source.Faces[0] with { FirstSourceLoop = loop, SourceLoops = loops };
        source.Faces[^1] = source.Faces[^1] with { FirstSourceLoop = loop, SourceLoops = loops };
        source.Faces[^1].GeometryNode = -2;
        foreach (var face in source.Faces) face.GInfoFlags = 0;
        // A hole outside the box prevents the whole instance being clipped,
        // including the first page which has no holes of its own.
        source.Faces[^1].InnerVertices = [[[599, 1, 0], [600, 1, 0], [600, 2, 0]]];
        var blocks = state.GrepBlocks;
        blocks[1] = Placement(3, 10);
        blocks[1].Instances[0].NodeOrder = 4;
        blocks[1].BoundingBox = [10, 0, 0, 610, 1, 0];
        blocks[2] = Placement(3, 20);
        blocks[2].BoundingBox = [20, 0, 0, 620, 2, 0];
        blocks[3] = source;
        long symbolBytes = 0;
        var elements = RvtFileReader.BuildSourceSceneTable([new(1, 0), new(2, 0), new(3, 0)], state, null, element =>
        {
            if (export) store.ArchiveForExport(element);
            else store.Archive(element);
            if (element.Id == 3) symbolBytes = scratch.Length;
        });

        Assert.True(symbolBytes > 64 * 1024);
        Assert.Equal(symbolBytes, scratch.Length);
        Assert.True(elements[2].Geometry!.HasOnlyUnfilledFaces);
        foreach (var element in elements.Take(2))
        {
            var body = element.Geometry!;
            Assert.Equal(600, body.BoundaryFaceCount);
            Assert.True(body.HasTakenFaceNode);
            Assert.True(body.HasUntakenFaceNode);
            Assert.False(body.HasOnlyUnfilledFaces);
            Assert.False(body.PlacedSymbolClipped);
            Assert.Equal(3, Assert.Single(body.ExactMappedInstances!).SymbolId);
            Assert.Equal(1, body.MeshNodeCount);
            Assert.Equal(5, Assert.Single(body.NodeMeasures!).Volume);
            var solid = Assert.Single(body.BrepSolids!);
            Assert.True(solid.IsClosed);
            Assert.Equal([599, 2, 1, 0], solid.FaceIndices);
            Assert.Equal(element.Id * 10 + 1, Assert.Single(body.ViewFacingLines!).Start[0]);
        }
        Assert.Equal(0, scratch.BytesRead);
        blocks[1].Instances[0].Transform[9] = -1;
        blocks[2].BoundingBox![3] = 20;
        var first = elements[0].Geometry!.ReadFaces;
        var second = elements[1].Geometry!.ReadFaces;
        Assert.Equal(600, first.Count);
        Assert.Equal(7, first[0].QuadratureArea);
        Assert.Equal(5, first[0].OuterVertices!.Count);
        Assert.Equal(3, second[0].OuterVertices!.Count);
        Assert.Equal(5, source.Faces[0].Vertices!.Count);
        Assert.True(scratch.BytesRead > 0);
        Assert.Equal(1, first[0].GeometryNode);
        Assert.Equal(-2, second[^1].GeometryNode);
        Assert.Null(first[0].GInfoFlags);
        Assert.Equal(7u, first[0].MeshMarker);
        Assert.Equal(GRepParserV2.NestOrderKey(4, 3), first[0].NodeOrder);
        var normal = source.Faces[0].Surface!.NormalAt([0, 1, 0]);
        Assert.NotNull(normal);
        Assert.Equal(normal, first[0].Surface!.NormalAt([10, 1, 0]));
        Assert.Null(second[0].QuadratureArea);
        Assert.Equal(20, second[0].OuterVertices![0][0]);
        Assert.Equal(10, first[0].OuterVertices![0][0]);
        Assert.Equal(610, first[^1].InnerVertices![0][2][0]);
        Assert.Equal(620, second[^1].InnerVertices![0][2][0]);
        elements[2].Geometry!.Faces[0].OuterVertices![0][0] = -5;
        elements[0].Geometry!.Faces[0].OuterVertices![0][0] = 99;
        Assert.Equal(20, second[0].OuterVertices![0][0]);
        Assert.Equal(Enumerable.Range(20, 600).Select(i => (double)i), second.Select(f => f.OuterVertices![0][0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => second[600]);
        Assert.Null(first[0].SourceLoops);
        if (export)
        {
            var symbol = elements[2].Geometry!.ReadFaces;
            Assert.Same(loops, symbol[0].SourceLoops);
            Assert.Same(loops, symbol[^1].SourceLoops);
            Assert.Same(loop, symbol[0].FirstSourceLoop);
            Assert.Same(loop, symbol[^1].FirstSourceLoop);
        }
    }

    [Fact]
    public void ArchivedPlacementRejectsUnexpectedClippingEvenWhenTheFaceCountMatches()
    {
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
        var local = ElementBuilder.BuildGeometryData(TriangleAt(0))!;
        store.Archive(new Element { Geometry = local });
        var body = ElementBuilder.BuildGeometryData(TriangleAt(1))!;
        var instance = Placement(3, 1).Instances[0];
        GeometryFaceStore.ArchivePlacement(body, local.ReadFaces, instance, [1, 0, 0, 1.5, 1, 1]);
        Assert.Throws<InvalidDataException>(() => body.ReadFaces[0]);
    }

    // A paint mark names a region by the number of its face: both ways a geometry is kept have to give the number back.
    [Theory]
    [InlineData(5)]
    [InlineData(null)]
    public void TheNumberOfASurfaceRegionIsKept(int? tag)
    {
        var source = TriangleAt(0);
        source.Faces[0].SurfaceRegions = [new(8, [[0, 0, 0], [1, 0, 0], [0, 1, 0]], []) { Tag = tag }];
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
            Assert.True(new BrowserGRepWire(writer: writer).TryWrite(source));
        Assert.Equal(tag, Assert.Single(new BrowserGRepWire(bytes.ToArray()).ReadRecord(0, (int)bytes.Length).Faces[0].SurfaceRegions!).Tag);

        using var scratch = new MemoryStream();
        var body = ElementBuilder.BuildGeometryData(source)!;
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(new Element { Geometry = body });
        Assert.Equal(tag, Assert.Single(body.ReadFaces[0].SurfaceRegions!).Tag);
    }

    [Fact]
    public void FacePagesOfTwoStoredBodiesReadBackWhenTheirReadsAlternate()
    {
        // The store keeps the bytes of the pages read last in buffers it reuses. Two bodies of more pages than it keeps, read in turn,
        // make every buffer hold one body's page and then the other's.
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
        const int count = 12_000;
        GeometryData Body(double offset)
        {
            var body = new GeometryData();
            for (int i = 0; i < count; i++)
                body.Faces.Add(new GeoFace { OuterVertices = [[offset + i, 0, 0], [offset + i + 1, 0, 0], [offset + i, 1, 0]] });
            return body;
        }
        var first = Body(0);
        var second = Body(100_000);
        store.Archive(new Element { Geometry = first });
        store.Archive(new Element { Geometry = second });
        // More than the sixteen pages of 64 KiB that the store keeps, for each body.
        Assert.True(scratch.Length > 2 * 16 * 64 * 1024 * 2L, $"{scratch.Length}");
        var firstFaces = first.ReadFaces;
        var secondFaces = second.ReadFaces;
        Assert.Equal(count, firstFaces.Count);
        Assert.Equal(count, secondFaces.Count);
        for (int i = 0; i < count; i += 97)
        {
            Assert.Equal(i, firstFaces[i].OuterVertices![0][0]);
            Assert.Equal(100_000 + count - 1 - i, secondFaces[count - 1 - i].OuterVertices![0][0]);
            Assert.Equal(count - 1 - i, firstFaces[count - 1 - i].OuterVertices![0][0]);
        }
        Assert.Equal(Enumerable.Range(0, count).Select(i => (double)i), firstFaces.Select(face => face.OuterVertices![0][0]));
        Assert.Equal(Enumerable.Range(0, count).Select(i => 100_000d + i), secondFaces.Select(face => face.OuterVertices![0][0]));
    }

    [Fact]
    public void OversizedSymbolPagesUseSeparateStorageForPlacements()
    {
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
        var local = new GeometryData();
        local.Faces.Add(new GeoFace
        {
            OuterVertices = Enumerable.Range(0, 6000).Select(i => new double[] { i, i % 2, 0 }).ToList(),
        });
        var instance = Placement(3, 1).Instances[0];
        var body = ElementBuilder.TransformGeometry(local, instance.Transform)!;
        store.Archive(new Element { Geometry = local });
        long symbolBytes = scratch.Length;
        GeometryFaceStore.ArchivePlacement(body, local.ReadFaces, instance, null);
        store.Archive(new Element { Geometry = body });
        Assert.True(scratch.Length > symbolBytes);
        Assert.Equal(6000, body.ReadFaces[0].OuterVertices![^1][0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchivedFacesKeepTheirFlagsTagAndEarlierStateOfAPlacedCopy(bool compact)
    {
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact);
        static GeoFace Triangle(double x) => new() { OuterVertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]] };
        var retired = Triangle(0);
        var live = Triangle(1);
        var placedCopy = Triangle(2);
        var plain = Triangle(3);
        live.GInfoFlags = 0x00008204u | ProductRules.FaceActiveFlag;
        live.GInfoTag = 17;
        retired.GInfoFlags = 0x00008204u & ~ProductRules.FaceActiveFlag;
        retired.GInfoTag = -3;
        // a copy placed from a retired face has no flags of its own
        placedCopy.GInfoFlags = null;
        placedCopy.PlacedFromRetired = true;
        placedCopy.GInfoTag = 5;
        var hiddenCopy = Triangle(4);
        hiddenCopy.PlacedFromHidden = true;
        var element = new Element { Geometry = new GeometryData { Faces = [retired, live, placedCopy, plain, hiddenCopy] } };

        store.Archive(element);
        var faces = element.Geometry!.ReadFaces;

        Assert.Equal(5, faces.Count);
        Assert.True(faces[4].HiddenByVisibility);
        Assert.False(faces[4].Retired);
        Assert.False(faces[2].HiddenByVisibility);
        Assert.True(faces[0].Retired);
        Assert.Equal(retired.GInfoFlags, faces[0].GInfoFlags);
        Assert.Equal(-3, faces[0].GInfoTag);
        Assert.False(faces[1].Retired);
        Assert.Equal(live.GInfoFlags, faces[1].GInfoFlags);
        Assert.Equal(17, faces[1].GInfoTag);
        Assert.Null(faces[2].GInfoFlags);
        Assert.True(faces[2].PlacedFromRetired);
        Assert.True(faces[2].EarlierState);
        Assert.Equal(5, faces[2].GInfoTag);
        Assert.False(faces[3].EarlierState);
        Assert.Null(faces[3].GInfoFlags);
        Assert.False(faces[3].PlacedFromRetired);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDrawnDuplicateKeepsItsOwnMaterialThroughArchivePlacementAndClipping(bool compact)
    {
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch), compact);
        var cap = new GRepFace
        {
            Vertices = [[0, 0, 0], [2, 0, 0], [2, 1, 0], [0, 1, 0]], XVector = [0, 0, 1],
            GeometryNode = 1, GInfoFlags = 0x000882E4u, RenderStyleId = 10,
        };
        var symbol = ElementBuilder.BuildGeometryData(new GRepData
        {
            Faces = [cap, cap with { GeometryNode = 2, GInfoFlags = 0x00088004u, RenderStyleId = 20 }],
        })!;
        store.Archive(new Element { Geometry = symbol });
        Assert.Equal(10, Assert.Single(symbol.ReadFaces).RenderStyleId);
        var placed = ElementBuilder.TransformGeometry(symbol, [1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 0, 0])!;
        var clipped = ElementBuilder.ClipGeometryToBounds(placed, [5.5, -1, -1, 6.5, 2, 1])!;
        var face = Assert.Single(clipped.Faces);
        Assert.True(face.EarlierState);
        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate(clipped.Faces, f => f.NestedRenderStyleId ?? 0);
        Assert.Equal(0, failed);
        var mesh = Assert.Single(meshes);
        Assert.Equal(20, mesh.MaterialId);
        Assert.Equal(new[] { 5.5, 6.5 }, mesh.Positions.Where((_, i) => i % 3 == 0).Distinct().Order());
    }

    [Fact]
    public void APlacementLosingADuplicateFaceStoresItsOwnPages()
    {
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()),
            ReadSourceSceneGeometry = true, KeepExportProvenance = false,
        };
        var symbol = TriangleAt(0);
        symbol.PreserveSourceFaceIdentity = true;
        symbol.Faces.Add(TriangleAt(0).Faces[0]);
        symbol.Faces.Add(TriangleAt(2).Faces[0]);
        state.GrepBlocks[1] = symbol;
        state.GrepBlocks[2] = Placement(1, 8);
        long symbolBytes = 0;
        var elements = RvtFileReader.BuildSourceSceneTable([new(1, 0), new(2, 0)], state, null, element =>
        {
            store.Archive(element);
            if (element.Id == 1) symbolBytes = scratch.Length;
        });

        Assert.True(scratch.Length > symbolBytes);
        Assert.Equal(3, elements[0].Geometry!.ReadFaces.Count);
        Assert.Equal([8d, 10d], elements[1].Geometry!.ReadFaces.Select(face => face.OuterVertices![0][0]));
    }

    [Fact]
    public void WideSceneUsesNormalExpansionForNestedMixedRescaledAndOutOfTableSymbols()
    {
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()),
            ReadSourceSceneGeometry = true, KeepExportProvenance = false,
        };
        var blocks = state.GrepBlocks;
        List<GRepData> expanded = [];
        state.ScratchSymbolPlacementGeometry = block =>
        {
            expanded.Add(block);
            return ElementBuilder.BuildGeometryData(block, false, includeEdgesAndInstances: false);
        };
        blocks[8] = TriangleAt(2);
        blocks[9] = TriangleAt(5);
        blocks[1] = Placement(8, 1);
        blocks[2] = Placement(1, 10);
        blocks[3] = Placement(8, 20);
        blocks[3].Faces.AddRange(TriangleAt(0).Faces);
        blocks[4] = Placement(8, 30);
        blocks[4].Instances[0].Transform[0] = 2;
        blocks[5] = Placement(9, 40);
        blocks[6] = Placement(10, 0);
        blocks[7] = Placement(8, 50);
        blocks[7].Instances.Add(Placement(9, 60).Instances[0]);
        var result = RvtFileReader.BuildSourceSceneTable(
            [new(1, 0), new(2, 0), new(3, 0), new(4, 0), new(5, 0), new(6, 0), new(7, 0), new(8, 0)],
            state, null, _ => { });

        static IEnumerable<double> Starts(Element element) => element.Geometry!.Faces.Select(f => f.OuterVertices![0][0]);
        Assert.Equal([3d], Starts(result[0]));
        Assert.Equal([13d], Starts(result[1]));
        Assert.Equal([0d, 22d], Starts(result[2]));
        Assert.Equal([34d], Starts(result[3]));
        Assert.Equal([45d], Starts(result[4]));
        Assert.True(result[5].Geometry!.UnresolvedSymbol);
        Assert.Equal([52d, 65d], Starts(result[6]));
        Assert.Equal([2d], Starts(result[7]));
        // The direct placement bypasses decoding. Nested, mixed, scaled and
        // multiple placements still resolve their own sources.
        Assert.Equal(4, expanded.Count(block => ReferenceEquals(block, blocks[8])));
        Assert.Equal(2, expanded.Count(block => ReferenceEquals(block, blocks[9])));
    }

    private static GRepData Placement(int symbol, double x) => new()
    {
        Instances = [new() { SymbolElemId = symbol, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, x, 0, 0] }],
    };

    [Fact]
    public void ArchivedFinePlacementCacheReusesLocalFacesAndKeepsLinksAndBoxRules()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        var state = new ParsingState { GrepBlocks = blocks };
        var source = TriangleAt(0);
        source.BoundingBox = [0, 0, 0, 1, 1, 1];
        source.Coarse = TriangleAt(10);
        blocks.Set(1, source, new PartitionChunks.Block([], 0, 0, null));
        blocks[2] = TriangleAt(4);
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        double[] scaled = [2, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0];
        int builds = 0;
        blocks.BeginFinePlacementCache(block =>
        {
            builds++;
            return ElementBuilder.BuildGeometryData(block);
        });

        var first = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, []));
        Assert.Equal(0, Assert.Single(first.Faces).OuterVertices![0][0]);
        first.Faces[0].OuterVertices![0][0] = 999;
        blocks.MergeInstances(1, [new GRepInstance { SymbolElemId = 2, Transform = identity }]);
        var repeated = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, []));
        Assert.Equal(new[] { 0.0, 4.0 }, repeated.Faces.Select(face => face.OuterVertices![0][0]));
        Assert.Equal(1, builds);

        var box = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, scaled, state, [], scaledComponentFaceBudget: 0));
        Assert.Equal(new double[] { 0, 0, 0, 2, 2, 2 }, box.BoundingBox);
        var coarse = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, [],
            detail: ElementBuilder.GeometryDetail.Coarse));
        Assert.Equal(10, Assert.Single(coarse.Faces).OuterVertices![0][0]);
        Assert.Equal(1, builds);

        blocks.Set(1, TriangleAt(30), new PartitionChunks.Block([], 0, 0, null));
        var replaced = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, []));
        Assert.Equal(30, Assert.Single(replaced.Faces).OuterVertices![0][0]);
        Assert.Equal(2, builds);
        blocks.EndFinePlacementCache();
        Assert.False(blocks.TryGetCachedFinePlacement(1, identity, 20_000, out _));
    }

    [Fact]
    public void LargeRescaledSymbolKeepsItsExactBoxStylesWithoutReplayingFaces()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        var state = new ParsingState { GrepBlocks = blocks };
        var source = TriangleAt(0);
        source.BoundingBox = [0, 0, 0, 1, 2, 3];
        var a = source.Faces[0];
        a.GeometryStyle = 12;
        var b = TriangleAt(1).Faces[0];
        b.RenderStyleId = 21;
        b.GeometryStyle = 23;
        int pairs = ElementBuilder.ScaledComponentFaceBudget / 2 + 1;
        source.Faces = [.. Enumerable.Repeat(a, pairs), .. Enumerable.Repeat(b, pairs)];
        blocks.Set(1, source, new PartitionChunks.Block([], 0, 0, null));
        blocks.BeginFinePlacementCache(block => ElementBuilder.BuildGeometryData(block));
        double[] scaled = [2, 0, 0, 0, 2, 0, 0, 0, 2, 1, 2, 3];

        for (int i = 0; i < 2; i++)
        {
            var placed = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, scaled, state, []));
            Assert.Equal(new double[] { 1, 2, 3, 3, 6, 9 }, placed.BoundingBox);
            Assert.Equal(6, placed.Faces.Count);
            Assert.All(placed.Faces, face =>
            {
                Assert.Equal(21, face.NestedRenderStyleId);
                Assert.Equal(12, face.GeometryStyle);
            });
        }
        Assert.Equal(0, scratch.BytesRead);

        // A different budget or a unit transform must still use the full geometry.
        Assert.True(blocks.TryGetCachedFinePlacement(1, scaled, source.FaceCount, out var full));
        Assert.Null(full.Box);
        Assert.NotNull(full.Local);
        Assert.True(scratch.BytesRead > 0);
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        Assert.True(blocks.TryGetCachedFinePlacement(1, identity, 0, out var unscaled));
        Assert.Null(unscaled.Box);
        Assert.NotNull(unscaled.Local);
        blocks.EndFinePlacementCache();
    }

    [Fact]
    public void OversizeUnarchivedSymbolStillPlacesItsBoxWithoutTheOriginalRecord()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        var state = new ParsingState { GrepBlocks = blocks };
        var source = TriangleAt(0);
        source.BoundingBox = [0, 0, 0, 1, 2, 3];
        source.RootBoundingBox = new double[530_000]; // Exceed the replay archive's per-record limit.
        source.Faces[0].GeometryStyle = 17;
        source.Faces = [.. Enumerable.Repeat(source.Faces[0], ElementBuilder.ScaledComponentFaceBudget + 1)];
        // With an empty source, a fallback to the original record would fail.
        blocks.Set(1, source, new PartitionChunks.Block([], 0, 0, null));
        Assert.Equal(0, scratch.Length);
        blocks.BeginFinePlacementCache(_ => throw new InvalidOperationException("Unexpected face conversion."));
        double[] scaled = [2, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0];
        for (int i = 0; i < 2; i++)
        {
            scaled[9] = i;
            var placed = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, scaled, state, []));
            Assert.Equal(new double[] { i, 0, 0, i + 2, 4, 6 }, placed.BoundingBox);
            Assert.Equal(6, placed.Faces.Count);
            Assert.All(placed.Faces, face =>
            {
                Assert.Equal(42, face.NestedRenderStyleId);
                Assert.Equal(17, face.GeometryStyle);
            });
        }
        blocks.EndFinePlacementCache();
    }

    [Fact]
    public void DeferredSceneHeaderDoesNotSupplyTheBoxStyles()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        var source = TriangleAt(0);
        source.BoundingBox = [0, 0, 0, 1, 1, 1];
        using var encoded = new MemoryStream();
        using var writer = new BinaryWriter(encoded);
        Assert.True(new BrowserGRepWire(writer: writer).TryWrite(source));
        blocks.Set(1, new GRepData(), new PartitionChunks.Block([], 0, 0, null),
            encoded: encoded.ToArray(), deferredSceneRank: GRepBlockStore.Rank.From(source));
        blocks.BeginFinePlacementCache(block => ElementBuilder.BuildGeometryData(block));
        double[] scaled = [2, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0];
        Assert.True(blocks.TryGetCachedFinePlacement(1, scaled, 0, out var placement));
        var box = Assert.IsType<GRepBlockStore.PlacementBox>(placement.Box);
        Assert.Equal(42, box.Material);
        Assert.Equal(-1, box.Style);
        Assert.Equal(source.BoundingBox, box.Bounds);
        Assert.True(scratch.BytesRead > 0);

        int firstRead = scratch.BytesRead;
        scaled[9] = 5;
        Assert.True(blocks.TryGetCachedFinePlacement(1, scaled, 0, out var repeated));
        Assert.Same(box, repeated.Box);
        Assert.Equal(firstRead, scratch.BytesRead);
        Assert.True(blocks.TryGetCachedFinePlacement(1, scaled, source.FaceCount, out var full));
        Assert.Null(full.Box);
        Assert.NotNull(full.Local);
        blocks.EndFinePlacementCache();
    }

    [Fact]
    public void LocalFacesThatExceedThePlacementCacheBudgetStillBuild()
    {
        using var scratch = new PlacementReadStream();
        var blocks = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        blocks.Set(1, TriangleAt(5), new PartitionChunks.Block([], 0, 0, null));
        int builds = 0;
        blocks.BeginFinePlacementCache(block =>
        {
            builds++;
            return ElementBuilder.BuildGeometryData(block);
        }, limit: 1);
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];

        Assert.True(blocks.TryGetCachedFinePlacement(1, identity, 20_000, out var first));
        Assert.True(blocks.TryGetCachedFinePlacement(1, identity, 20_000, out var second));
        Assert.Equal(5, Assert.Single(first.Local!.Faces).OuterVertices![0][0]);
        Assert.Equal(5, Assert.Single(second.Local!.Faces).OuterVertices![0][0]);
        Assert.Equal(2, builds);
    }

    [Fact]
    public void PlacedSymbol_OffsetsNestedNodesByTheLargestAbsoluteNodeAlreadyPlaced()
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var state = new ParsingState();
        for (int index = 1; index <= 4; index++)
            state.GrepBlocks[(uint)index] = TriangleAt(index);
        state.GrepBlocks[1].Faces[0] = state.GrepBlocks[1].Faces[0] with { GeometryNode = 3 };
        state.GrepBlocks[2].Faces[0] = state.GrepBlocks[2].Faces[0] with { GeometryNode = -5 };
        state.GrepBlocks[4].Faces[0] = state.GrepBlocks[4].Faces[0] with { GeometryNode = 2 };
        state.GrepBlocks[1].Instances =
        [
            new() { SymbolElemId = 2, Transform = identity },
            new() { SymbolElemId = 3, Transform = identity },
            new() { SymbolElemId = 4, Transform = identity },
        ];

        var result = Assert.IsType<GeometryData>(ElementBuilder.BuildPlacedSymbolGeometry(1, identity, state, []));

        Assert.Equal([3, -8, 0, 10], result.Faces.Select(face => face.GeometryNode).ToArray());
        Assert.Equal([1, 0, 0, 5, 1, 0], result.BoundingBox!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlacedSymbol_DoesNotCarryUnassignedMeshNodesOrMeasures(bool areaOnly)
    {
        double[] transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0];
        var block = MeasuredTriangleAt(0, volume: 7);
        block.MeshNodes!.Insert(0, new GeometryNode(0, 0, [], 1));
        block.NodeMeasures!.Insert(0, new MeshNodeMeasure(0, 2, 9));
        var state = new ParsingState();
        state.GrepBlocks[1] = block;
        var detail = areaOnly ? ElementBuilder.GeometryDetail.CoarseQuantities : ElementBuilder.GeometryDetail.Fine;

        var result = Assert.IsType<GeometryData>(
            ElementBuilder.BuildPlacedSymbolGeometry(1, transform, state, [], detail: detail));

        var node = Assert.Single(result.MeshNodes!);
        Assert.Equal(1, node.Node);
        Assert.Equal(areaOnly ? null : transform, node.Placement);
        Assert.Equal(new MeshNodeMeasure(1, 1, 7), Assert.Single(result.NodeMeasures!));
        Assert.Equal(10, Assert.Single(result.Faces).OuterVertices![0][0]);
        Assert.Equal([0, 1], block.MeshNodes.Select(item => item.Node));
        Assert.Null(block.MeshNodes[1].Placement);
        Assert.Equal([0, 1], block.NodeMeasures.Select(item => item.Node));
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

    private sealed class PlacementReadStream : MemoryStream
    {
        internal int BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int read = base.Read(buffer);
            BytesRead += read;
            return read;
        }
    }
}
