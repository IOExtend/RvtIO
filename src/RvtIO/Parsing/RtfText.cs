using System.Globalization;
using System.Text;

namespace RvtIO.Parsing;

/// <summary>
/// Reads the plain text of an RTF string as Revit stores it for a text note (\rtf1\ansi\ansicpg1251...).
/// Destinations (font and color tables, generator, pictures) are skipped; \par and \line become newlines, \tab a tab,
/// and a \uNNNN Unicode character keeps its own code unit instead of being decoded again with the byte runs. The bytes
/// of a code page run are decoded as strict UTF-8 first (Revit writes UTF-8 text inside the RTF of many files) and then
/// with the code page the file declares (Windows-1251 or Windows-1252), so a run declared with \ansicpg is not mixed
/// with the bytes of another.
/// </summary>
internal static class RtfText
{
    /// <summary>A run of the text: bytes of a code page, or one Unicode character taken from a \uNNNN escape.</summary>
    private sealed record Segment(byte[]? Bytes, char? Character, int CodePage, bool Underlined, bool Italic);

    /// <summary>Parses an RTF string.</summary>
    /// <param name="data">The bytes that hold the RTF.</param>
    /// <param name="start">The offset of the opening brace.</param>
    /// <param name="end">The offset one past the last byte to read.</param>
    /// <returns>The plain text, the font size in points when the RTF declares one, or null when the bytes are not an
    /// RTF string.</returns>
    public static (string Text, double? FontSizePoints)? Parse(ReadOnlySpan<byte> data, int start, int end)
        => Parse(data, start, end, out _);

    internal static (string Text, double? FontSizePoints)? Parse(ReadOnlySpan<byte> data, int start, int end, out bool underlined)
        => Parse(data, start, end, out underlined, out _);

    /// <summary>Parses an RTF string and tells whether all of its visible text is underlined or italic.</summary>
    internal static (string Text, double? FontSizePoints)? Parse(ReadOnlySpan<byte> data, int start, int end, out bool underlined,
        out bool italic)
    {
        underlined = false;
        italic = false;
        if (start < 0 || end > data.Length || start + 6 > end) return null;
        if (data[start] != (byte)'{' || data[start + 1] != (byte)'\\') return null;
        if (data[start + 2] != (byte)'r' || data[start + 3] != (byte)'t' || data[start + 4] != (byte)'f'
            || data[start + 5] != (byte)'1') return null;

        var segments = new List<Segment>();
        var bytes = new List<byte>();
        double? fontSize = null;
        int codePage = 1251;
        int depth = 0;
        int skipFrom = -1;
        // The fallback characters a \uNNNN escape leaves to skip, and the \ucN count of the current group.
        int fallback = 0;
        int fallbackLength = 1;
        var fallbackStack = new Stack<int>();
        var codePageStack = new Stack<int>();
        var underlineStack = new Stack<bool>();
        bool underline = false;
        var slantStack = new Stack<bool>();
        bool slant = false;

        void Flush()
        {
            if (bytes.Count == 0) return;
            segments.Add(new Segment(bytes.ToArray(), null, codePage, underline, slant));
            bytes.Clear();
        }

        int i = start;
        while (i < end)
        {
            byte b = data[i];
            if (b == (byte)'{')
            {
                depth++;
                fallbackStack.Push(fallbackLength);
                codePageStack.Push(codePage);
                underlineStack.Push(underline);
                slantStack.Push(slant);
                fallback = 0;
                int word = i + 1;
                if (word + 1 < end && data[word] == (byte)'\\' && data[word + 1] == (byte)'*')
                {
                    if (skipFrom < 0) skipFrom = depth;
                    i += 2;
                    continue;
                }
                if (word < end && data[word] == (byte)'\\'
                    && IsDestination(ControlWordName(data, word + 1, end)) && skipFrom < 0) skipFrom = depth;
                i++;
                continue;
            }
            if (b == (byte)'}')
            {
                if (skipFrom == depth) skipFrom = -1;
                // The run is closed before the code page of the group is restored: its bytes belong to the page that
                // was in force where they stand.
                Flush();
                depth = Math.Max(0, depth - 1);
                if (codePageStack.Count > 0) codePage = codePageStack.Pop();
                if (underlineStack.Count > 0) underline = underlineStack.Pop();
                if (slantStack.Count > 0) slant = slantStack.Pop();
                if (fallbackStack.Count > 0) fallbackLength = fallbackStack.Pop();
                fallback = 0;
                i++;
                if (depth == 0) break;
                continue;
            }
            if (b == (byte)'\\')
            {
                if (i + 1 >= end) { i++; continue; }
                byte next = data[i + 1];
                // A fallback unit of a \uNNNN escape: one hex escape or one escaped literal counts as one character.
                if (skipFrom < 0 && fallback > 0)
                {
                    if (next == (byte)'\'' && i + 3 < end && IsHex(data[i + 2]) && IsHex(data[i + 3]))
                    {
                        fallback--;
                        i += 4;
                        continue;
                    }
                    if (next is (byte)'*' or (byte)'{' or (byte)'}' or (byte)'\\')
                    {
                        fallback--;
                        i += 2;
                        continue;
                    }
                }
                if (next is (byte)'*' or (byte)'{' or (byte)'}' or (byte)'\\')
                {
                    if (skipFrom < 0 && next != (byte)'*') bytes.Add(next);
                    i += 2;
                    continue;
                }
                if (next == (byte)'\'')
                {
                    if (i + 3 < end && IsHex(data[i + 2]) && IsHex(data[i + 3]))
                    {
                        if (skipFrom < 0)
                            bytes.Add((byte)Convert.ToInt32(((char)data[i + 2]).ToString()
                                + (char)data[i + 3], 16));
                        i += 4;
                        continue;
                    }
                    i += 2;
                    continue;
                }
                if (next == (byte)'u' && i + 2 < end && (data[i + 2] == (byte)'-' || IsDigit(data[i + 2])))
                {
                    int at = i + 2;
                    int sign = 1;
                    if (data[at] == (byte)'-') { sign = -1; at++; }
                    int code = 0;
                    while (at < end && IsDigit(data[at])) { code = code * 10 + (data[at] - '0'); at++; }
                    code *= sign;
                    if (code < 0) code += 65536;
                    if (skipFrom < 0 && code is > 0 and <= 0xFFFF)
                    {
                        // A Unicode character is not a byte of the code page: it is added to the text as it is, and the
                        // fallback characters the escape repeats for a reader without Unicode are skipped below.
                        Flush();
                        segments.Add(new Segment(null, (char)code, codePage, underline, slant));
                        fallback = fallbackLength;
                    }
                    if (at < end && data[at] == (byte)' ') at++;
                    i = at;
                    continue;
                }
                int wordStart = i + 1;
                int wordEnd = wordStart;
                while (wordEnd < end && char.IsAsciiLetter((char)data[wordEnd])) wordEnd++;
                string name = Encoding.ASCII.GetString(data[wordStart..wordEnd]);
                int number = int.MinValue;
                int numberEnd = wordEnd;
                if (numberEnd < end && data[numberEnd] == (byte)'-') numberEnd++;
                while (numberEnd < end && IsDigit(data[numberEnd])) numberEnd++;
                if (numberEnd > wordEnd) int.TryParse(Encoding.ASCII.GetString(data[wordEnd..numberEnd]),
                    NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
                if (numberEnd < end && data[numberEnd] == (byte)' ') numberEnd++;
                if (skipFrom < 0)
                {
                    switch (name)
                    {
                        case "par" or "line": bytes.Add((byte)'\n'); break;
                        case "tab": bytes.Add((byte)'\t'); break;
                        case "fs" when number > 0: fontSize = number / 2.0; break;
                        case "ul" or "ulnone" or "plain":
                            Flush();
                            underline = name == "ul" && number != 0;
                            if (name == "plain") slant = false;
                            break;
                        case "i":
                            Flush();
                            slant = number != 0;
                            break;
                        // The standard control word is \ansicpg; Revit also writes \ansicp, which is accepted as an
                        // alias. A new code page starts a new run so the bytes of two pages are never decoded together.
                        case "ansicpg" or "ansicp" when number > 0:
                            Flush();
                            codePage = number;
                            break;
                        case "uc" when number >= 0: fallbackLength = number; break;
                    }
                }
                i = numberEnd;
                continue;
            }
            if (skipFrom < 0)
            {
                if (fallback > 0) fallback--;
                else if (b >= 0x20 || b == (byte)'\t') bytes.Add(b);
            }
            i++;
        }
        Flush();

        var builder = new StringBuilder();
        bool hasUnderline = false, hasPlain = false;
        bool hasSlanted = false, hasUpright = false;
        foreach (var segment in segments)
        {
            string text = segment.Character is char character ? character.ToString() : DecodeBytes(segment.Bytes!, segment.CodePage);
            builder.Append(text);
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (segment.Underlined) hasUnderline = true;
            else hasPlain = true;
            if (segment.Italic) hasSlanted = true;
            else hasUpright = true;
        }
        underlined = hasUnderline && !hasPlain;
        italic = hasSlanted && !hasUpright;
        string plain = builder.ToString().Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
        return (plain, fontSize);
    }

    /// <summary>True when every font of the RTF font table is Arial and no run of the text is bold or italic: the
    /// text is laid out with the regular Arial of the system, as Revit lays out a title block text.</summary>
    /// <param name="data">The bytes that hold the RTF.</param>
    /// <param name="start">The offset of the opening brace.</param>
    /// <param name="end">The offset one past the last byte to read.</param>
    internal static bool IsRegularArial(byte[] data, int start, int end)
        // \b and \i switch a style on; \b0 and \i0 switch it off.
        => ArialBody(data, start, end) is { } body
            && !System.Text.RegularExpressions.Regex.IsMatch(body, @"\\[bi](?:[1-9]\d*)?(?![A-Za-z0-9])");

    /// <summary>The RTF after its font table when every font of the table is Arial, else null.</summary>
    internal static string? ArialBody(byte[] data, int start, int end)
    {
        if (start < 0 || end > data.Length || start + 6 > end
            || data[start] != (byte)'{' || data[start + 1] != (byte)'\\') return null;
        string rtf = Encoding.Latin1.GetString(data, start, end - start);
        int table = rtf.IndexOf("\\fonttbl", StringComparison.Ordinal);
        if (table < 0) return null;
        int depth = 0, tableEnd = -1;
        for (int i = table; i < rtf.Length; i++)
        {
            if (rtf[i] == '{') depth++;
            else if (rtf[i] == '}' && --depth < 0) { tableEnd = i; break; }
        }
        if (tableEnd < 0) return null;
        var fonts = System.Text.RegularExpressions.Regex.Matches(rtf[table..tableEnd], @"\{(?:\\[A-Za-z]+-?\d*)+ ([^;{}\\]+);\}");
        if (fonts.Count == 0 || fonts.Any(font => !font.Groups[1].Value.Trim().Equals("Arial", StringComparison.OrdinalIgnoreCase)))
            return null;
        return rtf[tableEnd..];
    }

    /// <summary>Decodes the bytes of one code page run: strict UTF-8 first (Revit writes UTF-8 text inside the RTF of many
    /// files), else the declared code page.</summary>
    private static string DecodeBytes(byte[] bytes, int codePage)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            var builder = new StringBuilder(bytes.Length);
            foreach (byte b in bytes) builder.Append(DecodeByte(b, codePage));
            return builder.ToString();
        }
    }

    private static bool IsDestination(string name) => name is "fonttbl" or "colortbl" or "stylesheet" or "info"
        or "pict" or "object" or "header" or "footer" or "field" or "generator" or "listtable" or "listoverridetable"
        or "rsidtbl" or "xmlnstbl" or "themedata" or "colorschememapping" or "datastore" or "latentstyles"
        or "filetbl" or "revtbl" or "pn" or "fldinst" or "fldrslt" or "bkmkstart" or "bkmkend";

    private static string ControlWordName(ReadOnlySpan<byte> data, int start, int end)
    {
        int at = start;
        while (at < end && char.IsAsciiLetter((char)data[at])) at++;
        return Encoding.ASCII.GetString(data[start..at]);
    }

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static bool IsHex(byte b) => IsDigit(b) || b is >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

    /// <summary>A single byte of the fallback code page: Windows-1251 for a Russian file, Windows-1252 otherwise.</summary>
    private static char DecodeByte(int value, int codePage)
    {
        if (value < 0x80) return (char)value;
        if (codePage == 1251)
        {
            if (value == 0xA8) return '\u0401';
            if (value == 0xB8) return '\u0451';
            if (value >= 0xC0) return (char)(0x0410 + (value - 0xC0));
            return value switch
            {
                0x80 => '\u0402', 0x81 => '\u0403', 0x82 => '\u201A', 0x83 => '\u0453', 0x84 => '\u201E',
                0x85 => '\u2026', 0x86 => '\u2020', 0x87 => '\u2021', 0x88 => '\u20AC', 0x89 => '\u2030',
                0x8A => '\u0409', 0x8B => '\u2039', 0x8C => '\u040A', 0x8D => '\u040C', 0x8E => '\u040B',
                0x8F => '\u040F', 0x90 => '\u0452', 0x91 => '\u2018', 0x92 => '\u2019', 0x93 => '\u201C',
                0x94 => '\u201D', 0x95 => '\u2022', 0x96 => '\u2013', 0x97 => '\u2014', 0x99 => '\u2122',
                0x9A => '\u0459', 0x9B => '\u203A', 0x9C => '\u045A', 0x9D => '\u045C', 0x9E => '\u045B',
                0x9F => '\u045F', 0xA0 => '\u00A0', 0xA1 => '\u040E', 0xA2 => '\u045E', 0xA3 => '\u0408',
                0xA4 => '\u00A4', 0xA5 => '\u0490', 0xA6 => '\u00A6', 0xA7 => '\u00A7', 0xA9 => '\u00A9',
                0xAA => '\u0404', 0xAB => '\u00AB', 0xAC => '\u00AC', 0xAD => '\u00AD', 0xAE => '\u00AE',
                0xAF => '\u0407', 0xB0 => '\u00B0', 0xB1 => '\u00B1', 0xB2 => '\u0406', 0xB3 => '\u0456',
                0xB4 => '\u0491', 0xB5 => '\u00B5', 0xB6 => '\u00B6', 0xB7 => '\u00B7', 0xB9 => '\u2116',
                0xBA => '\u0454', 0xBB => '\u00BB', 0xBC => '\u0458', 0xBD => '\u0405', 0xBE => '\u0455',
                0xBF => '\u0457',
                _ => '\uFFFD',
            };
        }
        return value switch
        {
            0x80 => '\u20AC', 0x82 => '\u201A', 0x83 => '\u0192', 0x84 => '\u201E', 0x85 => '\u2026',
            0x86 => '\u2020', 0x87 => '\u2021', 0x88 => '\u02C6', 0x89 => '\u2030', 0x8A => '\u0160',
            0x8B => '\u2039', 0x8C => '\u0152', 0x8E => '\u017D', 0x91 => '\u2018', 0x92 => '\u2019',
            0x93 => '\u201C', 0x94 => '\u201D', 0x95 => '\u2022', 0x96 => '\u2013', 0x97 => '\u2014',
            0x98 => '\u02DC', 0x99 => '\u2122', 0x9A => '\u0161', 0x9B => '\u203A', 0x9C => '\u0153',
            0x9E => '\u017E', 0x9F => '\u0178',
            _ => (char)value,
        };
    }
}
