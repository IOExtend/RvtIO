using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Result of <see cref="PageCodec.Verify"/>.</summary>
internal enum PageCheckStatus
{
    /// <summary>Every full page and the tail carry the expected check bytes.</summary>
    Valid,
    /// <summary>The check bytes of a full page do not match its payload.</summary>
    BadPage,
    /// <summary>The check bytes of the last, short page do not match its content.</summary>
    BadTail,
    /// <summary>The stored length of the last page fits none of the verified layouts.</summary>
    UnsupportedTail,
}

/// <summary>Status and a page index: the first bad page (the index of the last page for a bad or unsupported tail), or for
/// <see cref="PageCheckStatus.Valid"/> the number of full pages.</summary>
internal readonly record struct PageCheck(PageCheckStatus Status, int Page);

/// <summary>
/// Writer of the page layer of the paged streams (Partitions, Formats/Latest, Global): the layout that
/// <see cref="PagedGzipStream"/> reads, with the check bytes of every page.
///
/// A full page holds 64,896 payload bytes and 353 check bytes (65,249 bytes in all). Read as a little-endian bit string, a page
/// is split into D interleaved lanes: bit k belongs to lane k mod D. Each lane is a Hamming code of 2,047 bits with the generator
/// y^11 + y^9 + 1, holding 2,036 data bits and 11 parity bits. A full page has D = 255 lanes: its 519,168 payload bits and 12 zero
/// bits make the 2,036 data bits of each lane, and the 2,805 parity bits come next, followed by 7 zero bits. This is the cyclic
/// code with generator x^2805 + x^2295 + 1 (the lane generator in y = x^255).
///
/// Short pages use the first measured code whose lane capacity holds the content and its reserved bits. At 65 lanes the
/// code can omit low-order zeros, which still take part in the parity calculation. Larger lane counts use full-length lanes.
/// The long last-page form uses the smallest odd lane count that holds the content and two zero bytes of slack.
/// Unused data bits are written as zero. See <see cref="NaturalPadding"/> for empty or exact-full-page tails.
///
/// <see cref="PagedGzipStream"/> only looks at the first two bytes of the check bytes of a page and removes them; it does not read the
/// parity bits, so a flipped payload bit is found there only through the CRC of the gzip member. <see cref="Verify"/> checks the parity bits.
/// </summary>
internal static class PageCodec
{
    private const int LaneDataBits = 2_036;
    private const int ParityBitsPerLane = 11;
    private const int FullPageLanes = 255;
    private const int SlackBytes = 2;
    private const int ShortenedTailLanes = 65;
    private const int SmallestVerifiedTailSize = 82;

    // The lane limits and reserved bits follow the shapes measured on Revit-saved pages. Some reserved-bit counts
    // give identical shapes at the measured lengths. Each generator is y^ParityBits + y^Tap + 1.
    private static readonly (int ParityBits, int Tap, int MaxLanes, int ReservedBits)[] ShortTailCodes =
        [(4, 3, 77, 4), (5, 3, 79, 4), (6, 5, 77, 4), (7, 6, 85, 5), (9, 5, 81, 7), (11, 9, 65, 9)];

    /// <summary>Shortest content length encoded with the measured short-page codes.</summary>
    internal const int MinTailLength = 44;

    /// <summary>Longest last page (content bytes) written: a full page minus one byte.</summary>
    internal const int MaxTailLength = PagedGzipStream.PageDataLength - 1;

    /// <summary>Stored bytes of <paramref name="content"/> as a paged stream: full pages with their check bytes, then the last page.
    /// Throws <see cref="NotSupportedException"/> when the last page would be empty, shorter than <see cref="MinTailLength"/> or an
    /// exact page, which this codec does not write.</summary>
    internal static byte[] Encode(ReadOnlySpan<byte> content)
    {
        int tailLength = TailLength(content.Length);
        if (tailLength < MinTailLength || tailLength > MaxTailLength)
            throw new NotSupportedException(
                $"The last page would hold {tailLength} bytes; only {MinTailLength} to {MaxTailLength} bytes are written. " +
                "Append the zero bytes of NaturalPadding to the content first.");
        int pages = (content.Length - tailLength) / PagedGzipStream.PageDataLength;
        var (lanes, codeBits, parityBits, tap) = TailLayout(tailLength);
        var stored = new byte[checked(pages * PagedGzipStream.PageStride + (lanes * codeBits + 7) / 8)];
        for (int page = 0; page < pages; page++)
        {
            Span<byte> block = stored.AsSpan(page * PagedGzipStream.PageStride, PagedGzipStream.PageStride);
            content.Slice(page * PagedGzipStream.PageDataLength, PagedGzipStream.PageDataLength).CopyTo(block);
            Seal(block, FullPageLanes);
        }
        Span<byte> last = stored.AsSpan(pages * PagedGzipStream.PageStride);
        content[(pages * PagedGzipStream.PageDataLength)..].CopyTo(last);
        Seal(last, lanes, codeBits, parityBits, tap);
        return stored;
    }

    /// <summary><see cref="Encode"/> of the content followed by <see cref="NaturalPadding"/> zero bytes. A reader that stops at the
    /// end of a gzip member ignores the padding.</summary>
    internal static byte[] EncodePadded(ReadOnlySpan<byte> content)
    {
        int padding = NaturalPadding(content.Length);
        if (padding == 0) return Encode(content);
        var padded = new byte[checked(content.Length + padding)];
        content.CopyTo(padded);
        return Encode(padded);
    }

    /// <summary>Writes the same padded pages as <see cref="EncodePadded"/> with one page of working storage.</summary>
    internal sealed class PagedOutput(Stream output) : IDisposable
    {
        private readonly byte[] page = new byte[PagedGzipStream.PageStride];
        private readonly ContainerStreamHash hash = new();
        private int used;
        private long length;

        internal void Write(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                int take = Math.Min(bytes.Length, PagedGzipStream.PageDataLength - used);
                bytes[..take].CopyTo(page.AsSpan(used));
                used += take;
                bytes = bytes[take..];
                if (used == PagedGzipStream.PageDataLength)
                {
                    Seal(page, FullPageLanes);
                    WriteStored(page);
                    used = 0;
                }
            }
        }

        internal ContainerEntry Finish()
        {
            var (lanes, codeBits, parityBits, tap) = TailLayout(Math.Max(used, MinTailLength));
            int tailLength = (lanes * codeBits + 7) / 8;
            page.AsSpan(used, tailLength - used).Clear();
            var tail = page.AsSpan(0, tailLength);
            Seal(tail, lanes, codeBits, parityBits, tap);
            WriteStored(tail);
            return new ContainerEntry(true, length, hash.Finish());
        }

        private void WriteStored(ReadOnlySpan<byte> data)
        {
            output.Write(data);
            hash.Append(data);
            length += data.Length;
        }

        public void Dispose() => hash.Dispose();
    }

    internal static PageCheck VerifyStream(Stream stored)
    {
        stored.Position = 0;
        long remaining = stored.Length;
        var buffer = new byte[PagedGzipStream.PageStride];
        int page = 0;
        for (; remaining >= buffer.Length; page++, remaining -= buffer.Length)
        {
            stored.ReadExactly(buffer);
            if (!IsSealed(buffer, FullPageLanes))
                return new PageCheck(PageCheckStatus.BadPage, page);
        }
        var tail = buffer.AsSpan(0, (int)remaining);
        stored.ReadExactly(tail);
        return new PageCheck(Verify(tail).Status, page);
    }

    /// <summary>Number of zero bytes to append to content of this length so that <see cref="Encode"/> accepts it: 0 when the last
    /// page already holds <see cref="MinTailLength"/> to <see cref="MaxTailLength"/> bytes, otherwise enough to make it
    /// <see cref="MinTailLength"/> bytes.</summary>
    internal static int NaturalPadding(int contentLength)
    {
        int tail = TailLength(contentLength);
        return tail < MinTailLength ? MinTailLength - tail : tail > MaxTailLength ? MinTailLength : 0;
    }

    /// <summary>The 353 check bytes of one full page payload of 64,896 bytes.</summary>
    internal static byte[] FullPageTrailer(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PagedGzipStream.PageDataLength)
            throw new ArgumentException($"A page holds {PagedGzipStream.PageDataLength} payload bytes.", nameof(payload));
        var block = new byte[PagedGzipStream.PageStride];
        payload.CopyTo(block);
        Seal(block, FullPageLanes);
        return block[PagedGzipStream.PageDataLength..];
    }

    /// <summary>Checks the check bytes of every full page and of the last page of a stored stream, without correcting anything.
    /// A stream that ends right after a full page is valid when that page is. The first bad page is reported.</summary>
    internal static PageCheck Verify(ReadOnlySpan<byte> stored)
    {
        int page = 0, at = 0;
        for (; stored.Length - at >= PagedGzipStream.PageStride; at += PagedGzipStream.PageStride, page++)
            if (!IsSealed(stored.Slice(at, PagedGzipStream.PageStride), FullPageLanes))
                return new PageCheck(PageCheckStatus.BadPage, page);
        int rest = stored.Length - at;
        if (rest == 0) return new PageCheck(PageCheckStatus.Valid, page);
        int lanes = LanesOfStoredTail(rest);
        if (lanes == 0) return new PageCheck(CheckShortTail(stored[at..]), page);
        return new PageCheck(IsSealed(stored[at..], lanes) ? PageCheckStatus.Valid : PageCheckStatus.BadTail, page);
    }

    private static PageCheckStatus CheckShortTail(ReadOnlySpan<byte> tail)
    {
        if (tail.Length < SmallestVerifiedTailSize || tail.Length >= TailStoredLength(ShortenedTailLanes + 2))
            return PageCheckStatus.UnsupportedTail;

        int storedBits = tail.Length * 8;
        int shortenedCodeBits = storedBits / ShortenedTailLanes;
        bool fitsShortenedLanes = storedBits % ShortenedTailLanes <= 7;
        PageCheckStatus status = PageCheckStatus.UnsupportedTail;
        // A stored byte length can fit several layouts. Check them without inferring Revit's choice from the length alone.
        foreach (var (parityBits, tap, _, _) in ShortTailCodes)
        {
            int fullCodeBits = (1 << parityBits) - 1;
            int fullLanes = storedBits / fullCodeBits;
            if (fullLanes is >= ShortenedTailLanes and <= FullPageLanes && (fullLanes & 1) != 0 &&
                storedBits % fullCodeBits <= 7)
            {
                if (IsShortTailSealed(tail, fullLanes, fullCodeBits, parityBits, tap)) return PageCheckStatus.Valid;
                status = PageCheckStatus.BadTail;
            }

            if (!fitsShortenedLanes || shortenedCodeBits <= parityBits || shortenedCodeBits >= fullCodeBits) continue;
            if (IsShortTailSealed(tail, ShortenedTailLanes, shortenedCodeBits, parityBits, tap)) return PageCheckStatus.Valid;
            status = PageCheckStatus.BadTail;
        }
        return status;
    }

    private static bool IsShortTailSealed(ReadOnlySpan<byte> tail, int lanes, int codeBits, int parityBits, int tap)
    {
        int padding = tail.Length * 8 - lanes * codeBits;
        if ((tail[^1] >> (8 - padding)) != 0) return false;

        int dataEnd = lanes * (codeBits - parityBits);
        int words = (lanes + 63) >> 6;
        Span<ulong> planes = stackalloc ulong[parityBits * words];
        int head = CalculateParity(tail, lanes, codeBits, parityBits, tap, planes, words);
        for (int bit = 0; bit < parityBits; bit++)
        {
            int slot = (head + bit) % parityBits;
            for (int word = 0; word < words; word++)
            {
                int firstLane = word * 64;
                ulong mask = ulong.MaxValue >> (64 - Math.Min(64, lanes - firstLane));
                if (planes[slot * words + word] != (Read64(tail, dataEnd + (long)bit * lanes + firstLane) & mask))
                    return false;
            }
        }
        return true;
    }

    // Content bytes of the last page: the last 1 to 64,896 bytes (0 only for empty content).
    private static int TailLength(int contentLength) =>
        contentLength == 0 ? 0 : (contentLength - 1) % PagedGzipStream.PageDataLength + 1;

    private static (int Lanes, int CodeBits, int ParityBits, int Tap) TailLayout(int length)
    {
        foreach (var (parityBits, tap, maxLanes, reservedBits) in ShortTailCodes)
        {
            int fullCodeBits = (1 << parityBits) - 1;
            int capacity = fullCodeBits - parityBits;
            int dataBits = length * 8 + reservedBits;
            if (dataBits > maxLanes * capacity) continue;
            if (dataBits <= ShortenedTailLanes * capacity)
                return (ShortenedTailLanes, (dataBits + ShortenedTailLanes - 1) / ShortenedTailLanes + parityBits, parityBits, tap);
            int lanes = ((dataBits + capacity - 1) / capacity) | 1;
            return (lanes, fullCodeBits, parityBits, tap);
        }
        return (TailLanes(length), LaneDataBits + ParityBitsPerLane, ParityBitsPerLane, 9);
    }

    // Smallest odd lane count whose data bits hold the content and the slack.
    private static int TailLanes(int tailLength) =>
        (int)((8L * (tailLength + SlackBytes) + LaneDataBits - 1) / LaneDataBits) | 1;

    private static int TailStoredLength(int lanes) => (int)(((long)lanes * (LaneDataBits + ParityBitsPerLane) + 7) >> 3);

    // The lane count whose stored last page is this long, or 0. Odd counts from the shortest written form up to a full page
    // (a stored page of 65,249 bytes is a full page and is checked as one).
    private static int LanesOfStoredTail(int length)
    {
        for (int lanes = ShortenedTailLanes + 2; lanes < FullPageLanes; lanes += 2)
            if (TailStoredLength(lanes) == length) return lanes;
        return 0;
    }

    private static bool IsSealed(ReadOnlySpan<byte> block, int lanes)
    {
        if (lanes == FullPageLanes && block.Length == PagedGzipStream.PageStride)
            return IsFullPageSealed(block);
        byte[] copy = block.ToArray();
        Seal(copy, lanes);
        return copy.AsSpan().SequenceEqual(block);
    }

    private static bool IsFullPageSealed(ReadOnlySpan<byte> block)
    {
        const int dataBits = FullPageLanes * LaneDataBits;
        const int codeBits = LaneDataBits + ParityBitsPerLane;
        const int paddingStart = FullPageLanes * codeBits % 8;
        if (block[^1] >> paddingStart != 0) return false;

        Span<ulong> planes = stackalloc ulong[ParityBitsPerLane * 4];
        int head = CalculateParity(block, FullPageLanes, codeBits, ParityBitsPerLane, 9, planes, 4);
        for (int plane = 0; plane < ParityBitsPerLane; plane++)
        {
            int slot = (head + plane) % ParityBitsPerLane * 4;
            int bit = dataBits + plane * FullPageLanes;
            for (int word = 0; word < 4; word++)
            {
                ulong actual = Read64(block, bit + word * 64);
                if (word == 3) actual &= ulong.MaxValue >> 1;
                if (actual != planes[slot + word]) return false;
            }
        }
        return true;
    }

    /// <summary>Clears the bits after the data, then writes the parity planes and zero byte padding.</summary>
    private static void Seal(Span<byte> block, int lanes, int codeBits = LaneDataBits + ParityBitsPerLane,
        int parityBits = ParityBitsPerLane, int tap = 9)
    {
        long dataBits = (long)lanes * (codeBits - parityBits);
        int wholeBytes = (int)(dataBits >> 3), extraBits = (int)(dataBits & 7);
        if (extraBits != 0) block[wholeBytes++] &= (byte)((1 << extraBits) - 1);
        block[wholeBytes..].Clear();

        int words = (lanes + 63) >> 6;
        Span<ulong> planes = stackalloc ulong[parityBits * words];
        int head = CalculateParity(block, lanes, codeBits, parityBits, tap, planes, words);
        for (int plane = 0; plane < parityBits; plane++)
        {
            int slot = (head + plane) % parityBits;
            for (int w = 0; w < words; w++)
            {
                ulong bits = planes[slot * words + w];
                while (bits != 0)
                {
                    long bit = dataBits + (long)lanes * plane + 64L * w + BitOperations.TrailingZeroCount(bits);
                    block[(int)(bit >> 3)] |= (byte)(1 << (int)(bit & 7));
                    bits &= bits - 1;
                }
            }
        }
    }

    private static int CalculateParity(ReadOnlySpan<byte> block, int lanes, int codeBits, int parityBits, int tap,
        Span<ulong> planes, int words)
    {
        if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian && lanes == FullPageLanes
            && block.Length == PagedGzipStream.PageStride && codeBits == LaneDataBits + ParityBitsPerLane
            && parityBits == ParityBitsPerLane && tap == 9)
            return CalculateFullPageParity(block, MemoryMarshal.Cast<ulong, Vector128<ulong>>(planes));

        // Divide the interleaved lane polynomials together. After the data, roll in the omitted zeros and the parity degree.
        int dataBitsPerLane = codeBits - parityBits;
        int fullCodeBits = (1 << parityBits) - 1;
        planes.Clear();
        int head = 0;
        for (int step = 0; step < fullCodeBits; step++)
        {
            int slot = (head + parityBits - 1) % parityBits;
            Span<ulong> carry = planes.Slice(slot * words, words);
            Span<ulong> tapped = planes.Slice((slot + tap) % parityBits * words, words);
            for (int w = 0; w < words; w++) tapped[w] ^= carry[w];
            if (step < dataBitsPerLane)
            {
                long offset = (long)lanes * (dataBitsPerLane - 1 - step);
                for (int w = 0; w < words; w++) carry[w] ^= Read64(block, offset + 64L * w);
                int lastBits = lanes & 63;
                if (lastBits != 0) carry[words - 1] &= (1UL << lastBits) - 1;
            }
            head = slot;
        }
        return head;
    }

    private static int CalculateFullPageParity(ReadOnlySpan<byte> block, Span<Vector128<ulong>> planes)
    {
        const int steps = LaneDataBits + ParityBitsPerLane;
        var lastLanes = Vector128.Create(ulong.MaxValue, ulong.MaxValue >> 1);
        ref byte data = ref MemoryMarshal.GetReference(block);
        planes.Clear();
        int head = 0, bit = (LaneDataBits - 1) * FullPageLanes;
        for (int step = 0; step < steps; step++, bit -= FullPageLanes)
        {
            head = head == 0 ? ParityBitsPerLane - 1 : head - 1;
            int carry = 2 * head;
            int tapped = 2 * (head >= 2 ? head - 2 : head + 9);
            var low = planes[carry];
            var high = planes[carry + 1];
            planes[tapped] ^= low;
            planes[tapped + 1] ^= high;
            if (bit < 0) continue;

            nuint offset = (nuint)(bit >> 3);
            int shift = bit & 7;
            var dataLow = Vector128.LoadUnsafe(ref data, offset).AsUInt64();
            var dataHigh = Vector128.LoadUnsafe(ref data, offset + 16).AsUInt64();
            if (shift != 0)
            {
                dataLow = (dataLow >> shift) | (Vector128.LoadUnsafe(ref data, offset + 8).AsUInt64() << (64 - shift));
                dataHigh = (dataHigh >> shift) | (Vector128.LoadUnsafe(ref data, offset + 24).AsUInt64() << (64 - shift));
            }
            planes[carry] = low ^ dataLow;
            planes[carry + 1] = high ^ (dataHigh & lastLanes);
        }
        return head;
    }

    // The 64 bits that start at this bit offset (bit i of byte j has index 8 * j + i); bits past the end read as zero.
    private static ulong Read64(ReadOnlySpan<byte> bytes, long bitOffset)
    {
        int index = (int)(bitOffset >> 3), shift = (int)(bitOffset & 7);
        ulong low = Read64Bytes(bytes, index);
        if (shift == 0) return low;
        ulong next = index + 8 < bytes.Length ? bytes[index + 8] : 0UL;
        return (low >> shift) | (next << (64 - shift));
    }

    private static ulong Read64Bytes(ReadOnlySpan<byte> bytes, int index)
    {
        if (index + 8 <= bytes.Length) return BinaryPrimitives.ReadUInt64LittleEndian(bytes[index..]);
        ulong value = 0;
        for (int i = bytes.Length - 1; i >= index; i--) value = (value << 8) | bytes[i];
        return value;
    }
}
