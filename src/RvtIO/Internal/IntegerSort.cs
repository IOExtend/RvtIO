using System.Numerics;
using System.Runtime.InteropServices;

namespace RvtIO.Internal;

/// <summary>Ascending in-place sorts of integers and doubles, and the search of a sorted run of integers.</summary>
/// <remarks>
/// <para><see cref="Array.Sort{T}(T[])"/>, <see cref="List{T}.Sort()"/> and <see cref="Array.BinarySearch{T}(T[], T)"/> reach an
/// integer element type through a helper the runtime makes by reflection. The browser runtime cannot compile that helper ahead of
/// time and runs it in its interpreter, several times slower than the code around it. These are called directly.</para>
/// <para>Two equal integers cannot be told apart, so any ascending order of the same values is the order the library gives.</para>
/// </remarks>
internal static class IntegerSort
{
    private const int InsertionLimit = 16;

    public static void Sort<T>(List<T> list) where T : struct, IBinaryInteger<T> => Sort(CollectionsMarshal.AsSpan(list));

    public static void Sort<T>(Span<T> keys) where T : struct, IBinaryInteger<T>
    {
        if (keys.Length < 2) return;
        // past this depth the partitions are badly unbalanced; heap sort bounds the time
        int depth = 2 * (BitOperations.Log2((uint)keys.Length) + 1);
        Sort(keys, depth);
    }

    /// <summary>Sorts <paramref name="list"/> ascending in the order <see cref="List{T}.Sort()"/> gives.</summary>
    /// <remarks>Without NaN, and without both a negative and a positive zero, two doubles that compare equal have the same bits, so
    /// any ascending order is the library's. A list with either of those goes to the library sort, which orders them its own way.</remarks>
    public static void Sort(List<double> list)
    {
        var keys = CollectionsMarshal.AsSpan(list);
        bool negativeZero = false, positiveZero = false;
        foreach (double value in keys)
        {
            if (double.IsNaN(value))
            {
                list.Sort();
                return;
            }
            if (value == 0)
            {
                if (double.IsNegative(value)) negativeZero = true;
                else positiveZero = true;
            }
        }
        if (negativeZero && positiveZero)
        {
            list.Sort();
            return;
        }
        if (keys.Length < 2) return;
        Sort(keys, 2 * (BitOperations.Log2((uint)keys.Length) + 1));
    }

    private static void Sort<T>(Span<T> keys, int depth) where T : struct, IComparisonOperators<T, T, bool>
    {
        while (keys.Length > InsertionLimit)
        {
            if (depth-- == 0)
            {
                HeapSort(keys);
                return;
            }
            int split = Partition(keys);
            // the smaller side recursively, the larger in the loop, so the stack stays logarithmic
            if (split < keys.Length - split)
            {
                Sort(keys[..split], depth);
                keys = keys[(split + 1)..];
            }
            else
            {
                Sort(keys[(split + 1)..], depth);
                keys = keys[..split];
            }
        }
        InsertionSort(keys);
    }

    // Median of three as the pivot; returns where the pivot ends, everything before it not greater, everything after not smaller.
    private static int Partition<T>(Span<T> keys) where T : struct, IComparisonOperators<T, T, bool>
    {
        int hi = keys.Length - 1, middle = hi >> 1;
        if (keys[middle] < keys[0]) (keys[0], keys[middle]) = (keys[middle], keys[0]);
        if (keys[hi] < keys[0]) (keys[0], keys[hi]) = (keys[hi], keys[0]);
        if (keys[hi] < keys[middle]) (keys[middle], keys[hi]) = (keys[hi], keys[middle]);
        T pivot = keys[middle];
        (keys[middle], keys[hi - 1]) = (keys[hi - 1], keys[middle]);
        int left = 0, right = hi - 1;
        while (true)
        {
            while (keys[++left] < pivot) { }
            while (pivot < keys[--right]) { }
            if (left >= right) break;
            (keys[left], keys[right]) = (keys[right], keys[left]);
        }
        (keys[left], keys[hi - 1]) = (keys[hi - 1], keys[left]);
        return left;
    }

    private static void InsertionSort<T>(Span<T> keys) where T : struct, IComparisonOperators<T, T, bool>
    {
        for (int i = 1; i < keys.Length; i++)
        {
            T key = keys[i];
            int j = i - 1;
            while (j >= 0 && key < keys[j])
            {
                keys[j + 1] = keys[j];
                j--;
            }
            keys[j + 1] = key;
        }
    }

    private static void HeapSort<T>(Span<T> keys) where T : struct, IComparisonOperators<T, T, bool>
    {
        int n = keys.Length;
        for (int i = n / 2 - 1; i >= 0; i--) SiftDown(keys, i, n);
        for (int end = n - 1; end > 0; end--)
        {
            (keys[0], keys[end]) = (keys[end], keys[0]);
            SiftDown(keys, 0, end);
        }
    }

    private static void SiftDown<T>(Span<T> keys, int root, int n) where T : struct, IComparisonOperators<T, T, bool>
    {
        T value = keys[root];
        while (true)
        {
            int child = 2 * root + 1;
            if (child >= n) break;
            if (child + 1 < n && keys[child] < keys[child + 1]) child++;
            if (!(value < keys[child])) break;
            keys[root] = keys[child];
            root = child;
        }
        keys[root] = value;
    }

    /// <summary>The items in ascending order of their key, items of equal key in their order: what
    /// <c>OrderBy(key)</c> gives, by an integer sort of (key, position) pairs.</summary>
    public static List<T> OrderBy<T>(IReadOnlyList<T> items, Func<T, int> key)
    {
        var order = new long[items.Count];
        for (int index = 0; index < order.Length; index++)
            order[index] = ((long)key(items[index]) << 32) | (uint)index;
        Sort<long>(order);
        var sorted = new List<T>(order.Length);
        foreach (long entry in order) sorted.Add(items[(int)(uint)entry]);
        return sorted;
    }

    /// <summary>The index of <paramref name="value"/> in the ascending <paramref name="keys"/>, or the bitwise complement of the
    /// index of the first greater key: the result <see cref="Array.BinarySearch{T}(T[], T)"/> gives, with the same probes, so the
    /// same index among equal keys.</summary>
    public static int BinarySearch<T>(ReadOnlySpan<T> keys, T value) where T : struct, IBinaryInteger<T>
    {
        int lo = 0, hi = keys.Length - 1;
        while (lo <= hi)
        {
            int i = lo + ((hi - lo) >> 1);
            T key = keys[i];
            if (key == value) return i;
            if (key < value) lo = i + 1;
            else hi = i - 1;
        }
        return ~lo;
    }
}
