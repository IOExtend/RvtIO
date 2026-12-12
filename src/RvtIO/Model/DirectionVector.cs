using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RvtIO.Model;

/// <summary>The three numbers of a direction (see <see cref="LocationCurve.Direction"/>). They are fixed when the object is made
/// and never change, so one object can be the direction of many curves: a model holds very many straight curves and most of them
/// run in a few thousand directions that repeat. The object holds the numbers itself, with no array.</summary>
[JsonConverter(typeof(DirectionVectorJsonConverter))]
[CollectionBuilder(typeof(DirectionVector), nameof(Create))]
public sealed class DirectionVector : IReadOnlyList<double>, IEquatable<DirectionVector>
{
    private readonly double _x, _y, _z;

    /// <summary>The direction of the given numbers.</summary>
    public DirectionVector(double x, double y, double z)
    {
        _x = x;
        _y = y;
        _z = z;
    }

    /// <summary>The direction of the three numbers of <paramref name="values"/>, which are copied.</summary>
    /// <exception cref="ArgumentException"><paramref name="values"/> does not hold three numbers.</exception>
    public DirectionVector(ReadOnlySpan<double> values)
        : this(values.Length == 3 ? values[0] : throw TooFew(values.Length), values[1], values[2])
    {
    }

    /// <summary>The direction of the given numbers (the target of a collection expression).</summary>
    /// <exception cref="ArgumentException"><paramref name="values"/> does not hold three numbers.</exception>
    public static DirectionVector Create(ReadOnlySpan<double> values) => new(values);

    private static ArgumentException TooFew(int length) =>
        new($"A direction holds three numbers, not {length}.", "values");

    /// <summary>The direction of the numbers of <paramref name="values"/>, which are copied; null is null.</summary>
    /// <exception cref="ArgumentException"><paramref name="values"/> does not hold three numbers.</exception>
    [return: NotNullIfNotNull(nameof(values))]
    public static implicit operator DirectionVector?(double[]? values) => values == null ? null : new DirectionVector(values.AsSpan());

    /// <summary>The first number.</summary>
    public double X => _x;

    /// <summary>The second number.</summary>
    public double Y => _y;

    /// <summary>The third number.</summary>
    public double Z => _z;

    /// <summary>The number of numbers: three.</summary>
    public int Length => 3;

    int IReadOnlyCollection<double>.Count => 3;

    /// <summary>The number at <paramref name="index"/>, 0 to 2.</summary>
    public double this[int index] => index switch
    {
        0 => _x,
        1 => _y,
        2 => _z,
        _ => throw new IndexOutOfRangeException(),
    };

    /// <summary>A copy of the numbers that the caller may change.</summary>
    public double[] ToArray() => [_x, _y, _z];

    /// <summary>The direction with the number at <paramref name="index"/> replaced by <paramref name="value"/>; this one is not changed.</summary>
    public DirectionVector With(int index, double value) => index switch
    {
        0 => new DirectionVector(value, _y, _z),
        1 => new DirectionVector(_x, value, _z),
        2 => new DirectionVector(_x, _y, value),
        _ => throw new IndexOutOfRangeException(),
    };

    /// <summary>Whether the numbers are the same, bit for bit.</summary>
    public bool Equals(DirectionVector? other) =>
        other != null && (ReferenceEquals(this, other) || Bits(_x) == Bits(other._x) && Bits(_y) == Bits(other._y) && Bits(_z) == Bits(other._z));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is DirectionVector other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Bits(_x), Bits(_y), Bits(_z));

    private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    /// <inheritdoc/>
    public IEnumerator<double> GetEnumerator()
    {
        yield return _x;
        yield return _y;
        yield return _z;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The same object for the same numbers: a pool one read of a file keeps, so that the curves that run in the same
    /// direction share one object. Safe to use from several threads.</summary>
    internal sealed class Pool
    {
        private readonly ConcurrentDictionary<DirectionVector, DirectionVector> _pool = new();

        /// <summary>The pooled direction of the given numbers.</summary>
        public DirectionVector Share(double x, double y, double z)
        {
            var candidate = new DirectionVector(x, y, z);
            return _pool.GetOrAdd(candidate, candidate);
        }

        /// <summary>The pooled direction of the three numbers of <paramref name="values"/>.</summary>
        public DirectionVector Share(ReadOnlySpan<double> values) =>
            values.Length == 3 ? Share(values[0], values[1], values[2]) : throw TooFew(values.Length);
    }

    private sealed class DirectionVectorJsonConverter : JsonConverter<DirectionVector>
    {
        public override DirectionVector? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A direction is an array of three numbers.");
            // The numbers go through the options of the caller (named literals of a non-finite number, the shortest form of a
            // number), as they did when the direction was a double[].
            var values = JsonSerializer.Deserialize<double[]>(ref reader, options)!;
            if (values.Length != 3) throw new JsonException($"A direction is an array of three numbers, not {values.Length}.");
            return new DirectionVector(values[0], values[1], values[2]);
        }

        public override void Write(Utf8JsonWriter writer, DirectionVector value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
}
