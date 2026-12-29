using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class SharedArraysTests
{
    [Fact]
    public void EqualContentIsOneArrayAndOtherContentIsNot()
    {
        var shared = new SharedArrays();
        int[] first = [3, 1, 2];
        long[] firstLongs = [1L << 40, -1];

        Assert.Same(first, shared.Share(first));
        Assert.Same(first, shared.Share([3, 1, 2]));
        Assert.NotSame(first, shared.Share([3, 2, 1]));
        Assert.NotSame(first, shared.Share([3, 1]));
        Assert.Same(firstLongs, shared.Share(firstLongs));
        Assert.Same(firstLongs, shared.Share([1L << 40, -1]));
        Assert.NotSame(firstLongs, shared.Share([1L << 40, 1]));
    }

    [Fact]
    public void DoublesAreOneArrayWhenTheirBitsAreTheSame()
    {
        var shared = new SharedArrays();
        double[] first = [0, 0, 1];

        Assert.Same(first, shared.Share(first));
        Assert.Same(first, shared.Share([0.0, 0, 1]));
        Assert.NotSame(first, shared.Share([0.0, 0, -1]));
        // 0 and -0 are two contents, a NaN is one.
        Assert.NotSame(first, shared.Share([-0.0, 0, 1]));
        Assert.True(double.IsNegative(shared.Share([-0.0, 0, 1])[0]));
        Assert.False(double.IsNegative(shared.Share([0.0, 0, 1])[0]));
        Assert.Same(shared.Share([double.NaN, 1]), shared.Share([double.NaN, 1]));
        double[] empty = [];
        Assert.Same(empty, shared.Share(empty));
    }

    [Fact]
    public void InactiveFacesWithTheSameNormalHoldOneArrayWhenTheReadHasAPool()
    {
        GRepData Source()
        {
            var source = OwnWallPlanarBodyTests.Cube();
            source.InactiveFaces =
            [
                new() { SourceFace = 1, XVector = [0, 0, 1] },
                new() { SourceFace = 2, XVector = [0, 0, 1] },
                new() { SourceFace = 3, XVector = [0, 0, -1] },
                new() { SourceFace = 4, XVector = [-0.0, 0, 1] },
            ];
            return source;
        }

        var pooled = ElementBuilder.BuildGeometryData(Source(), false, true, vectors: new SharedArrays())!.InactiveFaces!;
        var alone = ElementBuilder.BuildGeometryData(Source())!.InactiveFaces!;

        Assert.Same(pooled[0].Normal, pooled[1].Normal);
        Assert.NotSame(pooled[0].Normal, pooled[2].Normal);
        Assert.NotSame(pooled[0].Normal, pooled[3].Normal);
        Assert.Equal(new double[] { 0, 0, -1 }, pooled[2].Normal);
        Assert.NotSame(alone[0].Normal, alone[1].Normal);
        Assert.Equal(alone.Select(face => face.Normal.ToArray()), pooled.Select(face => face.Normal.ToArray()));
    }

    [Fact]
    public void AnIntArrayAndALongArrayOfTheSameBytesAreNotMixed()
    {
        var shared = new SharedArrays();
        var ints = shared.Share([1, 0]);
        var longs = shared.Share([1L]);

        Assert.Equal(new[] { 1, 0 }, ints);
        Assert.Equal(new[] { 1L }, longs);
    }

    [Fact]
    public void EmptyArraysAreReturnedAsTheyAreAndNothingIsHeldForThem()
    {
        var shared = new SharedArrays();
        int[] empty = [];

        Assert.Same(empty, shared.Share(empty));
        Assert.Same(empty, shared.Share(empty));
        Assert.NotSame(empty, shared.Share([0]));
    }

    [Fact]
    public void ReadersOfEqualContentGetOneInstance()
    {
        var shared = new SharedArrays();
        var results = new long[4000][];

        Parallel.For(0, results.Length, index => results[index] = shared.Share([7L, 8L, 9L, index % 3]));

        foreach (var group in results.GroupBy(array => array[3]))
            Assert.Single(group.Distinct(ReferenceEqualityComparer.Instance));
        Assert.Equal(3, results.Select(array => array[3]).Distinct().Count());
    }

    [Fact]
    public void ListFieldsOfTwoElementsWithTheSameFieldsShareTheirArray()
    {
        var shared = new SharedArrays();
        var fields = new Dictionary<string, int> { [TfBlockDeserializer.ListFactFieldKeys[0]] = 5, [TfBlockDeserializer.ListFactFieldKeys[2]] = -1 };
        var left = new Element { NativeListFields = NativeListFieldValues.FromStored(shared.Share(new NativeListFieldValues(fields).Stored)) };
        var right = new Element { NativeListFields = NativeListFieldValues.FromStored(shared.Share(new NativeListFieldValues(fields).Stored)) };
        fields[TfBlockDeserializer.ListFactFieldKeys[0]] = 6;
        var other = new Element { NativeListFields = NativeListFieldValues.FromStored(shared.Share(new NativeListFieldValues(fields).Stored)) };

        Assert.Same(left.NativeListFields!.Value.Stored, right.NativeListFields!.Value.Stored);
        Assert.NotSame(left.NativeListFields.Value.Stored, other.NativeListFields!.Value.Stored);
        Assert.Equal(5, left.NativeListFields.Value[TfBlockDeserializer.ListFactFieldKeys[0]]);
        Assert.Equal(6, other.NativeListFields.Value[TfBlockDeserializer.ListFactFieldKeys[0]]);
    }

    [Fact]
    public void InactiveClassifierFacesMakeTheirZeroOriginAndAxesWhenTheyAreRead()
    {
        var source = OwnWallPlanarBodyTests.Cube();
        source.InactiveFaces =
        [
            new() { SourceFace = 1, GeometryNode = 4, XVector = [0, 0, 1] },
            new() { SourceFace = 2, GeometryNode = 5, XVector = [1, 0, 0], CurvedSurface = true },
        ];

        var geometry = ElementBuilder.BuildGeometryData(source)!;
        var first = geometry.InactiveFaces![0];
        var second = geometry.InactiveFaces[1];

        Assert.Same(GeoFace.DeferredAxis, first.StoredXVector);
        Assert.Same(GeoFace.DeferredAxis, first.StoredYVector);
        Assert.Equal(new double[] { 0, 0, 1 }, first.Normal);
        Assert.True(second.CurvedSurface);

        Assert.Equal(new double[3], first.Origin);
        Assert.Equal(new double[3], first.XVector);
        Assert.Equal(new double[3], first.YVector);
        Assert.Same(first.Origin, first.Origin);
        Assert.Same(first.XVector, first.StoredXVector);
        first.Origin[1] = 9;
        first.XVector[2] = 8;
        Assert.Equal(new double[3], second.Origin);
        Assert.Equal(new double[3], second.XVector);
        Assert.NotSame(first.Origin, second.Origin);
        Assert.NotSame(first.XVector, second.XVector);
        Assert.NotSame(first.YVector, second.YVector);
    }

    [Fact]
    public void AFaceWhoseOriginWasSetKeepsItAndACopyOfAFaceThatWasNotReadMakesItsOwn()
    {
        var source = OwnWallPlanarBodyTests.Cube();
        source.InactiveFaces = [new() { XVector = [0, 0, 1] }];
        var face = ElementBuilder.BuildGeometryData(source)!.InactiveFaces![0];
        var copy = face.Copy();

        face.Origin = [1, 2, 3];
        var copyOrigin = copy.Origin;
        copyOrigin[0] = 5;

        Assert.Equal(new double[] { 1, 2, 3 }, face.Origin);
        Assert.Equal(new double[] { 5, 0, 0 }, copy.Origin);
        Assert.Equal(new double[3], new GeoFace().Origin);
        Assert.NotSame(new GeoFace().Origin, new GeoFace().Origin);
    }
}
