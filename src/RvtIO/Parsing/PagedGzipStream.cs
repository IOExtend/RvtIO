using System.Buffers.Binary;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip.Compression;
using OpenMcdf;

namespace RvtIO.Parsing;

/// <summary>
/// Exact decoder for the single gzip member streams of the Global and Formats storages: one
/// gzip member after an 8-byte prefix (Global streams) or at the start (Formats/Latest),
/// followed by unused trailing bytes.
///
/// A stream longer than one page carries a foreign 353-byte segment after every 64,896 bytes:
/// the segments start at stream offsets 64,896 + k * 65,249. Each one begins with a zero byte
/// followed by a byte whose low nibble is zero, like the removable segments of partition pages
/// (<see cref="ChunkDecompressor"/>). A short stream has no segment and is decoded unchanged.
/// A terminal page can use all the lanes of a full page with data bits in the segment marker.
/// The result is accepted only when the CRC-32 and length of the gzip trailer that follows the
/// deflate data match, so a wrong page rule yields no data rather than wrong data.
/// </summary>
internal static class PagedGzipStream
{
    internal const int PageDataLength = 64_896;
    internal const int SegmentLength = 353;
    internal const int PageStride = PageDataLength + SegmentLength;
    /// <summary>Length of the prefix before the gzip member of a Global stream.</summary>
    internal const int PrefixLength = 8;

    /// <summary>Decoded bytes of <paramref name="storageName"/>/<paramref name="streamName"/>,
    /// or null when the stream is missing or does not decode exactly.</summary>
    internal static byte[]? Read(RootStorage root, string storageName, string streamName) =>
        Read(root, storageName, streamName, out _);

    /// <summary>Decoded bytes of <paramref name="storageName"/>/<paramref name="streamName"/> with raw stream length,
    /// or null when the stream is missing or does not decode exactly.</summary>
    internal static byte[]? Read(RootStorage root, string storageName, string streamName, out long rawLength)
    {
        if (ReadCache.Current is { } cache && ReferenceEquals(cache.Root, root) && ReadCache.Keeps(storageName, streamName))
            return cache.Read(storageName, streamName, out rawLength);
        return ReadUncached(root, storageName, streamName, out rawLength);
    }

    private static byte[]? ReadUncached(RootStorage root, string storageName, string streamName, out long rawLength)
    {
        rawLength = 0;
        try
        {
            var storage = root.OpenStorage(storageName);
            using var stream = storage.OpenStream(streamName);
            rawLength = stream.Length;
            var raw = new byte[stream.Length];
            stream.ReadExactly(raw);
            return Decompress(raw);
        }
        catch (Exception exception) when (exception is IOException or FileNotFoundException
            or DirectoryNotFoundException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Keeps Formats/Latest and Global/Latest, which <see cref="PagedGzipStream.Read(RootStorage, string, string, out long)"/>
    /// decodes from one file while a read of that file runs, because the reader asks for these two several times. Every other stream
    /// is asked for once or twice and can be large (the content documents), so it is decoded as before and not held until the read
    /// ends. Each call gets its own copy, so a caller that changes its bytes changes nobody else's. The scope flows into the
    /// parallel work of the read.</summary>
    internal sealed class ReadCache : IDisposable
    {
        private static readonly AsyncLocal<ReadCache?> current = new();
        private readonly ReadCache? outer;
        private readonly Dictionary<(string Storage, string Stream), (byte[]? Bytes, long RawLength)> streams = new();

        private ReadCache(RootStorage root)
        {
            Root = root;
            outer = current.Value;
            current.Value = this;
        }

        internal static ReadCache? Current => current.Value;

        internal RootStorage Root { get; }

        /// <summary>Starts keeping the streams decoded from <paramref name="root"/> until the result is disposed.</summary>
        internal static ReadCache Use(RootStorage root) => new(root);

        /// <summary>Whether a read keeps this stream: the two schema and global streams that the reader decodes again and again.</summary>
        internal static bool Keeps(string storageName, string streamName) =>
            streamName == "Latest" && (storageName == "Formats" || storageName == "Global");

        internal byte[]? Read(string storageName, string streamName, out long rawLength)
        {
            (byte[]? Bytes, long RawLength) entry;
            lock (streams)
            {
                if (!streams.TryGetValue((storageName, streamName), out entry))
                {
                    byte[]? bytes = ReadUncached(Root, storageName, streamName, out long length);
                    streams[(storageName, streamName)] = entry = (bytes, length);
                }
            }
            rawLength = entry.RawLength;
            return (byte[]?)entry.Bytes?.Clone();
        }

        public void Dispose() => current.Value = outer;
    }

    /// <summary>Inflates the gzip member once every page segment is removed. Null when a
    /// segment is malformed, no deflate gzip header starts at offset 0 or 8, or the member does
    /// not match its own CRC-32 and length.</summary>
    internal static byte[]? Decompress(byte[] raw)
    {
        // A terminal page can put padding at the expected segment marker. The gzip CRC-32 and
        // length still prove the member is complete when the tail-tolerant removal is used.
        // Both possible header positions precede the first page segment.
        int start = IsGzipHeader(raw, 0) ? 0 : IsGzipHeader(raw, PrefixLength) ? PrefixLength : -1;
        if (start < 0) return null;
        byte[]? body = RemoveSegments(raw) ?? RemoveSegments(raw, tolerateTail: true);
        return body == null ? null : InflateMember(body, start);
    }

    /// <summary>Inflates one gzip member and requires its CRC-32 and length trailer right after the deflate data.
    /// GZipStream cannot be used: it does not fail on a member cut before the trailer.</summary>
    internal static byte[]? InflateMember(byte[] body, int start)
    {
        if (start < 0 || start > body.Length - 18 || !IsGzipHeader(body, start)) return null;
        int deflateStart = HeaderEnd(body, start);
        if (deflateStart < 0) return null;
        var inflater = new Inflater(noHeader: true);
        inflater.SetInput(body, deflateStart, body.Length - deflateStart);
        // A member can have padding after the trailer. Keep the decoded blocks
        // until the inflater has located it, without resizing a contiguous stream.
        const int blockSize = 81_920;
        var blocks = new List<byte[]>();
        var crc = new Crc32();
        int length = 0;
        try
        {
            while (!inflater.IsFinished)
            {
                var block = GC.AllocateUninitializedArray<byte>(blockSize);
                int filled = 0;
                while (filled < block.Length && !inflater.IsFinished)
                {
                    int count = inflater.Inflate(block, filled, block.Length - filled);
                    if (count == 0 && (inflater.IsNeedingInput || inflater.IsNeedingDictionary)) return null;
                    filled += count;
                }
                if (filled == 0) break;
                if (filled > Array.MaxLength - length) throw new IOException("Stream was too long.");
                length += filled;
                crc.Update(new ArraySegment<byte>(block, 0, filled));
                blocks.Add(block);
            }
        }
        // the inflater indexes its code tables with unchecked lengths of a corrupt dynamic header
        catch (Exception exception) when (exception is SharpZipBaseException or IndexOutOfRangeException)
        {
            return null;
        }
        int trailer = deflateStart + (int)inflater.TotalIn;
        if (trailer > body.Length - 8
            || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(trailer)) != (uint)crc.Value
            || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(trailer + 4)) != (uint)length)
            return null;

        if (length == blockSize) return blocks[0];
        var decoded = GC.AllocateUninitializedArray<byte>(length);
        int offset = 0;
        foreach (var block in blocks)
        {
            int count = Math.Min(length - offset, block.Length);
            block.AsSpan(0, count).CopyTo(decoded.AsSpan(offset));
            offset += count;
        }
        return decoded;
    }

    /// <summary>Offset of the deflate data after the gzip header (RFC 1952), or -1 when the header is cut,
    /// sets a reserved flag or carries a header CRC-16 that does not match.</summary>
    private static int HeaderEnd(byte[] data, int start)
    {
        int flags = data[start + 3], at = start + 10;
        if ((flags & 0xE0) != 0) return -1;
        if ((flags & 4) != 0)
        {
            if (at + 2 > data.Length) return -1;
            at += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        }
        foreach (int bit in new[] { 8, 16 })
        {
            if ((flags & bit) == 0) continue;
            while (at < data.Length && data[at] != 0) at++;
            at++;
        }
        if ((flags & 2) != 0)
        {
            if (at + 2 > data.Length) return -1;
            var crc = new Crc32();
            crc.Update(data.AsSpan(start, at - start).ToArray());
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) != (ushort)crc.Value) return -1;
            at += 2;
        }
        return at <= data.Length ? at : -1;
    }

    private static bool IsGzipHeader(byte[] data, int offset) =>
        data.Length >= offset + 18
        && data[offset] == 0x1F && data[offset + 1] == 0x8B && data[offset + 2] == 0x08;

    /// <summary>True when a whole segment lies at <paramref name="start"/> of <paramref name="raw"/> and starts with its tag: a zero byte,
    /// then a byte whose low nibble is zero. The one rule behind every reader of the page segments.</summary>
    internal static bool HoldsSegment(ReadOnlySpan<byte> raw, long start) =>
        start + SegmentLength <= raw.Length && raw[(int)start] == 0 && (raw[(int)start + 1] & 0x0F) == 0;

    /// <summary>The stream without its page segments, or null when a segment position does
    /// not hold a segment (wrong tag, or the stream ends inside one). With <paramref name="tolerateTail"/>,
    /// an exact-length terminal page can be trimmed at the segment position without a segment marker.
    /// After a verified segment, any shorter tail without a segment is kept unchanged.</summary>
    internal static byte[]? RemoveSegments(byte[] raw, bool tolerateTail = false)
    {
        // Validate before allocating. A tolerant read keeps the entire tail
        // after the last valid page, except an exact terminal segment.
        int pages = 0;
        for (long segment = PageDataLength; segment < raw.Length; segment += PageStride)
        {
            if (!HoldsSegment(raw, segment))
            {
                if (!tolerateTail) return null;
                if (raw.Length - segment == SegmentLength) pages++;
                else if (pages == 0) return null;
                break;
            }
            pages++;
        }
        var body = GC.AllocateUninitializedArray<byte>(raw.Length - pages * SegmentLength);
        for (int i = 0; i < pages; i++)
            raw.AsSpan(i * PageStride, PageDataLength).CopyTo(body.AsSpan(i * PageDataLength));
        raw.AsSpan(pages * PageStride).CopyTo(body.AsSpan(pages * PageDataLength));
        return body;
    }
}
