using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>
/// Scans decompressed partition chunks for element-name table entries.
/// Each named element has a companion "name holder" whose block is:
///   [01 00 00 00][holderEid:4][FF x28][00 x0..8][01 00 00 00][targetId:4]
///   [nameLen:4][UTF-16LE name][catId:4][trailing:4...]
/// The name belongs to targetId. For family symbols the trailing field is the holder id of the
/// parent family's name entry (the symbol to family chain); family entries carry a 16-byte GUID there.
/// </summary>
internal static class NameTableScanner
{
    /// <summary>Marker dword check. Clean form: 01 00 00 00. A second on-disk variant
    /// (observed in superseded/journal regions) has high bytes FF-masked: 04 FF FF FF.</summary>
    private static bool IsMarker(ReadOnlySpan<byte> d, int p)
        => (d[p] == 0x01 && d[p + 1] == 0x00 && d[p + 2] == 0x00 && d[p + 3] == 0x00)
        || (d[p] == 0x04 && d[p + 1] == 0xFF && d[p + 2] == 0xFF && d[p + 3] == 0xFF);

    /// <summary>Entries of a file of 64-bit identifiers hold every identifier in eight bytes (and the run of -1 before the second marker is
    /// 48 bytes, not 28); the rest of an entry is as in the 32-bit layout. An identifier is taken as it is stored, which is its key for
    /// the ranges accepted here (a key map never moves an identifier below 50 million).</summary>
    public static void Scan(ReadOnlySpan<byte> d, ParsingState state)
    {
        int n = d.Length;
        int width = TfBlockDeserializer.IdWidthOfFile;
        int minRun = width == 8 ? 48 : 28, maxRun = width == 8 ? 72 : 44;
        // Anchor on the SECOND marker: [marker][targetId:4][nameLen:4][UTF-16 name][catId:4][trailing:4]
        // then validate backwards: a mostly-FF run of 28+ bytes preceded by [marker][holderEid].
        const int maxNameLength = 500;
        int last = n - 16;
        Span<char> chars = stackalloc char[maxNameLength];
        for (int p = 40; p <= last; p++)
        {
            int next = d.Slice(p, last - p + 1).IndexOfAny((byte)1, (byte)4);
            if (next < 0) break;
            p += next;
            if (!IsMarker(d, p)) continue;

            uint targetId = ReadId(d, p + 4, width);
            if (!IsElement(targetId, width)) continue;
            int lengthAt = p + 4 + width, nameAt = p + 8 + width;
            if (nameAt > n) continue;

            // nameLen: clean form [len:u16][00 00]; FF-masked form [len:u8][FF FF FF]
            int nameLen;
            if (d[lengthAt + 2] == 0x00 && d[lengthAt + 3] == 0x00)
                nameLen = d[lengthAt] | (d[lengthAt + 1] << 8);
            else if (d[lengthAt + 1] == 0xFF && d[lengthAt + 2] == 0xFF && d[lengthAt + 3] == 0xFF)
                nameLen = d[lengthAt];
            else
                continue;
            if (nameLen < 1 || nameLen > maxNameLength || nameAt + nameLen * 2 + 2 * width > n) continue;

            // backward validation: an FF run of >=28 bytes (after skipping up to 8 zero
            // bytes; the FF-masked variant has a slightly longer run with isolated
            // non-FF bytes inside), preceded by [marker][holderEid]
            int b = p;
            int zskip = 0;
            while (zskip < 9 && b - 1 >= 0 && d[b - 1] == 0x00) { b--; zskip++; }
            int q = b;
            int run = 0, interlopers = 0;
            while (q - 1 >= 8 && run < maxRun)
            {
                if (d[q - 1] == 0xFF) { q--; run++; continue; }
                if (interlopers < 2 && run > 0 && q - 2 >= 8 && d[q - 2] == 0xFF)
                { q--; run++; interlopers++; continue; }
                break;
            }
            if (run < minRun) continue;
            int holderPos = q - width;
            if (holderPos < 4) continue;
            uint holderEid = ReadId(d, holderPos, width);
            if (!IsElement(holderEid, width)) continue;
            if (holderPos - 4 >= 0 && !IsMarker(d, holderPos - 4)) continue;

            // decode name; FF-masked variant corrupts high bytes of BMP-Latin chars
            bool ok = true;
            for (int k = 0; k < nameLen; k++)
            {
                char c = (char)BitConverter.ToUInt16(d.Slice(nameAt + k * 2));
                if ((c & 0xFF00) == 0xFF00) c = (char)(c & 0x00FF);
                if (c == '\0' || (c < 0x20 && c != '\t')) { ok = false; break; }
                chars[k] = c;
            }
            if (!ok) continue;

            int end = nameAt + nameLen * 2;
            long storedCategory = width == 8 ? BitConverter.ToInt64(d.Slice(end)) : BitConverter.ToInt32(d.Slice(end));
            // category id sanity: BuiltInCategory range (acts as the entry checksum)
            if (storedCategory < -2_200_000 || storedCategory > -2_000_000) continue;
            int catId = (int)storedCategory;
            uint trailing = ReadId(d, end + width, width);

            // first entry wins (duplicates across incremental-save regions are identical)
            if (!state.ElementNameTable.ContainsKey(targetId))
            {
                state.ElementNameTable[targetId] = new string(chars[..nameLen]);
                state.NameEntryCategory[targetId] = catId;
                if (IsElement(trailing, width))
                    state.NameEntryParentHolder[targetId] = trailing;
            }
            if (!state.NameHolderTarget.ContainsKey(holderEid))
                state.NameHolderTarget[holderEid] = targetId;

            p = end;
        }
    }

    /// <summary>An identifier of <paramref name="width"/> bytes; one of eight bytes is read as its local key, and as 0 (never accepted)
    /// when it has none: the scan gives no key to what may be no identifier.</summary>
    private static uint ReadId(ReadOnlySpan<byte> d, int at, int width)
    {
        if (width == 4) return BitConverter.ToUInt32(d.Slice(at));
        return TfBlockDeserializer.TryGetFileIdKey(BitConverter.ToInt64(d.Slice(at)), out int key) && key > 0 ? (uint)key : 0;
    }

    // A larger identifier is a misread unless a file of 64-bit identifiers names an element so.
    private static bool IsElement(uint id, int width) => id is > 0 and <= 50_000_000 || width == 8 && TfBlockDeserializer.IsNamedKey(unchecked((int)id));
}
