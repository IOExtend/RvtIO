using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RvtIO.Model;

/// <summary>The numbers of the placement of an instance (see <see cref="GeoInstance.Transform"/>). They are fixed when the object is
/// made and never change, so one object can be the placement of many instances: a model places very many symbols and most
/// of them stand in a few hundred positions or turns that repeat.</summary>
[JsonConverter(typeof(PlacementMatrixJsonConverter))]
[CollectionBuilder(typeof(PlacementMatrix), nameof(Create))]
public sealed class PlacementMatrix : IReadOnlyList<double>, IEquatable<PlacementMatrix>
{
    private static readonly PlacementMatrix Empty12 = Own(new double[12]);

    private readonly double[] _values;

    private PlacementMatrix(double[] ownValues, bool _) => _values = ownValues;

    /// <summary>The placement of the given numbers, which are copied.</summary>
    public PlacementMatrix(ReadOnlySpan<double> values) => _values = values.ToArray();

    /// <summary>The placement that holds <paramref name="ownValues"/> itself: nobody else may keep or change the array.</summary>
    private static PlacementMatrix Own(double[] ownValues) => new(ownValues, false);

    /// <summary>The placement with twelve zeros.</summary>
    public static PlacementMatrix Zero => Empty12;

    /// <summary>The placement of the given numbers (the target of a collection expression).</summary>
    public static PlacementMatrix Create(ReadOnlySpan<double> values) => new(values);

    /// <summary>The placement of the numbers of <paramref name="values"/>, which are copied; null is null.</summary>
    [return: NotNullIfNotNull(nameof(values))]
    public static implicit operator PlacementMatrix?(double[]? values) => values == null ? null : new PlacementMatrix(values.AsSpan());

    /// <summary>The numbers, for reading, without a copy.</summary>
    public static implicit operator ReadOnlySpan<double>(PlacementMatrix matrix) => matrix._values;

    /// <summary>The number of numbers (12 for a complete placement).</summary>
    public int Length => _values.Length;

    int IReadOnlyCollection<double>.Count => _values.Length;

    /// <summary>The number at <paramref name="index"/>.</summary>
    public double this[int index] => _values[index];

    /// <summary>The numbers, for reading, without a copy.</summary>
    public ReadOnlySpan<double> AsSpan() => _values;

    /// <summary>A copy of the numbers that the caller may change.</summary>
    public double[] ToArray() => (double[])_values.Clone();

    /// <summary>The placement with the number at <paramref name="index"/> replaced by <paramref name="value"/>; this one is not changed.</summary>
    public PlacementMatrix With(int index, double value)
    {
        var copy = ToArray();
        copy[index] = value;
        return Own(copy);
    }

    /// <summary>Whether the numbers are the same, bit for bit.</summary>
    public bool Equals(PlacementMatrix? other) => other != null && (ReferenceEquals(this, other) || Content.Same(_values, other._values));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PlacementMatrix other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Content.Hash(_values);

    /// <inheritdoc/>
    public IEnumerator<double> GetEnumerator() => ((IEnumerable<double>)_values).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _values.GetEnumerator();

    /// <summary>The same object for the same numbers: a pool one read of a file keeps, so that the instances that stand at the
    /// same place share one placement. Safe to use from several threads.</summary>
    internal sealed class Pool
    {
        private readonly ConcurrentDictionary<double[], PlacementMatrix> _pool = new(new Content());

        /// <summary>The pooled placement of <paramref name="values"/>, which are copied when the pool has none yet.</summary>
        public PlacementMatrix Share(ReadOnlySpan<double> values)
        {
            var key = values.ToArray();
            return _pool.GetOrAdd(key, static own => Own(own));
        }
    }

    private sealed class Content : IEqualityComparer<double[]>
    {
        public bool Equals(double[]? x, double[]? y) => ReferenceEquals(x, y) || (x != null && y != null && Same(x, y));

        public int GetHashCode(double[] values) => Hash(values);

        internal static bool Same(double[] x, double[] y) =>
            MemoryMarshal.AsBytes(x.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(y.AsSpan()));

        internal static int Hash(double[] values)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(values.AsSpan()));
            return hash.ToHashCode();
        }
    }

    private sealed class PlacementMatrixJsonConverter : JsonConverter<PlacementMatrix>
    {
        public override PlacementMatrix? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A placement is an array of numbers.");
            // The numbers go through the options of the caller (named literals of a non-finite number, the shortest form of a
            // number), as they did when the placement was a double[].
            return new PlacementMatrix(JsonSerializer.Deserialize<double[]>(ref reader, options)!);
        }

        public override void Write(Utf8JsonWriter writer, PlacementMatrix value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value._values, options);
    }
}
