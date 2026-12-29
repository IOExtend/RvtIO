using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RvtIO.Internal;

/// <summary>
/// Reads numbers from byte arrays in the host's byte order, like <see cref="BitConverter"/>,
/// for loops that read at many offsets.
/// </summary>
/// <remarks>
/// Mono's ahead-of-time compiler for WebAssembly does not inline <see cref="BitConverter"/>
/// methods into this assembly, so every read in a scanning loop becomes a call. These methods
/// inline, and they throw an <see cref="ArgumentException"/> for a null array or an offset outside
/// the array, as <see cref="BitConverter"/> does.
/// </remarks>
internal static class LittleEndianBytes
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort U16(byte[] data, int offset)
    {
        Check(data, offset, sizeof(ushort));
        return Unsafe.ReadUnaligned<ushort>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int I32(byte[] data, int offset)
    {
        Check(data, offset, sizeof(int));
        return Unsafe.ReadUnaligned<int>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint U32(byte[] data, int offset)
    {
        Check(data, offset, sizeof(uint));
        return Unsafe.ReadUnaligned<uint>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64(byte[] data, int offset)
    {
        Check(data, offset, sizeof(long));
        return Unsafe.ReadUnaligned<long>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong U64(byte[] data, int offset)
    {
        Check(data, offset, sizeof(ulong));
        return Unsafe.ReadUnaligned<ulong>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float F32(byte[] data, int offset)
    {
        Check(data, offset, sizeof(float));
        return Unsafe.ReadUnaligned<float>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double F64(byte[] data, int offset)
    {
        Check(data, offset, sizeof(double));
        return Unsafe.ReadUnaligned<double>(ref data[offset]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Check(byte[] data, int offset, int size)
    {
        if (data is null) ThrowNull();
        if (offset < 0 || offset > data.Length - size) ThrowOutOfRange(offset);
    }

    [DoesNotReturn]
    private static void ThrowNull() => throw new ArgumentNullException("value");

    private static void ThrowOutOfRange(int offset) =>
        throw new ArgumentOutOfRangeException(nameof(offset), offset, "The read runs past the end of the array.");
}
