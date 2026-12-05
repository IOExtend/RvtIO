using IOScene;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.ShareEqualVertices"/>: the vertices of one geometry block that are equal bit for bit are
/// one array, which its faces share; the coordinates, the faces and their vertex lists are the same.</summary>
public class ShareEqualVerticesOptionTests
{
    [Fact]
    public void OffByDefault_AndASceneReadTurnsItOn()
    {
        Assert.False(new RvtReaderOptions().ShareEqualVertices);
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).ShareEqualVertices);
    }

    [Fact]
    public void EqualVerticesOfABlock_BecomeOneArray_InTheListsTheFacesHad()
    {
        // two quads along one edge at different heights, each with arrays of its own; the second has a hole that ends at a
        // corner of the first
        double[] a = [0, 0, 1], b = [1, 0, 2], c = [1, 1, 3], d = [0, 1, 4];
        double[] bAgain = [1, 0, 2], e = [2, 0, 5], f = [2, 1, 6], cAgain = [1, 1, 3];
        double[] h1 = [1.25, 0.25, 2], h2 = [1.75, 0.25, 2], aAgain = [0, 0, 1];
        double[] bOfTheSource = [1, 0, 2], bOfTheOtherSource = [1, 0, 2], bOfTheAlternative = [1, 0, 2];
        List<double[]> first = [a, b, c, d], second = [bAgain, e, f, cAgain], hole = [h1, h2, aAgain];
        List<double[]> source = [bOfTheSource, e, f], otherSource = [bOfTheOtherSource, f], alternative = [bOfTheAlternative, e];
        List<List<double[]>> holes = [hole];
        var one = new GRepFace { Vertices = first, Origin = a };
        var two = new GRepFace
        {
            Vertices = second, Origin = bAgain, InnerVertices = holes, FirstSourceLoop = source, SourceLoops = [source, otherSource],
            AlternativeOuterVertices = alternative,
        };
        // a face without vertices is passed over
        var block = new GRepData { Faces = [one, new GRepFace(), two] };
        long[] before = Bits(block);

        GRepParserV2.ShareEqualVertices(block);

        Assert.Equal(before, Bits(block));
        Assert.Same(first, one.Vertices);
        Assert.Same(second, two.Vertices);
        Assert.Same(holes, two.InnerVertices);
        Assert.Same(hole, holes[0]);
        AssertHolds(first, a, b, c, d);
        AssertHolds(second, b, e, f, c);
        AssertHolds(hole, h1, h2, a);
        // the origin of a face that was its first vertex is still that vertex
        Assert.Same(a, one.Origin);
        Assert.Same(b, two.Origin);
        // lists that are no ring of the face are not walked
        Assert.Same(source, two.FirstSourceLoop);
        AssertHolds(source, bOfTheSource, e, f);
        AssertHolds(otherSource, bOfTheOtherSource, f);
        AssertHolds(alternative, bOfTheAlternative, e);
    }

    /// <summary>The origin follows the vertex it was, wherever that vertex stands in the face; and a source loop that is the
    /// very list of the outer ring, as the decoder builds it for a planar face, holds what the ring holds.</summary>
    [Fact]
    public void TheOriginFollowsItsVertex_AndASourceLoopThatIsTheRingHoldsWhatTheRingHolds()
    {
        double[] a = [0, 0, 1], b = [1, 0, 2], c = [1, 1, 3];
        double[] p = [5, 0, 0], bThird = [1, 0, 2], q = [5, 5, 0];
        double[] r = [7, 0, 0], s = [7, 7, 0], t = [0, 7, 0], h1 = [6, 1, 0], h2 = [6, 2, 0], cInTheHole = [1, 1, 3];
        List<double[]> ringThatIsItsSource = [p, q, bThird];
        var first = new GRepFace { Vertices = [a, b, c] };
        var originIsItsThirdVertex = new GRepFace
        {
            Vertices = ringThatIsItsSource, Origin = bThird, FirstSourceLoop = ringThatIsItsSource, SourceLoops = [ringThatIsItsSource],
        };
        var originIsAVertexOfItsHole = new GRepFace { Vertices = [r, s, t], InnerVertices = [[h1, h2, cInTheHole]], Origin = cInTheHole };

        GRepParserV2.ShareEqualVertices(new GRepData { Faces = [first, originIsItsThirdVertex, originIsAVertexOfItsHole] });

        Assert.Same(b, originIsItsThirdVertex.Origin);
        Assert.Same(c, originIsAVertexOfItsHole.Origin);
        Assert.Same(ringThatIsItsSource, originIsItsThirdVertex.FirstSourceLoop);
        AssertHolds(originIsItsThirdVertex.FirstSourceLoop!, p, q, b);
        Assert.Equal(new double[] { 1, 0, 2 }, originIsItsThirdVertex.Origin);
    }

    /// <summary>Equal means the same bits: a negative zero is another vertex than a zero. An origin that only equals a vertex
    /// stays an array of its own, a face without an origin gets none, and an array that is no point is left alone.</summary>
    [Fact]
    public void OnlyWhatIsEqualBitForBitIsShared_AndNothingIsMadeToShareThatDidNot()
    {
        double[] zero = [0, 0, 0], negativeZero = [-0.0, 0, 0], p = [1, 0, 0], q = [0, 1, 0];
        // above p: the same but for its height
        double[] abovePOnce = [1, 0, 5], abovePTwice = [1, 0, 6];
        double[] zeroAgain = [0, 0, 0], originOfItsOwn = [0, 0, 0];
        double[] four = [0, 0, 0, 0], fourAgain = [0, 0, 0, 0];
        var one = new GRepFace { Vertices = [zero, p, q, four] };
        var two = new GRepFace { Vertices = [negativeZero, abovePOnce, q, fourAgain] };
        var three = new GRepFace { Vertices = [zeroAgain, abovePTwice, q], Origin = originOfItsOwn };

        GRepParserV2.ShareEqualVertices(new GRepData { Faces = [one, two, three] });

        Assert.Same(negativeZero, two.Vertices![0]);
        Assert.Same(abovePOnce, two.Vertices[1]);
        Assert.Same(abovePTwice, three.Vertices![1]);
        Assert.Same(zero, three.Vertices![0]);
        Assert.Same(originOfItsOwn, three.Origin);
        Assert.Null(one.OriginIfSet);
        Assert.Same(four, one.Vertices![3]);
        Assert.Same(fourAgain, two.Vertices[3]);
    }

    /// <summary>Each detail level of a block is a geometry of its own: its vertices are shared within it, not with the
    /// other levels. A block of one face is left as it is.</summary>
    [Fact]
    public void TheDetailLevelsOfABlock_ShareTheirVerticesEachByItself()
    {
        double[] fine1 = [0, 0, 0], fine2 = [0, 0, 0], coarse1 = [0, 0, 0], coarse2 = [0, 0, 0], medium1 = [0, 0, 0], medium2 = [0, 0, 0];
        double[] p = [1, 0, 0], q = [0, 1, 0], alone1 = [5, 5, 5], alone2 = [5, 5, 5];
        GRepData Level(double[] left, double[] right) => new()
        {
            Faces = [new GRepFace { Vertices = [left, p, q] }, new GRepFace { Vertices = [right, p, q] }],
        };
        var block = Level(fine1, fine2);
        block.Coarse = Level(coarse1, coarse2);
        block.Medium = Level(medium1, medium2);
        var single = new GRepData { Faces = [new GRepFace { Vertices = [alone1, alone2, q] }] };

        GRepParserV2.ShareEqualVertices(block);
        GRepParserV2.ShareEqualVertices(single);

        Assert.Same(fine1, block.Faces[1].Vertices![0]);
        Assert.Same(coarse1, block.Coarse.Faces[1].Vertices![0]);
        Assert.Same(medium1, block.Medium.Faces[1].Vertices![0]);
        Assert.Same(alone2, single.Faces[0].Vertices![1]);
    }

    /// <summary>The decoder shares the vertices of a block when it is asked to, and only then: the faces of a wall with a
    /// doorway repeat the corners of their neighbours.</summary>
    [Fact]
    public void TheDecoderSharesTheVerticesOfABlock_OnlyWhenAsked()
    {
        byte[] bytes = Convert.FromBase64String(WallFaceLoopTests.Fixture);
        uint size = BitConverter.ToUInt32(bytes, 8);
        var apart = GRepParserV2.Parse(bytes, 0, size)!;
        var apartAgain = GRepParserV2.Parse(bytes, 0, size, shareEqualVertices: false)!;
        var shared = GRepParserV2.Parse(bytes, 0, size, shareEqualVertices: true)!;

        Assert.Equal(Bits(apart), Bits(shared));
        Assert.Equal(Arrays(apart), Arrays(apartAgain));
        Assert.True(Arrays(shared) < Arrays(apart));
    }

    /// <summary>A model read with the option has the coordinates of a model read without it, face by face, in fewer arrays:
    /// the option reaches the decoder through a read.</summary>
    [Fact]
    public void SyntheticModel_EveryCoordinateOfEveryFaceIsTheSame_InFewerArrays()
    {
        string path = TestFiles.Scratch($"share-equal-vertices-{Guid.NewGuid():N}.rvt");
        SpatialPhaseTests.WriteSyntheticNativeR22ModelWithPhaseZero(path);
        try
        {
            var apart = new RvtFileReader().Read(path);
            var shared = new RvtFileReader(new RvtReaderOptions { ShareEqualVertices = true }).Read(path);

            Assert.Contains(apart.Elements, element => element.Geometry is { Faces.Count: > 0 });
            Assert.Equal(apart.Elements.Select(Coordinates), shared.Elements.Select(Coordinates));
            Assert.True(Arrays(shared) < Arrays(apart));
        }
        finally { File.Delete(path); }
    }

    /// <summary>A real file of Revit 2022 has tessellated surfaces: there the option shares arrays, and the coordinates stay.</summary>
    [SkippableFact]
    public void Test2022_EveryCoordinateOfEveryFaceIsTheSame_InFewerArrays()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var apart = new RvtFileReader().Read(path);
        var shared = new RvtFileReader(new RvtReaderOptions { ShareEqualVertices = true }).Read(path);

        Assert.Equal(apart.Elements.Select(Coordinates), shared.Elements.Select(Coordinates));
        Assert.True(Arrays(shared) < Arrays(apart));
    }

    /// <summary>The scene of <see cref="RvtSceneReader.Read(string, RvtSceneOptions?)"/>, which shares the vertices, is the
    /// scene mapped from a document opened with the same options except that one.</summary>
    [SkippableFact]
    public void Test2022_SceneIsTheSameAsFromADocumentWhoseVerticesAreApart()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var options = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
        options.ShareEqualVertices = false;
        var apart = RvtSceneReader.Read(RvtDocument.Open(path, options), new RvtSceneOptions { ModelKey = Path.GetFileName(path) });
        var shared = RvtSceneReader.Read(path);

        Assert.NotEmpty(shared.Document.Elements);
        Assert.Equal(SceneJson.Write(apart.Document), SceneJson.Write(shared.Document));
    }

    private static void AssertHolds(List<double[]> ring, params double[][] arrays)
    {
        Assert.Equal(arrays.Length, ring.Count);
        for (int i = 0; i < arrays.Length; i++) Assert.Same(arrays[i], ring[i]);
    }

    private static long[] Bits(GRepData block) => block.Faces
        .SelectMany(face => new[] { face.Vertices ?? [] }.Concat(face.InnerVertices ?? []).Append([face.Origin]))
        .SelectMany(ring => ring).SelectMany(point => point).Select(BitConverter.DoubleToInt64Bits).ToArray();

    private static IEnumerable<List<double[]>> Rings(GeoFace face) => [face.OuterVertices ?? [], .. face.InnerVertices ?? []];

    private static string Coordinates(Element element) => $"{element.Id}:" + string.Join('|', (element.Geometry?.Faces ?? []).Select(face =>
        string.Join(';', Rings(face).Append([face.Origin, face.Normal]).Select(ring =>
            string.Join(',', ring.SelectMany(point => point).Select(BitConverter.DoubleToInt64Bits))))));

    // the vertex arrays that the rings of the faces hold, each counted once
    private static int Arrays(RevitFileInfo info) => info.Elements.SelectMany(element => element.Geometry?.Faces ?? [])
        .SelectMany(Rings).SelectMany(ring => ring).Distinct(ReferenceEqualityComparer.Instance).Count();

    private static int Arrays(GRepData block) => block.Faces
        .SelectMany(face => new[] { face.Vertices ?? [] }.Concat(face.InnerVertices ?? []))
        .SelectMany(ring => ring).Distinct(ReferenceEqualityComparer.Instance).Count();
}
