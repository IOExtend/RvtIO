using System.IO.Compression;

namespace RvtIO.Writing;

/// <summary>
/// Writer of the single gzip member that the Formats/Latest and Global streams hold: the 10 header bytes of the files
/// (no name, no comment, no extra field, no time stamp, operating system byte 0x0B), the raw deflate data, then the CRC-32 and
/// the length of the data modulo 2^32. The deflate encoder is free; the bytes it produces can differ between runtimes, so a
/// caller must not depend on them.
/// </summary>
internal static class GzipMember
{
    /// <summary>Length of the member header.</summary>
    internal const int HeaderLength = 10;

    private static readonly byte[] Header = [0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0B];

    // One final block with no data (fixed Huffman code, end of block only).
    private static readonly byte[] EmptyDeflate = [0x03, 0x00];

    /// <summary>The gzip member that inflates to <paramref name="data"/>.</summary>
    internal static byte[] Write(ReadOnlySpan<byte> data, CompressionLevel compression = CompressionLevel.SmallestSize)
    {
        if (data.IsEmpty)
        {
            // Some runtimes omit the member entirely when no input is written.
            var empty = new byte[HeaderLength + EmptyDeflate.Length + 8];
            Header.CopyTo(empty, 0);
            EmptyDeflate.CopyTo(empty, HeaderLength);
            return empty;
        }

        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, compression, leaveOpen: true))
            gzip.Write(data);
        var member = stream.ToArray();
        // GZipStream computes the trailer while writing. Use the RVT header in place of the runtime's header.
        Header.CopyTo(member, 0);
        return member;
    }
}
