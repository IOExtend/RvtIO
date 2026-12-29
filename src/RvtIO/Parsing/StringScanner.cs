using RvtIO.Internal;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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

    private static int NextStringPrefix(ReadOnlySpan<byte> data, int end, ref int next, ref uint candidates)
    {
        const int startsPerVector = 13;
        if (Vector128.IsHardwareAccelerated)
        {
            ref byte first = ref MemoryMarshal.GetReference(data);
            while (candidates == 0 && next <= end - startsPerVector)
            {
                var block = Vector128.LoadUnsafe(ref first, (nuint)next);
                uint zeros = Vector128.Equals(block, Vector128<byte>.Zero).ExtractMostSignificantBits();
                // Each prefix starts with a nonzero byte followed by three zero bytes.
                candidates = ~zeros & (zeros >> 1) & (zeros >> 2) & (zeros >> 3);
                next += startsPerVector;
            }
            if (candidates != 0)
            {
                int prefix = next - startsPerVector + BitOperations.TrailingZeroCount(candidates);
                candidates &= candidates - 1;
                return prefix;
            }
        }

        if (next >= end) return -1;
        int relative = data[(next + 1)..(end + 3)].IndexOf(ThreeZeros);
        if (relative < 0) return -1;
        int found = next + relative;
        // Every position in a run of zeros matches ThreeZeros, but a prefix must start with a nonzero byte.
        // Jump to the first nonzero byte at or after found + 4 so a long zero run is searched once, not per byte.
        next = NextCandidateStart(data, found + 4, end + 3) - 1;
        return found;
    }

    // The search start after a match: the byte at from is the next length byte if nonzero, and its zeros start one
    // byte later. Otherwise skip the zero run to its first nonzero byte. searchEnd bounds the search.
    private static int NextCandidateStart(ReadOnlySpan<byte> span, int from, int searchEnd)
    {
        if (from >= searchEnd) return searchEnd;
        if (span[from] != 0) return from + 1;
        int rel = span.Slice(from, searchEnd - from).IndexOfAnyExcept((byte)0);
        return rel < 0 ? searchEnd : from + rel + 1;
    }

    // After the first valid name, only these strings can affect the Forge ID/caption passes.
    internal static bool UsedForParameterCaption(ReadOnlySpan<char> value) => value.StartsWith("&", StringComparison.Ordinal)
        || (value.Length <= 80 && value.Contains(" - ", StringComparison.Ordinal))
        || value.StartsWith("autodesk.parameter.", StringComparison.CurrentCulture);

    internal sealed class ElementIdIndex
    {
        private const int PageShift = 16;
        private const int PageCount = 1 << PageShift;
        private const int PageBytes = PageCount / 8;
        private readonly HashSet<uint>? sparse;
        private readonly byte[]? bits;
        private readonly int[]? pageSlots;
        private readonly byte[]? pageBits;
        private readonly byte[]? sparsePages;

        internal ElementIdIndex(HashSet<uint> ids)
        {
            Count = ids.Count;
            long budget = (long)Count * sizeof(uint);
            int packedLength = 0, packedCount = 0;
            foreach (uint id in ids)
            {
                int index = (int)(id >> 3);
                if (index >= budget) continue;
                packedLength = Math.Max(packedLength, index + 1);
                packedCount++;
            }

            // A sparse high ID does not make a compact low range more expensive.
            if (packedCount == 0 || packedLength > (long)packedCount * sizeof(uint))
            {
                packedLength = 0;
                packedCount = 0;
            }

            if (packedLength > 0) bits = new byte[packedLength];

            // Large ID sets can have dense islands outside the low prefix.
            // A page earns its bitmap only when it costs at most four bytes per key.
            int sparseCount = Count - packedCount;
            if (sparseCount >= PageCount)
            {
                pageSlots = new int[PageCount];
                foreach (uint id in ids)
                    if ((id >> 3) >= packedLength) pageSlots[id >> PageShift]++;

                int densePages = 0;
                for (int page = 0; page < pageSlots.Length; page++)
                {
                    int count = pageSlots[page];
                    if (count >= PageBytes / sizeof(uint))
                    {
                        pageSlots[page] = ++densePages;
                        sparseCount -= count;
                    }
                    else if (count != 0) pageSlots[page] = -1;
                }

                if (densePages != 0) pageBits = new byte[densePages * PageBytes];
            }
            else if (sparseCount != 0 && Count >= PageCount)
            {
                // For a dense prefix with outliers, reject empty pages before probing the hash set.
                sparsePages = new byte[PageBytes];
            }

            if (packedLength == 0 && pageSlots == null)
            {
                sparse = new(ids);
                return;
            }

            if (sparseCount != 0) sparse = new(sparseCount);
            foreach (uint id in ids)
            {
                int index = (int)(id >> 3);
                byte mask = (byte)(1 << (int)(id & 7));
                if (index < packedLength)
                {
                    bits![index] |= mask;
                    continue;
                }

                int slot = pageSlots?[id >> PageShift] ?? 0;
                if (slot > 0) pageBits![PageOffset(slot, index)] |= mask;
                else
                {
                    if (sparsePages != null)
                    {
                        int page = (int)(id >> PageShift);
                        sparsePages[page >> 3] |= (byte)(1 << (page & 7));
                    }
                    sparse!.Add(id);
                }
            }
        }

        internal int Count { get; }
        internal int PackedCount => Count - (sparse?.Count ?? 0);
        internal int PackedBytes => (bits?.Length ?? 0) + (pageBits?.Length ?? 0);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Contains(uint id)
        {
            int index = (int)(id >> 3);
            if (bits != null && index < bits.Length)
                return (bits[index] & (1 << (int)(id & 7))) != 0;
            if (pageSlots != null)
            {
                int slot = pageSlots[id >> PageShift];
                if (slot == 0) return false;
                if (slot > 0)
                    return (pageBits![PageOffset(slot, index)] & (1 << (int)(id & 7))) != 0;
            }
            if (sparsePages != null)
            {
                int page = (int)(id >> PageShift);
                if ((sparsePages[page >> 3] & (1 << (page & 7))) == 0) return false;
            }
            return sparse?.Contains(id) == true;
        }

        private static int PageOffset(int slot, int byteIndex) => (slot - 1) * PageBytes + (byteIndex & (PageBytes - 1));
    }

    /// <summary>Scan a chunk for element name strings near element IDs. Builds the ID index for this call only;
    /// callers that scan many chunks build one <see cref="ElementIdIndex"/> and use
    /// <see cref="ScanChunkWithIndex"/>.</summary>
    public static void ScanChunk(byte[] d, HashSet<uint> elemSet, Dictionary<uint, List<string>> elemStrings,
        bool namesAndCaptionsOnly = false) =>
        ScanChunkWithIndex(d, new ElementIdIndex(elemSet), elemStrings, namesAndCaptionsOnly);

    internal static void ScanChunkWithIndex(ReadOnlySpan<byte> d, ElementIdIndex elemSet, Dictionary<uint, List<string>> elemStrings,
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
        int next = 0;
        int end = d.Length - 9;
        uint candidates = 0;
        int j;
        while ((j = NextStringPrefix(d, end, ref next, ref candidates)) >= 0)
        {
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
            // Every ID retained from the preceding window already has a first string.
            // Only captions (or the full scan) need to revisit those IDs.
            bool firstOnly = namesAndCaptionsOnly && !UsedForParameterCaption(candidate);
            string? name = null;
            for (int i = Math.Max(lo2, lastIdOffset + 1); i <= hi2; i++)
            {
                uint eid = BitConverter.ToUInt32(d[i..]);
                if (eid == 0 || !elemSet.Contains(eid)) continue;
                nearbyIds.Enqueue((i, eid));
                if (!firstOnly) continue;
                ref var target = ref CollectionsMarshal.GetValueRefOrAddDefault(elemStrings, eid, out bool exists);
                if (exists) continue;
                name ??= new string(candidate);
                target = new List<string>(4) { name };
            }
            lastIdOffset = hi2;
            if (firstOnly || nearbyIds.Count == 0) continue;

            AttributeString(new string(candidate), nearbyIds, elemStrings, seenPerEid);
        }
    }

    // Keep the queue enumerator's try/finally out of the byte loop so browser AOT can inline its lookups.
    private static void AttributeString(string s, Queue<(int Offset, uint Id)> nearbyIds,
        Dictionary<uint, List<string>> elemStrings, FastMap<uint, HashSet<string>> seenPerEid)
    {
        foreach (var (_, eid) in nearbyIds)
        {
            ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(elemStrings, eid, out bool exists);
            if (!exists)
            {
                list = new List<string>(4) { s };
                continue;
            }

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
