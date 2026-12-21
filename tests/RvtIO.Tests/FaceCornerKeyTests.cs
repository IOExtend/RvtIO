using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The numeric face corner key partitions faces exactly like the text key it replaced: two faces share a key
/// if and only if their corner multisets are equal (the key is only compared for equality).</summary>
public class FaceCornerKeyTests
{
    private static long Q(double v) => (long)Math.Round(v * 1e4);

    private static string Old(List<double[]> cs)
    {
        var parts = new string[cs.Count];
        for (int i = 0; i < cs.Count; i++) parts[i] = $"{Q(cs[i][0])},{Q(cs[i][1])},{Q(cs[i][2])}";
        Array.Sort(parts);
        return string.Join(";", parts);
    }

    private static List<double[]> Corners(Random random, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => new[] { random.Next(-6, 7) * 0.37, random.Next(-6, 7) * 0.001, random.Next(-3, 4) * 123.456 })];

    [Fact]
    public void Same_equality_relation_as_the_culture_sorted_key_on_shuffled_and_perturbed_faces()
    {
        var random = new Random(11);
        for (int iteration = 0; iteration < 20_000; iteration++)
        {
            var a = Corners(random, random.Next(0, 7));
            var shuffled = a.OrderBy(_ => random.Next()).ToList();
            Assert.Equal(Old(a), Old(shuffled));
            Assert.Equal(ElementBuilder.FaceCornerKey(a), ElementBuilder.FaceCornerKey(shuffled));
            var b = Corners(random, random.Next(0, 7));
            Assert.Equal(Old(a) == Old(b), ElementBuilder.FaceCornerKey(a) == ElementBuilder.FaceCornerKey(b));
            Assert.Equal(ElementBuilder.FaceCornerKey(a, base64: true) == ElementBuilder.FaceCornerKey(b, base64: true),
                ElementBuilder.FaceCornerKey(a) == ElementBuilder.FaceCornerKey(b));
        }
    }

    private static string OldWithOpenings(List<double[]> outline, List<List<double[]>> openings) =>
        Old(outline) + "#" + string.Join("|", openings.Select(Old).Order(StringComparer.Ordinal));

    [Fact]
    public void Faces_with_openings_share_a_key_exactly_when_their_outlines_and_opening_sets_are_equal()
    {
        var random = new Random(5);
        List<double[]> Ring() => Corners(random, random.Next(0, 4));
        for (int iteration = 0; iteration < 20_000; iteration++)
        {
            var outline = Ring();
            var openings = Enumerable.Range(0, random.Next(1, 4)).Select(_ => Ring()).ToList();
            var reordered = openings.OrderBy(_ => random.Next()).Select(ring => ring.OrderBy(_ => random.Next()).ToList()).ToList();
            Assert.Equal(ElementBuilder.FaceCornerKey(outline, openings), ElementBuilder.FaceCornerKey(outline, reordered));
            var otherOutline = random.Next(2) == 0 ? outline : Ring();
            var otherOpenings = Enumerable.Range(0, random.Next(1, 4)).Select(_ => Ring()).ToList();
            Assert.Equal(OldWithOpenings(outline, openings) == OldWithOpenings(otherOutline, otherOpenings),
                ElementBuilder.FaceCornerKey(outline, openings) == ElementBuilder.FaceCornerKey(otherOutline, otherOpenings));
            // a face without openings in its key never shares the key of one with openings
            Assert.NotEqual(ElementBuilder.FaceCornerKey(outline), ElementBuilder.FaceCornerKey(outline, openings));
        }
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public void Repeated_corners_and_quantization_boundaries_survive_reordering(int count)
    {
        var ring = Enumerable.Range(0, count).Select(i => new[] { (i % 3 - 1) * 0.00005, -2d, 0d }).ToList();
        var key = ElementBuilder.FaceCornerKey(ring);
        ring.Reverse();
        Assert.Equal(key, ElementBuilder.FaceCornerKey(ring));
        ring[0][0] = 0.000051;
        Assert.NotEqual(key, ElementBuilder.FaceCornerKey(ring));
        ring.RemoveAt(0);
        Assert.NotEqual(key, ElementBuilder.FaceCornerKey(ring));
    }

    [Fact]
    public void ScratchFaceLookupClearsKeysAndKeepsBlocksIndependent()
    {
        var state = new ParsingState { ScratchPlacementCorners = new() };
        var scratch = state.ScratchPlacementCorners;
        static GRepFace Triangle(double x) => new()
        {
            XVector = [0, 0, 1],
            Vertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]],
        };
        var block = new GRepData { Faces = [Triangle(0), Triangle(1), Triangle(0)] };
        var first = ElementBuilder.OwnGeometry(1, block, state)!;
        Assert.Equal(2, first.Faces.Count);
        var table = scratch.TakeFaceLookup(3);
        Assert.NotNull(table);
        Assert.Empty(table);
        Assert.Null(scratch.TakeFaceLookup(2));
        scratch.ReturnFaceLookup(3, table);
        Assert.Null(scratch.TakeFaceLookup(4));

        var second = new RvtIO.Model.Element();
        ElementBuilder.AttachGRepGeometry(second, new GRepData { Faces = [Triangle(1), Triangle(0)] }, state);
        Assert.Same(table, scratch.TakeFaceLookup(2));
        Assert.Empty(table);
        Assert.Equal(2, second.Geometry!.Faces.Count);
        Assert.Equal(1, second.Geometry.Faces[0].OuterVertices![0][0]);
        Assert.Equal(0, first.Faces[0].OuterVertices![0][0]);
        scratch.ReturnFaceLookup(65_536, table);
        Assert.Null(scratch.TakeFaceLookup(65_536));
    }

    [Fact]
    public void Distinct_rings_with_colliding_corner_hashes_keep_their_own_faces()
    {
        // Equal high and low halves give the same Int64 hash as zero.
        const double far = 4294967297L / 1e4;
        Assert.Equal(Q(0).GetHashCode(), Q(far).GetHashCode());
        static GRepFace Ring(double x, bool reverse = false)
        {
            List<double[]> vertices = [[x, 0, 0], [2, 0, 0], [1, 1, 0]];
            if (reverse) vertices.Reverse();
            return new() { XVector = [0, 0, 1], Vertices = vertices };
        }

        var block = new GRepData
        {
            Faces = [Ring(0), Ring(far), Ring(0.00005, true), Ring(far, true), Ring(0.000051), Ring(-1)],
            Solids = [new GRepSolid { IsClosed = true, FaceIndices = [3, 2, 4, 0, 1, 5] }],
        };

        var geometry = Assert.IsType<RvtIO.Model.GeometryData>(ElementBuilder.BuildGeometryData(block));
        Assert.Equal(4, geometry.Faces.Count);
        Assert.Equal(new[] { 1, 0, 2, 3 }, Assert.Single(geometry.BrepSolids!).FaceIndices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preserved_source_faces_map_envelopes_to_the_last_matching_polygon(bool separateOpenings)
    {
        static GRepFace Quad(double x, uint sourceFace) => new()
        {
            SourceFace = sourceFace,
            XVector = [0, 0, 1],
            Vertices = [[x, 0, 0], [x + 2, 0, 0], [x + 2, 2, 0], [x, 2, 0]],
        };

        static GRepFace Envelope(double x) => new()
        {
            Origin = [x, 0, 0], XVector = [1, 0, 0], YVector = [0, 1, 0],
            Envelope = [0, 0, 2, 2],
        };

        var triangle = Quad(0, 1);
        triangle.Vertices!.RemoveAt(3);
        var holed = Quad(10, 6);
        holed.InnerVertices = [[[10.5, 0.5, 0], [11.5, 0.5, 0], [11.5, 1.5, 0]]];
        var block = new GRepData
        {
            PreserveSourceFaceIdentity = true,
            Faces = [triangle, triangle with { SourceFace = 2 }, Quad(0, 3), Quad(0, 4),
                Envelope(0), holed, Envelope(10), Quad(0, 8)],
            Solids = [new GRepSolid { IsClosed = true, FaceIndices = [4, 0, 2, 3, 5, 6, 7, 4] }],
        };

        var geometry = Assert.IsType<RvtIO.Model.GeometryData>(ElementBuilder.BuildGeometryData(block, separateOpenings));
        Assert.Equal(separateOpenings ? 7 : 6, geometry.Faces.Count);
        Assert.Equal(new uint[] { 1, 2, 3, 4 }, geometry.Faces.Take(4).Select(face => face.SourceFace));
        Assert.Equal(8u, geometry.Faces[^1].SourceFace);
        Assert.Same(holed.InnerVertices, geometry.Faces[4].InnerVertices);
        Assert.Equal(separateOpenings ? [3, 0, 2, 4, 5, 6] : new[] { 3, 0, 2, 4, 5 },
            Assert.Single(geometry.BrepSolids!).FaceIndices);
    }
}
