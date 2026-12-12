using System.Text.Json;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class PlacementMatrixTests
{
    private static readonly double[] Turned = [0, 1, 0, -1, 0, 0, 0, 0, 1, 10, 20, 30];

    [Fact]
    public void ItHoldsACopyOfTheNumbersItWasGiven()
    {
        double[] source = [.. Turned];

        var matrix = new PlacementMatrix(source);
        PlacementMatrix converted = source;
        source[9] = -1;

        Assert.Equal(Turned, matrix.ToArray());
        Assert.Equal(Turned, converted.ToArray());
        Assert.Equal(12, matrix.Length);
        Assert.Equal(10, matrix[9]);
        Assert.Equal(Turned, matrix.AsSpan().ToArray());
        Assert.Equal(Turned, matrix.ToArray());
    }

    [Fact]
    public void ACopyForTheCallerIsNotTheSharedObject()
    {
        var matrix = new PlacementMatrix(Turned);

        double[] copy = matrix.ToArray();
        copy[0] = 99;
        var moved = matrix.With(9, 11);

        Assert.Equal(0, matrix[0]);
        Assert.Equal(10, matrix[9]);
        Assert.Equal(11, moved[9]);
        Assert.Equal(matrix.Length, moved.Length);
        Assert.Equal(0, moved[0]);
        Assert.Throws<IndexOutOfRangeException>(() => matrix[12]);
        Assert.Throws<IndexOutOfRangeException>(() => matrix.With(12, 1));
    }

    [Fact]
    public void NullGivesNullAndACollectionExpressionGivesAPlacement()
    {
        double[]? none = null;
        PlacementMatrix? converted = none;
        PlacementMatrix made = [1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 6, 7];

        Assert.Null(converted);
        Assert.Equal(12, made.Length);
        Assert.Equal(6, made[10]);
        var instance = new GeoInstance { SymbolId = 3, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] };
        Assert.Equal(1, instance.Transform[4]);
    }

    [Fact]
    public void ANewInstanceStandsAtTheZeroPlacementAndNumbersOfAnyLengthAreKept()
    {
        var instance = new GeoInstance();
        PlacementMatrix shortOne = new double[] { 1, 2, 3 };

        Assert.Equal(new double[12], instance.Transform.ToArray());
        Assert.Same(PlacementMatrix.Zero, instance.Transform);
        Assert.Equal(3, shortOne.Length);
        Assert.Equal(new double[] { 1, 2, 3 }, shortOne.ToArray());
    }

    [Fact]
    public void TwoPlacementsAreEqualWhenEveryNumberIsTheSameBitForBit()
    {
        var a = new PlacementMatrix(Turned);
        var b = new PlacementMatrix(Turned);
        var negativeZero = new PlacementMatrix(new double[] { -0.0 });
        var zero = new PlacementMatrix(new double[] { 0.0 });
        var nan = new PlacementMatrix(new double[] { double.NaN });

        Assert.True(a.Equals(b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(a.With(9, 10.5)));
        Assert.False(a.Equals(new PlacementMatrix(new double[11])));
        Assert.False(negativeZero.Equals(zero));
        Assert.True(nan.Equals(new PlacementMatrix(new double[] { double.NaN })));
        Assert.False(a.Equals(null));
        Assert.False(a.Equals((object)"not a placement"));
    }

    [Fact]
    public void ThePoolGivesOneObjectForTheSameNumbersAndKeepsNoneOfTheCallersArrays()
    {
        var pool = new PlacementMatrix.Pool();
        double[] first = [.. Turned];

        var a = pool.Share(first);
        first[0] = 7;
        var b = pool.Share(Turned);
        var c = pool.Share(new double[12]);
        var d = pool.Share(new double[12]);

        Assert.Same(a, b);
        Assert.Equal(Turned, a.ToArray());
        Assert.NotSame(a, c);
        Assert.Same(c, d);
        Assert.Equal(0, c[9]);
    }

    [Fact]
    public void ThePoolIsOneObjectPerContentWhenReadersCallItAtTheSameTime()
    {
        var pool = new PlacementMatrix.Pool();
        var seen = new PlacementMatrix[64][];

        Parallel.For(0, seen.Length, reader =>
        {
            seen[reader] = new PlacementMatrix[50];
            for (int shift = 0; shift < 50; shift++)
            {
                double[] numbers = [.. Turned];
                numbers[9] = shift;
                seen[reader][shift] = pool.Share(numbers);
            }
        });

        for (int shift = 0; shift < 50; shift++)
        {
            Assert.All(seen, reader => Assert.Same(seen[0][shift], reader[shift]));
            Assert.Equal(shift, seen[0][shift][9]);
        }
    }

    [Fact]
    public void ItIsWrittenAndReadAsAJsonArrayOfNumbers()
    {
        var instance = new GeoInstance { SymbolId = 7, Transform = Turned };

        string json = JsonSerializer.Serialize(instance);
        var back = JsonSerializer.Deserialize<GeoInstance>(json)!;

        Assert.Contains("\"Transform\":[0,1,0,-1,0,0,0,0,1,10,20,30]", json);
        Assert.Equal(7, back.SymbolId);
        Assert.Equal(Turned, back.Transform.ToArray());
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GeoInstance>("""{"SymbolId":1,"Transform":5}"""));
    }

    [Fact]
    public void TheNumbersGoThroughTheOptionsOfTheSerializerAsThoseOfAnArrayDo()
    {
        var named = new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var instance = new GeoInstance { SymbolId = 1, Transform = new PlacementMatrix([double.NaN, double.PositiveInfinity, 1.5]) };

        string json = JsonSerializer.Serialize(instance, named);
        var back = JsonSerializer.Deserialize<GeoInstance>(json, named)!;
        var plain = JsonSerializer.Serialize(new GeoInstance { Transform = new PlacementMatrix([1.5]) },
            new JsonSerializerOptions { Converters = { new Quoted() } });

        Assert.Contains("\"Transform\":[\"NaN\",\"Infinity\",1.5]", json);
        Assert.True(double.IsNaN(back.Transform[0]));
        Assert.True(double.IsPositiveInfinity(back.Transform[1]));
        Assert.Equal(1.5, back.Transform[2]);
        Assert.Throws<ArgumentException>(() => JsonSerializer.Serialize(instance));
        Assert.Contains("\"Transform\":[\"1.5\"]", plain);
    }

    private sealed class Quoted : System.Text.Json.Serialization.JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            double.Parse(reader.GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheGeometryOfAnElementBlockSharesPlacementsThroughTheStateOfTheRead()
    {
        var state = new ParsingState();
        GRepData Block(double x) => new()
        {
            BoundingBox = [0, 0, 0, 1, 1, 1],
            Instances = [new GRepInstance { SymbolElemId = 1, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, x, 0, 0] }],
        };

        var first = ElementBuilder.OwnGeometry(10, Block(2), state)!;
        var second = ElementBuilder.OwnGeometry(11, Block(2), state)!;
        var other = ElementBuilder.OwnGeometry(12, Block(3), state)!;

        Assert.Same(first.Instances![0].Transform, second.Instances![0].Transform);
        Assert.NotSame(first.Instances[0].Transform, other.Instances![0].Transform);
        Assert.Equal(3, other.Instances[0].Transform[9]);
    }

    [Fact]
    public void ReadersOfTheNumbersAcceptAPlacementAndAnArrayAlike()
    {
        var matrix = new PlacementMatrix(Turned);
        double[] other = [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3];

        Assert.True(ElementBuilder.IsRigidPlacement(matrix));
        Assert.True(ElementBuilder.IsRigidPlacement(Turned));
        Assert.False(ElementBuilder.IsRigidPlacement(new PlacementMatrix(new double[11])));
        Assert.False(ElementBuilder.IsRigidPlacement(new PlacementMatrix([2, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0])));
        Assert.False(ElementBuilder.IsRigidPlacement(new PlacementMatrix([double.NaN, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0])));
        Assert.Equal(ElementBuilder.ComposeTransforms(Turned, other), ElementBuilder.ComposeTransforms(matrix, new PlacementMatrix(other)));
        Assert.Equal(new[] { 16.0, 15.0, 33.0 },
            ElementBuilder.TransformGeometryPoint([5, 6, 3], matrix));
    }

    [Fact]
    public void InstancesOfABlockThatStandAtTheSamePlaceShareOnePlacementWhenThereIsAPool()
    {
        var block = new GRepData
        {
            BoundingBox = [0, 0, 0, 1, 1, 1],
            Instances =
            [
                new GRepInstance { SymbolElemId = 1, Transform = [.. Turned] },
                new GRepInstance { SymbolElemId = 2, Transform = [.. Turned] },
                new GRepInstance { SymbolElemId = 3, Transform = new double[12] },
            ],
        };
        var pool = new PlacementMatrix.Pool();

        var pooled = ElementBuilder.BuildGeometryData(block, false, includeEdgesAndInstances: true, pool)!.Instances!;
        var alone = ElementBuilder.BuildGeometryData(block, false, includeEdgesAndInstances: true)!.Instances!;
        block.Instances[0].Transform[9] = -5;

        Assert.Same(pooled[0].Transform, pooled[1].Transform);
        Assert.NotSame(pooled[0].Transform, pooled[2].Transform);
        Assert.Equal(Turned, pooled[0].Transform.ToArray());
        Assert.Equal(Turned, alone[1].Transform.ToArray());
        Assert.NotSame(alone[0].Transform, alone[1].Transform);
        Assert.Equal(new[] { 1, 2, 3 }, pooled.Select(instance => instance.SymbolId));
    }
}
