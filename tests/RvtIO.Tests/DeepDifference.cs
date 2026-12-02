using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RvtIO.Tests;

/// <summary>The first difference between two object graphs, field by field: numbers by their bits, lists and arrays in order,
/// every instance field of the types of this library (so that no getter runs and nothing lazy is built). Delegates, lazy values,
/// the place a block was decoded from and the fields named to be ignored are not compared. Null when the graphs are the same.</summary>
internal static class DeepDifference
{
    internal static string? Of(object? expected, object? actual, params string[] ignore) =>
        Of(expected, actual, "", 14, new HashSet<(object, object)>(PairComparer.Instance), ignore);

    private static string? Of(object? a, object? b, string path, int depth, HashSet<(object, object)> seen, string[] ignore)
    {
        if (ReferenceEquals(a, b)) return null;
        if (a == null || b == null) return $"{path}: {(a == null ? "null" : "value")} against {(b == null ? "null" : "value")}";
        var type = a.GetType();
        if (type != b.GetType()) return $"{path}: {type.Name} against {b.GetType().Name}";
        if (a is double x) return BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits((double)b) ? null : $"{path}: {x:R} against {(double)b:R}";
        if (a is float f) return BitConverter.SingleToInt32Bits(f) == BitConverter.SingleToInt32Bits((float)b) ? null : $"{path}: {f:R} against {(float)b:R}";
        if (type.IsPrimitive || type.IsEnum || a is string || a is decimal) return a.Equals(b) ? null : $"{path}: {a} against {b}";
        if (a is Delegate || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Lazy<>)) return null;
        if (depth == 0) return $"{path}: deeper than the comparison goes";
        if (!type.IsValueType && !seen.Add((a, b))) return null;
        if (a is IDictionary dictionaryA)
        {
            var dictionaryB = (IDictionary)b;
            if (dictionaryA.Count != dictionaryB.Count) return $"{path}: {dictionaryA.Count} entries against {dictionaryB.Count}";
            foreach (DictionaryEntry entry in dictionaryA)
            {
                if (!dictionaryB.Contains(entry.Key)) return $"{path}[{entry.Key}]: missing";
                if (Of(entry.Value, dictionaryB[entry.Key], $"{path}[{entry.Key}]", depth - 1, seen, ignore) is { } inEntry) return inEntry;
            }
            return null;
        }
        if (a is IEnumerable sequenceA)
        {
            var itemsA = sequenceA.Cast<object?>().ToList();
            var itemsB = ((IEnumerable)b).Cast<object?>().ToList();
            if (itemsA.Count != itemsB.Count) return $"{path}: {itemsA.Count} items against {itemsB.Count}";
            for (int i = 0; i < itemsA.Count; i++)
                if (Of(itemsA[i], itemsB[i], $"{path}[{i}]", depth - 1, seen, ignore) is { } inItem) return inItem;
            return null;
        }
        if (a is ITuple tupleA)
        {
            var tupleB = (ITuple)b;
            for (int i = 0; i < tupleA.Length; i++)
                if (Of(tupleA[i], tupleB[i], $"{path}.Item{i + 1}", depth - 1, seen, ignore) is { } inItem) return inItem;
            return null;
        }
        if (type.Assembly != typeof(RvtDocument).Assembly) return a.Equals(b) ? null : $"{path}: {a} against {b}";
        for (var declaring = type; declaring != null && declaring != typeof(object); declaring = declaring.BaseType)
            foreach (var field in declaring.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                string name = field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>')] : field.Name;
                if (name == "Source" || ignore.Contains(name)) continue;
                if (Of(field.GetValue(a), field.GetValue(b), $"{path}.{name}", depth - 1, seen, ignore) is { } inField) return inField;
            }
        return null;
    }

    private sealed class PairComparer : IEqualityComparer<(object, object)>
    {
        internal static readonly PairComparer Instance = new();
        public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);
        public int GetHashCode((object, object) pair) => HashCode.Combine(RuntimeHelpers.GetHashCode(pair.Item1), RuntimeHelpers.GetHashCode(pair.Item2));
    }
}
