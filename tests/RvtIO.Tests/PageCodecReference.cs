using System.Numerics;
using RvtIO.Parsing;

namespace RvtIO.Tests;

/// <summary>Independent construction of the page layer for the tests: polynomial arithmetic over GF(2) on big integers, written
/// from the description of the code (generator x^(11 D) + x^(9 D) + 1 in the bit string of D interleaved lanes) and sharing nothing
/// with the lane and bit-plane implementation of the codec.</summary>
internal static class PageCodecReference
{
    // Generator coefficients recovered by comparing the parity with streams saved by Revit.
    private static readonly (int ParityBits, int Generator)[] ShortTailCodes =
        [(4, 0x19), (5, 0x29), (6, 0x61), (7, 0xC1), (9, 0x221), (11, 0xA01)];

    internal const int SmallestMeasuredTailSize = 82;
    internal const int FirstLongTailSize = (67 * 2047 + 7) / 8;

    internal readonly record struct ShortTailLayout(int Lanes, int CodeBits, int ParityBits, int Generator)
    {
        internal int DataEnd => Lanes * (CodeBits - ParityBits);
        internal int ParityEnd => Lanes * CodeBits;
    }

    internal static List<ShortTailLayout> ShortTailLayouts(ReadOnlySpan<byte> stored)
    {
        var matches = new List<ShortTailLayout>();
        if (stored.Length is < SmallestMeasuredTailSize or >= FirstLongTailSize) return matches;

        // Enumerate the shapes observed on disk without assuming at which payload size Revit selects a code.
        int storedBits = stored.Length * 8;
        for (int lanes = 65; lanes <= 255; lanes += 2)
        {
            int codeBits = storedBits / lanes;
            if (storedBits % lanes > 7) continue;
            foreach (var (parityBits, generator) in ShortTailCodes)
            {
                int fullCodeBits = (1 << parityBits) - 1;
                if (codeBits <= parityBits || codeBits > fullCodeBits || lanes != 65 && codeBits != fullCodeBits)
                    continue;
                var layout = new ShortTailLayout(lanes, codeBits, parityBits, generator);
                if (MatchesShortTail(stored, layout)) matches.Add(layout);
            }
        }
        return matches;
    }

    internal static bool MatchesShortTail(ReadOnlySpan<byte> stored, ShortTailLayout layout)
    {
        if (stored.Length != (layout.ParityEnd + 7) / 8) return false;
        int paddingBits = stored.Length * 8 - layout.ParityEnd;
        if ((stored[^1] >> (8 - paddingBits)) != 0) return false;

        int top = 1 << layout.ParityBits;
        int shortenedBits = top - 1 - layout.CodeBits;
        for (int lane = 0; lane < layout.Lanes; lane++)
        {
            int remainder = 0;
            for (int bit = layout.DataEnd - layout.Lanes + lane; bit >= 0; bit -= layout.Lanes)
                remainder = AppendBit(remainder, Bit(stored, bit), top, layout.Generator);

            // The omitted zero coefficients are at the low end of the data polynomial, before multiplication by y^p.
            for (int i = 0; i < shortenedBits + layout.ParityBits; i++)
                remainder = AppendBit(remainder, 0, top, layout.Generator);

            for (int bit = layout.DataEnd + lane; bit < layout.ParityEnd; bit += layout.Lanes)
            {
                if ((remainder & 1) != Bit(stored, bit)) return false;
                remainder >>= 1;
            }
        }
        return true;
    }

    private static int Bit(ReadOnlySpan<byte> bytes, int bit) => (bytes[bit >> 3] >> (bit & 7)) & 1;

    private static int AppendBit(int remainder, int bit, int top, int generator)
    {
        remainder = (remainder << 1) | bit;
        return (remainder & top) == 0 ? remainder : remainder ^ generator;
    }

    /// <summary>The bytes that follow <paramref name="data"/> in a page of <paramref name="lanes"/> lanes: zero bits up to 2,036 data
    /// bits per lane, then the 11 parity bits per lane, then zero bits up to a whole byte.</summary>
    internal static byte[] Trailer(byte[] data, int lanes) => Trailer(data, lanes, 2047, 11, 9);

    private static byte[] Trailer(byte[] data, int lanes, int codeBits, int parityBits, int tap)
    {
        int degree = parityBits * lanes;
        int omittedZeros = ((1 << parityBits) - 1 - codeBits) * lanes;
        BigInteger value = new BigInteger(data, isUnsigned: true) << (degree + omittedZeros);
        BigInteger mask = (BigInteger.One << degree) - 1;
        while (value.GetBitLength() > degree)
        {
            BigInteger high = value >> degree;
            value = (value & mask) ^ high ^ (high << (tap * lanes));
        }
        int gap = lanes * (codeBits - parityBits) - 8 * data.Length;
        byte[] bits = (value << gap).ToByteArray(isUnsigned: true);
        var trailer = new byte[(gap + degree + 7) / 8];
        Array.Copy(bits, trailer, Math.Min(bits.Length, trailer.Length));
        return trailer;
    }

    /// <summary>The stored stream of <paramref name="content"/>, using bit-polynomial division for every page.</summary>
    internal static byte[] Encode(byte[] content)
    {
        var stored = new List<byte>();
        int at = 0;
        while (content.Length - at > PagedGzipStream.PageDataLength)
        {
            byte[] page = content[at..(at + PagedGzipStream.PageDataLength)];
            stored.AddRange(page);
            stored.AddRange(Trailer(page, 255));
            at += PagedGzipStream.PageDataLength;
        }
        byte[] tail = content[at..];
        var (parityBits, tap, reservedBits) = tail.Length switch
        {
            <= 105 => (4, 3, 4),
            <= 256 => (5, 3, 4),
            <= 548 => (6, 5, 4),
            <= 1_274 => (7, 6, 5),
            <= 5_081 => (9, 5, 7),
            <= 16_541 => (11, 9, 9),
            _ => (11, 9, 16),
        };
        int fullCodeBits = (1 << parityBits) - 1;
        int dataBits = 8 * tail.Length + reservedBits;
        int dataPerFullLane = fullCodeBits - parityBits;
        int lanes = Math.Max(65, (dataBits + dataPerFullLane - 1) / dataPerFullLane);
        if (lanes % 2 == 0) lanes++;
        int codeBits = lanes == 65 ? (dataBits + 64) / 65 + parityBits : fullCodeBits;
        stored.AddRange(tail);
        stored.AddRange(Trailer(tail, lanes, codeBits, parityBits, tap));
        return [.. stored];
    }
}
