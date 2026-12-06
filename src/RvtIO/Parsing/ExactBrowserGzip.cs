#if RVTIO_EXACT_ZLIB
using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

internal static class ExactBrowserGzip
{
    internal const int BufferSize = 132 * 1024;

    internal static bool Enabled { get; } = OperatingSystem.IsBrowser()
        && Environment.GetEnvironmentVariable("RVTIO_EXACT_ZLIB") != "0";

    internal static unsafe bool TryInflate(ReadOnlySpan<byte> member, Span<byte> output, uint expectedLength)
    {
        if (expectedLength > output.Length) return false;
        fixed (byte* inputPointer = member)
        fixed (byte* outputPointer = output)
            return InflateMember(inputPointer, (uint)member.Length, outputPointer, expectedLength) == 1;
    }

    [DllImport("RvtInflateMember", EntryPoint = "rvtio_inflate_member")]
    private static extern unsafe int InflateMember(byte* input, uint inputLength, byte* output, uint outputLength);
}
#endif
