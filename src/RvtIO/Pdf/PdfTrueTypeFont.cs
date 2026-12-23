using System.Buffers.Binary;
using System.Text;

namespace RvtIO.Pdf;

/// <summary>
/// A TrueType font embedded in a PDF as a Type0 font with Identity-H encoding, so that text in any script the font
/// covers (Cyrillic, for one) is written as real, selectable text. The whole font file is embedded; the widths of the
/// placed glyphs and a ToUnicode map are written for the characters the document uses.
/// </summary>
public sealed class PdfTrueTypeFont
{
    private readonly byte[] _file;
    private readonly Dictionary<int, int> _glyphByCode;
    private readonly int[] _advances;
    private readonly int _unitsPerEm;
    private readonly PdfTrueTypeFont? _source;

    /// <summary>Parses a TrueType font file.</summary>
    /// <param name="path">The path of a .ttf file.</param>
    /// <exception cref="NotSupportedException">The file is not a TrueType font with a Unicode cmap.</exception>
    public PdfTrueTypeFont(string path) : this(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path)) { }

    /// <summary>Parses TrueType font bytes.</summary>
    /// <param name="file">The font file.</param>
    /// <param name="name">The PostScript base name written into the PDF.</param>
    /// <exception cref="NotSupportedException">The file is not a TrueType font with a Unicode cmap,
    /// or its tables are truncated or corrupt.</exception>
    public PdfTrueTypeFont(byte[] file, string name)
    {
        ArgumentNullException.ThrowIfNull(file);
        _file = file;
        _glyphByCode = new();
        Name = string.IsNullOrWhiteSpace(name) ? "RvtIOFont" : name;
        try
        {
            if (file.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(file) != 0x00010000)
                throw new NotSupportedException("Only a TrueType font (0x00010000) is supported.");

            var tables = new Dictionary<string, (int Offset, int Length)>(StringComparer.Ordinal);
            int count = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
            for (int i = 0; i < count; i++)
            {
                int at = 12 + i * 16;
                Need(file, at, 16, "table directory");
                string tag = Encoding.ASCII.GetString(file, at, 4);
                int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8));
                int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 12));
                Need(file, offset, length, tag);
                tables[tag] = (offset, length);
            }
            if (!tables.TryGetValue("head", out var head) || !tables.TryGetValue("hhea", out var hhea)
                || !tables.TryGetValue("maxp", out var maxp) || !tables.TryGetValue("hmtx", out var hmtx)
                || !tables.TryGetValue("cmap", out var cmap))
                throw new NotSupportedException("The font lacks head, hhea, maxp, hmtx or cmap.");
            Need(file, head.Offset, 44, "head");
            Need(file, hhea.Offset, 36, "hhea");
            Need(file, maxp.Offset, 6, "maxp");
            Need(file, cmap.Offset, 4, "cmap");

            _unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(head.Offset + 18));
            if (_unitsPerEm == 0) throw new NotSupportedException("The font declares no units per em.");
            XMin = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(head.Offset + 36));
            YMin = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(head.Offset + 38));
            XMax = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(head.Offset + 40));
            YMax = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(head.Offset + 42));

            if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 90
                && BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(os2.Offset)) >= 2)
                CapHeight = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(os2.Offset + 88));
            // Revit stores text heights as cap heights of Arial. Liberation Sans and Arimo keep the advance widths of
            // Arial but draw shorter capitals (1409 against 1467 of 2048 units), so their own cap height would set
            // every em about 4% larger than Revit's and widen each text by as much. They take the cap height of
            // Arial instead, so a text lands at Revit's size and width; only its capitals stay a little shorter.
            if (_unitsPerEm == 2048 && IsArialMetricClone(Name)) CapHeight = ArialCapHeight;
            // Liberation Mono and Cousine stand in for Courier New the same way, with its cap height (1349 against 1170).
            else if (_unitsPerEm == 2048 && IsCourierNewMetricClone(Name)) CapHeight = CourierNewCapHeight;
            if (tables.TryGetValue("post", out var post) && post.Length >= 12)
            {
                UnderlinePosition = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(post.Offset + 8));
                UnderlineThickness = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(post.Offset + 10));
            }
            // The substitutes draw their underlines at other heights than Arial and Courier New do.
            if (_unitsPerEm == 2048 && IsArialMetricClone(Name)) UnderlinePosition = ArialUnderlinePosition;
            else if (_unitsPerEm == 2048 && IsCourierNewMetricClone(Name)) UnderlinePosition = CourierNewUnderlinePosition;
            Ascent = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(hhea.Offset + 4));
            Descent = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(hhea.Offset + 6));
            LineGap = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(hhea.Offset + 8));
            int metrics = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(hhea.Offset + 34));
            int glyphs = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(maxp.Offset + 4));
            if (metrics < 1) throw new NotSupportedException("The font has no horizontal metrics.");
            Need(file, hmtx.Offset, (long)(metrics - 1) * 4 + 2, "hmtx");
            _advances = new int[Math.Max(glyphs, 1)];
            for (int gid = 0; gid < glyphs; gid++)
            {
                int at = hmtx.Offset + Math.Min(gid, metrics - 1) * 4;
                _advances[gid] = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
            }

            ReadCmap(file, cmap);
            if (_glyphByCode.Count == 0) throw new NotSupportedException("The font has no Unicode cmap for the BMP.");
        }
        catch (ArgumentOutOfRangeException exception)
        {
            // Every out-of-range table read is a truncated or corrupt font, reported as
            // unsupported so a caller trying candidates falls through to the next one.
            throw new NotSupportedException("Truncated or corrupt TrueType font.", exception);
        }
    }

    /// <summary>The same font file drawn at another width and under other line metrics.</summary>
    private PdfTrueTypeFont(PdfTrueTypeFont source, double widthScale, int ascent, int descent, int lineGap, int capHeight)
    {
        _source = source;
        _file = source._file;
        _glyphByCode = source._glyphByCode;
        _advances = source._advances;
        _unitsPerEm = source._unitsPerEm;
        Name = source.Name;
        (XMin, YMin, XMax, YMax) = (source.XMin, source.YMin, source.XMax, source.YMax);
        (UnderlinePosition, UnderlineThickness) = (source.UnderlinePosition, source.UnderlineThickness);
        WidthScale = widthScale;
        (Ascent, Descent, LineGap, CapHeight) = (ascent, descent, lineGap, capHeight);
    }

    /// <summary>A copy over the same file that is drawn <paramref name="widthScale"/> times as wide and laid out by the
    /// given line metrics. <see cref="AdvanceOf"/> of the copy stays unscaled.</summary>
    internal PdfTrueTypeFont WithLayout(double widthScale, int ascent, int descent, int lineGap, int capHeight) =>
        new(Embedded, widthScale, ascent, descent, lineGap, capHeight);

    /// <summary>The font whose file and metrics are written into the PDF: this font, or the one a copy was made
    /// from.</summary>
    internal PdfTrueTypeFont Embedded => _source ?? this;

    /// <summary>Whether this is a copy with a width of its own.</summary>
    internal bool IsScaled => _source != null;

    /// <summary>How wide the glyphs are drawn against their advances; 1 unless the font is a scaled copy.</summary>
    internal double WidthScale { get; } = 1;

    /// <summary>Whether two fonts can share one font object of a PDF: the same file under the same name.</summary>
    internal bool HasSameFile(PdfTrueTypeFont other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal) && _file.AsSpan().SequenceEqual(other._file);

    /// <summary>The underline position of Arial, in its 2048 units per em.</summary>
    internal const int ArialUnderlinePosition = -217;

    /// <summary>The underline position of Courier New, in its 2048 units per em.</summary>
    internal const int CourierNewUnderlinePosition = -477;

    /// <summary>The OS/2 cap height of regular Arial in its 2048 units per em (bold and italic store 1466, bold
    /// italic 1465).</summary>
    internal const int ArialCapHeight = 1467;

    /// <summary>Whether a font file name is one of the Arial substitutes that keep the advance widths of Arial:
    /// Liberation Sans or Arimo, in any style.</summary>
    internal static bool IsArialMetricClone(string name) =>
        name.StartsWith("LiberationSans", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Arimo", StringComparison.OrdinalIgnoreCase);

    /// <summary>The OS/2 cap height of regular Courier New in its 2048 units per em, which sets the size Revit prints a
    /// Courier New text at.</summary>
    internal const int CourierNewCapHeight = 1170;

    /// <summary>Whether a font file name is one of the Courier New substitutes that keep its advance widths: Liberation
    /// Mono or Cousine, in any style.</summary>
    internal static bool IsCourierNewMetricClone(string name) =>
        name.StartsWith("LiberationMono", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Cousine", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the font lays text out as Arial of its style does: Arial itself, or Liberation Sans or Arimo,
    /// which keep its advance widths and vertical metrics. A narrow or scaled font does not.</summary>
    internal bool HasArialMetrics => !IsScaled && (IsArialFile(Name)
        || _unitsPerEm == 2048 && IsArialMetricClone(Name)
            && !Name.StartsWith("LiberationSansNarrow", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a font file name is one that Windows or macOS gives Arial in any of its four styles.</summary>
    private static bool IsArialFile(string name) => name.ToUpperInvariant() is "ARIAL"
        or "ARIALBD" or "ARIAL BOLD" or "ARIALI" or "ARIAL ITALIC" or "ARIALBI" or "ARIAL BOLD ITALIC";

    /// <summary>Requires <c>[offset, offset + length)</c> to lie inside the file.</summary>
    /// <exception cref="NotSupportedException">The font is truncated: the table does not fit.</exception>
    private static void Need(byte[] file, long offset, long length, string what)
    {
        if (offset < 0 || length < 0 || offset + length > file.Length)
            throw new NotSupportedException($"Truncated TrueType font: {what} runs past the end of the file.");
    }

    /// <summary>The PostScript base name of the font.</summary>
    public string Name { get; }

    /// <summary>Units per em of the font.</summary>
    public int UnitsPerEm => _unitsPerEm;

    /// <summary>The glyph id of a character, 0 (the notdef glyph) when the font has none.</summary>
    /// <param name="code">A UTF-16 code unit.</param>
    public int GlyphOf(char code) => _glyphByCode.TryGetValue(code, out int gid) ? gid : 0;

    /// <summary>The width of a glyph in the units of the font (1/UnitsPerEm of the em).</summary>
    /// <param name="glyph">The glyph id.</param>
    public int AdvanceOf(int glyph) => glyph >= 0 && glyph < _advances.Length ? _advances[glyph] : 0;

    internal int XMin { get; }
    internal int YMin { get; }
    internal int XMax { get; }
    internal int YMax { get; }
    internal int Ascent { get; }
    internal int CapHeight { get; }
    internal int Descent { get; }
    internal int LineGap { get; }
    internal int UnderlinePosition { get; }
    internal int UnderlineThickness { get; }

    /// <summary>The font file, embedded whole.</summary>
    internal byte[] File_ => _file;

    private void ReadCmap(byte[] file, (int Offset, int Length) cmap)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(cmap.Offset + 2));
        int best = -1, bestScore = -1;
        for (int i = 0; i < count; i++)
        {
            int at = cmap.Offset + 4 + i * 8;
            Need(file, at, 8, "cmap encoding record");
            int platform = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
            int encoding = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 2));
            int offset = cmap.Offset + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 4));
            Need(file, offset, 2, "cmap subtable");
            int format = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(offset));
            int score = (platform, encoding, format) switch
            {
                (3, 10, 12) => 5,
                (3, 1, 4) => 4,
                (0, _, 12) => 3,
                (0, _, 4) => 2,
                _ => 0,
            };
            if (score > bestScore) { bestScore = score; best = offset; }
        }
        if (best < 0) return;
        int bestFormat = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(best));
        if (bestFormat == 4) ReadFormat4(file, best);
        else if (bestFormat == 12) ReadFormat12(file, best);
    }

    private void ReadFormat4(byte[] file, int at)
    {
        Need(file, at, 8, "cmap format 4 header");
        int segments = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 6)) / 2;
        Need(file, at, 16L + segments * 8L, "cmap format 4");
        int endCodes = at + 14;
        int startCodes = endCodes + segments * 2 + 2;
        int deltas = startCodes + segments * 2;
        int rangeOffsets = deltas + segments * 2;
        for (int seg = 0; seg < segments; seg++)
        {
            int end = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(endCodes + seg * 2));
            int start = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(startCodes + seg * 2));
            int delta = BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(deltas + seg * 2));
            int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(rangeOffsets + seg * 2));
            for (int code = start; code <= end && code <= 0xFFFF; code++)
            {
                if (code == 0xFFFF) break;
                int glyph;
                if (rangeOffset == 0)
                {
                    glyph = (code + delta) & 0xFFFF;
                }
                else
                {
                    int address = rangeOffsets + seg * 2 + rangeOffset + (code - start) * 2;
                    if (address + 2 > file.Length) continue;
                    glyph = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(address));
                    if (glyph != 0) glyph = (glyph + delta) & 0xFFFF;
                }
                if (glyph != 0 && !_glyphByCode.ContainsKey(code)) _glyphByCode[code] = glyph;
            }
        }
    }

    private void ReadFormat12(byte[] file, int at)
    {
        Need(file, at, 16, "cmap format 12 header");
        long groups = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 12));
        if (groups < 0 || 16 + groups * 12 > file.Length - (long)at)
            throw new NotSupportedException("Truncated TrueType font: cmap format 12 lists more groups than fit.");
        for (long g = 0; g < groups; g++)
        {
            int entry = at + 16 + (int)(g * 12);
            int start = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry));
            int end = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 4));
            int glyph = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 8));
            for (int code = start; code <= end && code <= 0xFFFF; code++)
            {
                if (_glyphByCode.ContainsKey(code)) continue;
                _glyphByCode[code] = glyph + (code - start);
            }
        }
    }
}
