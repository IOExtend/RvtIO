using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace RvtIO;

/// <summary>The searches of <see cref="MemoryExtensions"/> for bytes. A runtime without vector instructions, such as the
/// WebAssembly of NativeAOT, compares one byte at a time there; these compare eight.</summary>
/// <remarks>In the namespace of the library, so its calls find these methods before those of <c>System</c>.</remarks>
internal static class ByteSearch
{
    private const ulong Ones = 0x0101010101010101, Lows = 0x7F7F7F7F7F7F7F7F, Highs = 0x8080808080808080;

    /// <summary>Whether <see cref="Word"/> is the fastest way to look at bytes, and gives them in their order.</summary>
    internal static bool ByWords => !Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian;

    public static int IndexOf(this ReadOnlySpan<byte> data, byte value) =>
        ByWords ? IndexOfWords(data, value) : MemoryExtensions.IndexOf(data, value);

    public static int IndexOf(this ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern) =>
        ByWords ? IndexOfWords(data, pattern) : MemoryExtensions.IndexOf(data, pattern);

    public static int IndexOfAny(this ReadOnlySpan<byte> data, byte value0, byte value1) =>
        ByWords ? IndexOfAnyWords(data, value0, value1, value1) : MemoryExtensions.IndexOfAny(data, value0, value1);

    public static int IndexOfAny(this ReadOnlySpan<byte> data, byte value0, byte value1, byte value2) =>
        ByWords ? IndexOfAnyWords(data, value0, value1, value2) : MemoryExtensions.IndexOfAny(data, value0, value1, value2);

    public static int IndexOfAnyInRange(this ReadOnlySpan<byte> data, byte low, byte high) =>
        ByWords && low <= high && high - low < 0x80
            ? IndexOfRangeWords(data, low, high) : MemoryExtensions.IndexOfAnyInRange(data, low, high);

    internal static int IndexOfWords(ReadOnlySpan<byte> data, byte value) => Find(data, new Any(value, value, value, Single: true));

    internal static int IndexOfAnyWords(ReadOnlySpan<byte> data, byte value0, byte value1, byte value2) =>
        Find(data, new Any(value0, value1, value2, Single: false));

    internal static int IndexOfRangeWords(ReadOnlySpan<byte> data, byte low, byte high) => Find(data, new Range(low, high));

    internal static int IndexOfWords(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
    {
        if (pattern.Length < 2) return pattern.IsEmpty ? 0 : IndexOfWords(data, pattern[0]);
        // Zeros and 0xFF fill much of a Revit stream. Another byte of the pattern leaves fewer places to compare.
        int rare = 0;
        while (rare < pattern.Length && pattern[rare] is 0 or 0xFF) rare++;
        if (rare == pattern.Length) rare = 0;
        int last = pattern.Length - 1;
        ulong rareBytes = pattern[rare] * Ones, lastBytes = pattern[last] * Ones;
        ref byte first = ref MemoryMarshal.GetReference(data);
        int start = 0;
        for (; start <= data.Length - pattern.Length - 7; start += 8)
        {
            ulong differences = (Word(ref first, start + rare) ^ rareBytes) | (Word(ref first, start + last) ^ lastBytes);
            for (ulong matches = Zeros(differences); matches != 0; matches &= matches - 1)
            {
                int at = start + BitOperations.TrailingZeroCount(matches) / 8;
                if (data.Slice(at, pattern.Length).SequenceEqual(pattern)) return at;
            }
        }
        for (; start <= data.Length - pattern.Length; start++)
            if (data.Slice(start, pattern.Length).SequenceEqual(pattern)) return start;
        return -1;
    }

    private interface IMatcher
    {
        // The lowest high bit that is set marks the first matching byte. Bits above it can be wrong.
        ulong Matches(ulong word);
    }

    private readonly struct Any(byte value0, byte value1, byte value2, bool Single) : IMatcher
    {
        private readonly ulong bytes0 = value0 * Ones, bytes1 = value1 * Ones, bytes2 = value2 * Ones;
        private readonly bool single = Single;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong Matches(ulong word) => single ? Zeros(word ^ bytes0)
            : Zeros(word ^ bytes0) | Zeros(word ^ bytes1) | Zeros(word ^ bytes2);
    }

    private readonly struct Range(byte low, byte high) : IMatcher
    {
        private readonly ulong offset = (byte)-low * Ones, margin = (ulong)(0x7F - (high - low)) * Ones;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong Matches(ulong word)
        {
            // Subtract the lower bound from every byte without a carry into the next one.
            ulong distance = ((word & Lows) + (offset & Lows)) ^ ((word ^ offset) & Highs);
            return ~(((distance & Lows) + margin) | distance) & Highs;
        }
    }

    private static int Find<T>(ReadOnlySpan<byte> data, T matcher) where T : struct, IMatcher
    {
        ref byte first = ref MemoryMarshal.GetReference(data);
        ulong matches;
        int at = 0;
        for (; at <= data.Length - 8; at += 8)
        {
            matches = matcher.Matches(Word(ref first, at));
            if (matches != 0) return at + BitOperations.TrailingZeroCount(matches) / 8;
        }
        if (at == data.Length) return -1;
        ulong rest = 0;
        for (int i = data.Length - 1; i >= at; i--) rest = rest << 8 | data[i];
        matches = matcher.Matches(rest) & ((1UL << 8 * (data.Length - at)) - 1);
        return matches == 0 ? -1 : at + BitOperations.TrailingZeroCount(matches) / 8;
    }

    /// <summary>The high bit of every byte that is zero, and no other bit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong ZeroBytes(ulong word) => ~(((word & Lows) + Lows) | word | Lows);

    /// <summary>The eight bytes from <paramref name="at"/> on. The caller checks the bounds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Word(ref byte first, int at) => Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref first, at));

    // Exact up to the first zero byte only, for one operation less.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Zeros(ulong word) => (word - Ones) & ~word & Highs;
}
