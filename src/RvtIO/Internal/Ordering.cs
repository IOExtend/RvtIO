namespace RvtIO.Internal;

/// <summary>Sorts in place, in ascending order of <see cref="IComparable{T}"/>.</summary>
/// <remarks>Gives what <c>Span.Sort</c> gives for values whose equal ones cannot be told apart, such as integers. It is here
/// because a browser runtime that is compiled ahead of time holds no compiled sort of the library for a value type the
/// library meets only at run time, and runs that sort in its interpreter; this one is compiled for every type it is called
/// with.</remarks>
internal static class Ordering
{
    // below this an insertion sort is the faster one; the lists sorted here are mostly shorter
    private const int InsertionLimit = 24;

    internal static void Ascending<T>(Span<T> values) where T : IComparable<T>
    {
        if (values.Length <= InsertionLimit)
        {
            for (int i = 1; i < values.Length; i++)
            {
                T value = values[i];
                int j = i - 1;
                for (; j >= 0 && values[j].CompareTo(value) > 0; j--) values[j + 1] = values[j];
                values[j + 1] = value;
            }
            return;
        }
        // a heap sort: no recursion, and the same bound whatever order the values come in
        for (int root = values.Length / 2 - 1; root >= 0; root--) SiftDown(values, root, values.Length);
        for (int end = values.Length - 1; end > 0; end--)
        {
            (values[0], values[end]) = (values[end], values[0]);
            SiftDown(values, 0, end);
        }
    }

    private static void SiftDown<T>(Span<T> values, int root, int count) where T : IComparable<T>
    {
        while (true)
        {
            int child = 2 * root + 1;
            if (child >= count) return;
            if (child + 1 < count && values[child].CompareTo(values[child + 1]) < 0) child++;
            if (values[root].CompareTo(values[child]) >= 0) return;
            (values[root], values[child]) = (values[child], values[root]);
            root = child;
        }
    }
}
