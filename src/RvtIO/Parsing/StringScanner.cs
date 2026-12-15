using RvtIO.Internal;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

internal static class StringScanner
{
    public static char DecodeUtf16Char(byte lo, byte hi)
    {
        if (hi == 0x04) return (char)(0x0400 | lo);
        return lo == 0x9B ? '0' : (char)lo;
    }

    public static string? NormalizeParamName(string? name) =>
        name == null ? null : (name.StartsWith('&') ? name[1..] : name);

    public static bool IsValidElementName(string s) =>
        IsValidElementName(s, allowDecimalPrefixedName: false);

    /// <summary>Validates a name read from an authoritative host-object type block.
    /// Unlike generic scans, an owned type block may legitimately contain authored names
    /// beginning with a dotted numeric type code (for example, "10.1_...").</summary>
    public static bool IsValidHostObjectTypeName(string s) =>
        IsValidElementName(s, allowDecimalPrefixedName: true);

    private static bool IsValidElementName(
        string s, bool allowDecimalPrefixedName)
    {
        // Element names can be longer than param names (e.g. complex wall type names of about 100 characters),
        // so we inline the checks from IsValidParamName with a higher length limit.
        if (s.Length < 4 || s.Length > 300) return false;
        if (s.StartsWith("autodesk.")) return false;
        if (s.Contains('\\') || s.Contains('/')) return false;
        if (s.StartsWith('(') && s.Contains(',')) return false;
        if (s.All(char.IsDigit)) return false;
        if (!allowDecimalPrefixedName
            && s.Length >= 10
            && char.IsDigit(s[0])
            && char.IsDigit(s[1])
            && s[2] == '.')
            return false;
        if (s.Length >= 36 && s.Count(c => c == '-') >= 4 && s.All(c => Uri.IsHexDigit(c) || c == '-')) return false;
        if (s.Length >= 10 && s.All(c => Uri.IsHexDigit(c) || c == '-')) return false;
        if (!s.Any(char.IsLetter)) return false;
        if (s.Length <= 6 && s.All(c => char.IsLower(c) || c == '_' || char.IsDigit(c))) return false;
        return true;
    }

    public static bool IsValidParamName(string s) => IsValidParamName(s.AsSpan());

    private static bool IsValidParamName(ReadOnlySpan<char> s)
    {
        if (s.Length < 3 || s.Length > 100) return false;
        if (s.IndexOfAny('\\', '/') >= 0) return false;
        if (s[0] == '(' && s.Contains(',')) return false;
        if (s.Length >= 10 && char.IsDigit(s[0]) && char.IsDigit(s[1]) && s[2] == '.') return false;
        bool hasLetter = false;
        bool couldBeHexId = s.Length >= 10;
        foreach (char c in s)
        {
            hasLetter |= char.IsLetter(c);
            if (couldBeHexId) couldBeHexId = Uri.IsHexDigit(c) || c == '-';
            if (hasLetter && !couldBeHexId)
                return !s.StartsWith("autodesk.", StringComparison.CurrentCulture);
        }
        return false;
    }

    private static ReadOnlySpan<byte> ThreeZeros => [0, 0, 0];

    // Every position in a run of zeros matches ThreeZeros, but a candidate's length byte d[zeroPos - 1] must be
    // nonzero. So after a match at zeroPos, the next candidate's length byte is the first nonzero byte at or after
    // zeroPos + 3, and its zeros start one byte later. Jumping there searches a long zero run once, not per byte.
    private static int NextCandidateStart(ReadOnlySpan<byte> span, int from, int searchEnd)
    {
        if (from >= searchEnd) return searchEnd;
        if (span[from] != 0) return from + 1;
        int rel = span.Slice(from, searchEnd - from).IndexOfAnyExcept((byte)0);
        return rel < 0 ? searchEnd : from + rel + 1;
    }

    // After the first valid name, only these strings can affect the Forge ID/caption passes.
    internal static bool UsedForParameterCaption(string value) => value.StartsWith('&')
        || (value.Length <= 80 && value.Contains(" - ")) || value.StartsWith("autodesk.parameter.");

    /// <summary>Scan a chunk for element name strings near element IDs. Builds the ID set for this call only;
    /// callers that scan many chunks pass a <see cref="KnownIdSet"/> instead.</summary>
    public static void ScanChunk(byte[] d, HashSet<uint> elemSet, Dictionary<uint, List<string>> elemStrings,
        bool namesAndCaptionsOnly = false) =>
        ScanChunk(d, new KnownIdSet(elemSet), elemStrings, namesAndCaptionsOnly);

    /// <summary>Scan a chunk for element name strings near element IDs.</summary>
    public static void ScanChunk(byte[] d, KnownIdSet elemSet, Dictionary<uint, List<string>> elemStrings,
        bool namesAndCaptionsOnly = false)
    {
        var found = new FastMap<uint, List<string>>(elemStrings);
        ScanChunk(d, elemSet, found, namesAndCaptionsOnly);
        // a list already in elemStrings was grown in place; the new owners follow in the order they were found
        foreach (var (eid, strings) in found) elemStrings.TryAdd(eid, strings);
    }

    /// <summary>Scan a chunk for element name strings near element IDs.</summary>
    internal static void ScanChunk(byte[] d, KnownIdSet elemSet, FastMap<uint, List<string>> elemStrings,
        bool namesAndCaptionsOnly = false)
    {
        // Each string is found once in a linear pass and attributed to the known ids at i in (j-600, j+100],
        // the positions whose window [i-100, i+600) contains the string at j. Scanning a window per id would
        // revalidate the same bytes many times, because id arrays pack known ids back to back.
        // Note: IsValidParamName rejects sLen > 100, so only length prefixes in [3, 100] can yield a string.
        // In little-endian uint32, sLen in [3, 100] always has bytes [j+1..j+3] == 0x00, 0x00, 0x00.
        if (d.Length < 10) return;

        var seenPerEid = new FastMap<uint, HashSet<string>>();
        var nearbyIds = new Queue<(int Offset, uint Id)>();
        int lastIdOffset = -1;
        Span<char> text = stackalloc char[100];
        ReadOnlySpan<byte> span = d;

        int searchFrom = 1;
        int searchEnd = d.Length - 6;
        while (searchFrom + 3 <= searchEnd)
        {
            int rel = span.Slice(searchFrom, searchEnd - searchFrom).IndexOf(ThreeZeros);
            if (rel < 0) break;

            int zeroPos = searchFrom + rel;
            int j = zeroPos - 1;
            searchFrom = NextCandidateStart(span, zeroPos + 3, searchEnd);

            uint sLen = d[j];
            int payloadBytes = (int)sLen * 2;
            if (sLen < 3 || sLen > 100 || j + 4 + payloadBytes > d.Length) continue;

            int payloadStart = j + 4;
            int minPrintable = (int)(sLen * 0.6);
            int printable = 0;
            bool hasLetter = false;
            bool couldBeHexId = sLen >= 10;
            bool rejected = false;
            bool startsWithParen = false;

            for (int k = 0; k < (int)sLen; k++)
            {
                int offset = payloadStart + k * 2;
                byte lo = d[offset];
                byte hi = d[offset + 1];
                if (hi is not (0x00 or 0x04 or 0xF7 or 0x1B))
                {
                    rejected = true;
                    break;
                }
                if (hi == 0x04 || hi == 0x00 && lo is >= 0x20 and <= 0x7E) printable++;
                char c = DecodeUtf16Char(lo, hi);
                if (c < ' ' || c == '\\' || c == '/') { rejected = true; break; }
                if (k == 0) startsWithParen = c == '(';
                else if (startsWithParen && c == ',') { rejected = true; break; }

                text[k] = c;
                hasLetter |= char.IsLetter(c);
                if (couldBeHexId) couldBeHexId = Uri.IsHexDigit(c) || c == '-';
            }

            if (rejected || printable < minPrintable || !hasLetter || couldBeHexId) continue;
            if (sLen >= 10 && char.IsDigit(text[0]) && char.IsDigit(text[1]) && text[2] == '.') continue;
            var candidate = text[..(int)sLen];
            // Cultural collation can ignore even printable ASCII characters.
            if (candidate.StartsWith("autodesk.", StringComparison.CurrentCulture)) continue;

            int lo2 = Math.Max(0, j - 599);
            int hi2 = Math.Min(d.Length - 4, j + 100);
            // Nearby captions have overlapping ID windows. Only scan the newly entered offsets.
            while (nearbyIds.TryPeek(out var oldest) && oldest.Offset < lo2) nearbyIds.Dequeue();
            elemSet.CollectIds(d, Math.Max(lo2, lastIdOffset + 1), hi2, nearbyIds);
            lastIdOffset = hi2;
            if (nearbyIds.Count == 0) continue;

            string s = new(candidate);
            bool firstOnly = namesAndCaptionsOnly && !UsedForParameterCaption(s);
            AttributeString(s, firstOnly, nearbyIds, elemStrings, seenPerEid);
        }
    }

    // Kept apart from ScanChunk: enumerating the queue needs a try/finally, and in the browser AOT build
    // a method with one runs without inlining, which would slow the per-byte loop above.
    private static void AttributeString(string s, bool firstOnly, Queue<(int Offset, uint Id)> nearbyIds,
        FastMap<uint, List<string>> elemStrings, FastMap<uint, HashSet<string>> seenPerEid)
    {
        foreach (var (_, eid) in nearbyIds)
        {
            ref var list = ref elemStrings.GetValueRefOrAddDefault(eid, out bool exists);
            if (!exists)
            {
                list = new List<string>(4) { s };
                continue;
            }
            if (firstOnly) continue;

            var items = list!;
            if (items.Count > 12 && seenPerEid.TryGetValue(eid, out var seen))
            {
                if (seen.Add(s)) items.Add(s);
                continue;
            }
            bool dup = false;
            for (int idx = 0; idx < items.Count; idx++)
            {
                if (ReferenceEquals(items[idx], s) || string.Equals(items[idx], s, StringComparison.Ordinal))
                {
                    dup = true;
                    break;
                }
            }
            if (dup) continue;
            if (items.Count >= 12)
            {
                seen = new HashSet<string>(items.Count + 4, StringComparer.Ordinal);
                for (int idx = 0; idx < items.Count; idx++) seen.Add(items[idx]);
                seen.Add(s);
                seenPerEid[eid] = seen;
            }
            items.Add(s);
        }
    }
}

/// <summary>Read-only element ID set for byte scans that test every offset of a chunk.
/// Nearly all of those four-byte values are not IDs, so a range check settles most of them,
/// and a bitmap answers the rest without hashing. The few IDs far above the others (a model's
/// largest values sit near 2^32) stay in a small hash set behind a filter on their top 16 bits.</summary>
internal sealed class KnownIdSet
{
    // 2^26 bits is 8 MB; the bulk of a model's element IDs stays far below that.
    private const uint MaxBitmapSpan = 1u << 26;

    private readonly uint _min;
    private readonly uint _span;
    private readonly ulong[] _bits;
    // IDs outside the bitmap, with one bit per value of their top 16 bits.
    private readonly HashSet<uint>? _outliers;
    private readonly ulong[]? _outlierHigh;

    public KnownIdSet(HashSet<uint> ids)
    {
        uint min = uint.MaxValue;
        foreach (uint id in ids)
            if (id < min) min = id;
        if (ids.Count == 0) min = 1;
        uint max = min;
        foreach (uint id in ids)
        {
            if (id - min < MaxBitmapSpan) { if (id > max) max = id; }
            else (_outliers ??= []).Add(id);
        }
        // Any ID maps outside an empty set's range except _min itself, whose bit is clear.
        _min = min;
        _span = max - min;
        _bits = new ulong[(_span >> 6) + 1];
        foreach (uint id in ids)
        {
            uint offset = id - min;
            if (offset <= _span) _bits[offset >> 6] |= 1UL << (int)(offset & 63);
        }
        if (_outliers != null)
        {
            _outlierHigh = new ulong[1024];
            foreach (uint id in _outliers) _outlierHigh[id >> 22] |= 1UL << (int)((id >> 16) & 63);
        }
    }

    /// <summary>Queues every nonzero known ID read as a little-endian uint32 at offsets
    /// <paramref name="from"/> through <paramref name="to"/> of <paramref name="d"/>.</summary>
    public void CollectIds(byte[] d, int from, int to, Queue<(int Offset, uint Id)> found)
    {
        if (from > to) return;
        // One test per offset, so keep the loop free of calls: shift the four-byte window
        // along one byte at a time and test the bitmap directly.
        uint min = _min, span = _span;
        ulong[] bits = _bits;
        ulong[]? high = _outlierHigh;
        uint window = (uint)d[from] << 8 | (uint)d[from + 1] << 16 | (uint)d[from + 2] << 24;
        for (int i = from; i <= to; i++)
        {
            window = window >> 8 | (uint)d[i + 3] << 24;
            if (window == 0) continue;
            uint offset = window - min;
            if (offset <= span)
            {
                if ((bits[offset >> 6] & (1UL << (int)(offset & 63))) != 0) found.Enqueue((i, window));
            }
            else if (high != null && (high[window >> 22] & (1UL << (int)((window >> 16) & 63))) != 0
                && _outliers!.Contains(window))
                found.Enqueue((i, window));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(uint id)
    {
        uint offset = id - _min;
        if (offset <= _span) return (_bits[offset >> 6] & (1UL << (int)(offset & 63))) != 0;
        return _outliers != null && _outliers.Contains(id);
    }
}
