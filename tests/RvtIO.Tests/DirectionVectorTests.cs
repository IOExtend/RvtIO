using System.Text.Json;
using System.Text.Json.Serialization;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class DirectionVectorTests
{
    [Fact]
    public void ADirectionMadeFromNumbersCopiesThemAndReadsThemBack()
    {
        double[] numbers = [0.25, -2, 3];
        var direction = new DirectionVector(numbers);
        numbers[0] = 99;

        Assert.Equal(0.25, direction.X);
        Assert.Equal(-2, direction.Y);
        Assert.Equal(3, direction.Z);
        Assert.Equal(3, direction.Length);
        Assert.Equal(new[] { 0.25, -2, 3 }, direction.ToArray());
        Assert.Equal(new[] { 0.25, -2, 3 }, direction);
        Assert.Equal(-2, direction[1]);
        Assert.Throws<IndexOutOfRangeException>(() => direction[3]);
        Assert.Throws<IndexOutOfRangeException>(() => direction[-1]);
    }

    [Fact]
    public void ADirectionHoldsExactlyThreeNumbers()
    {
        Assert.Throws<ArgumentException>(() => new DirectionVector(new double[] { 1, 2 }.AsSpan()));
        Assert.Throws<ArgumentException>(() => new DirectionVector(new double[] { 1, 2, 3, 4 }.AsSpan()));
        Assert.Throws<ArgumentException>(() => new DirectionVector(ReadOnlySpan<double>.Empty));
        Assert.Throws<ArgumentException>(() => { DirectionVector direction = new double[] { 1, 2 }; });
    }

    [Fact]
    public void ACollectionExpressionAnArrayAndNullConvert()
    {
        DirectionVector direction = [1, 0, 0];
        double[] array = [0, 1, 0];
        DirectionVector fromArray = array;
        double[]? none = null;
        DirectionVector? fromNone = none;
        var curve = new LocationCurve { Direction = [0, 0, 1] };

        Assert.Equal(new[] { 1.0, 0, 0 }, direction);
        array[1] = 5;
        Assert.Equal(new[] { 0.0, 1, 0 }, fromArray);
        Assert.Null(fromNone);
        Assert.Equal(new[] { 0.0, 0, 1 }, curve.Direction);
        Assert.Null(new LocationCurve().Direction);
    }

    [Fact]
    public void ToArrayGivesACopyAndWithGivesANewDirection()
    {
        var direction = new DirectionVector(1, 2, 3);
        var copy = direction.ToArray();
        copy[0] = 9;

        var changed = direction.With(2, 7);

        Assert.Equal(new[] { 1.0, 2, 3 }, direction);
        Assert.Equal(new[] { 1.0, 2, 7 }, changed);
        Assert.Equal(new[] { 1.0, 7, 3 }, direction.With(1, 7));
        Assert.Equal(new[] { 7.0, 2, 3 }, direction.With(0, 7));
        Assert.Throws<IndexOutOfRangeException>(() => direction.With(3, 1));
        Assert.NotSame(direction.ToArray(), direction.ToArray());
    }

    [Fact]
    public void ADirectionIsReadLikeAListAndMatchesAListPattern()
    {
        var direction = new DirectionVector(4, 5, 6);

        Assert.True(direction is [var x, var y, var z] && x == 4 && y == 5 && z == 6);
        Assert.Equal(15.0, direction.Sum());
        Assert.All(direction, value => Assert.True(value > 0));
        Assert.Equal(new[] { 4.0, 5, 6 }, direction.Select(value => value).ToArray());
        Assert.Equal(3, ((IReadOnlyList<double>)direction).Count);
    }

    [Fact]
    public void EqualityIsBitForBit()
    {
        var zero = new DirectionVector(0, 1, 0);
        var negativeZero = new DirectionVector(-0.0, 1, 0);
        var nan = new DirectionVector(double.NaN, 1, 0);

        Assert.Equal(new DirectionVector(0, 1, 0), zero);
        Assert.Equal(new DirectionVector(0, 1, 0).GetHashCode(), zero.GetHashCode());
        Assert.NotEqual(zero, negativeZero);
        Assert.Equal(new DirectionVector(double.NaN, 1, 0), nan);
        Assert.NotEqual(zero, new DirectionVector(0, 1, 1e-300));
        Assert.False(zero.Equals(null));
        Assert.False(zero.Equals((object)"x"));
        Assert.True(zero.Equals((object)new DirectionVector(0, 1, 0)));
    }

    [Fact]
    public void ThePoolGivesOneObjectForTheSameNumbersAndNotForOthers()
    {
        var pool = new DirectionVector.Pool();
        var first = pool.Share(1, 0, 0);

        Assert.Same(first, pool.Share(1, 0, 0));
        Assert.Same(first, pool.Share([1.0, 0, 0]));
        Assert.NotSame(first, pool.Share(0, 1, 0));
        Assert.NotSame(pool.Share(0, 1, 0), pool.Share(-0.0, 1, 0));
        Assert.Same(pool.Share(double.NaN, 0, 0), pool.Share(double.NaN, 0, 0));
        Assert.Throws<ArgumentException>(() => pool.Share(new double[] { 1, 2 }));
    }

    [Fact]
    public void ThePoolIsSafeForSeveralThreads()
    {
        var pool = new DirectionVector.Pool();
        var results = new DirectionVector[6000];

        Parallel.For(0, results.Length, index => results[index] = pool.Share(index % 4, 0, 1));

        foreach (var group in results.GroupBy(direction => direction.X))
            Assert.Single(group.Distinct(ReferenceEqualityComparer.Instance));
        Assert.Equal(4, results.Select(direction => direction.X).Distinct().Count());
    }

    [Fact]
    public void TheLocationsBuiltForOneReadShareTheDirectionsOfCurvesThatRunTheSameWay()
    {
        var state = new RvtIO.Internal.ParsingState();
        RvtIO.Internal.CurveDriverData Line(double x, double[] direction) =>
            new() { OriginPoint = [x, 0, 0], DirectionVector = direction, EndParams = [0, 5] };
        var first = new Element();
        var second = new Element();
        var other = new Element();

        RvtIO.Parsing.ElementBuilder.SetLocationCurve(first, Line(0, [1, 0, 0]), state.Directions);
        RvtIO.Parsing.ElementBuilder.SetLocationCurve(second, Line(7, [1, 0, 0]), state.Directions);
        RvtIO.Parsing.ElementBuilder.SetLocationCurve(other, Line(0, [0, 1, 0]), state.Directions);

        Assert.Same(first.Location!.Direction, second.Location!.Direction);
        Assert.NotSame(first.Location.Direction, other.Location!.Direction);
        Assert.Equal(new[] { 0.0, 1, 0 }, other.Location.Direction);
        Assert.Equal(new[] { 7.0, 0, 0 }, second.Location.StartPoint);
        Assert.Equal(new[] { 12.0, 0, 0 }, second.Location.EndPoint);
    }

    [Fact]
    public void TheGeometryOfAnElementShareItsPlacementsAndNormalsThroughTheStateOfTheRead()
    {
        var state = new RvtIO.Internal.ParsingState();
        RvtIO.Internal.GRepData Block()
        {
            var block = OwnWallPlanarBodyTests.Cube();
            block.InactiveFaces = [new() { SourceFace = 1, XVector = [0, 0, 1] }];
            block.Instances = [new() { SymbolElemId = 1, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 0, 0] }];
            return block;
        }
        var first = new Element();
        var second = new Element();

        RvtIO.Parsing.ElementBuilder.AttachGRepGeometry(first, Block(), state);
        RvtIO.Parsing.ElementBuilder.AttachGRepGeometry(second, Block(), state);

        Assert.Same(first.Geometry!.InactiveFaces![0].Normal, second.Geometry!.InactiveFaces![0].Normal);
        Assert.Same(first.Geometry.Instances![0].Transform, second.Geometry.Instances![0].Transform);
        Assert.Equal(2, first.Geometry.Instances[0].Transform[9]);
    }

    [Fact]
    public void JsonIsAnArrayOfNumbersAsItWasForAnArray()
    {
        var curve = new LocationCurve { Direction = [0.5, 0, -1] };

        string json = JsonSerializer.Serialize(curve);
        var back = JsonSerializer.Deserialize<LocationCurve>(json)!;
        string none = JsonSerializer.Serialize(new LocationCurve());

        Assert.Contains("\"Direction\":[0.5,0,-1]", json);
        Assert.Equal(new[] { 0.5, 0, -1 }, back.Direction);
        Assert.Contains("\"Direction\":null", none);
        Assert.Null(JsonSerializer.Deserialize<LocationCurve>(none)!.Direction);
    }

    [Fact]
    public void JsonOfAWrongShapeIsAnError()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LocationCurve>("{\"Direction\":[1,2]}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LocationCurve>("{\"Direction\":[1,2,3,4]}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LocationCurve>("{\"Direction\":5}"));
    }

    [Fact]
    public void TheNumbersGoThroughTheOptionsOfTheSerializerAsThoseOfAnArrayDo()
    {
        var named = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var curve = new LocationCurve { Direction = [double.NaN, double.PositiveInfinity, 1.5] };

        string json = JsonSerializer.Serialize(curve, named);
        var back = JsonSerializer.Deserialize<LocationCurve>(json, named)!;
        string quoted = JsonSerializer.Serialize(new LocationCurve { Direction = [1.5, 0, 0] },
            new JsonSerializerOptions { Converters = { new Quoted() } });

        Assert.Contains("\"Direction\":[\"NaN\",\"Infinity\",1.5]", json);
        Assert.True(double.IsNaN(back.Direction![0]));
        Assert.True(double.IsPositiveInfinity(back.Direction[1]));
        Assert.Equal(1.5, back.Direction[2]);
        Assert.ThrowsAny<ArgumentException>(() => JsonSerializer.Serialize(curve));
        Assert.Contains("\"Direction\":[\"1.5\",\"0\",\"0\"]", quoted);
    }

    private sealed class Quoted : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            double.Parse(reader.GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
