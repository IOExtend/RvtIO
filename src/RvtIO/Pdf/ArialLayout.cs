namespace RvtIO.Pdf;

/// <summary>The text layout Revit uses for Arial, at 384 dpi in whole pixels. Widths come from the advances of the
/// font the text is drawn with, which RVTIO_FONTS can replace; line metrics are those of Arial.</summary>
internal static class ArialLayout
{
    private const double MillimetresPerPixel = 25.4 / 384;
    internal const double HalfPixelMillimetres = MillimetresPerPixel / 2;

    /// <summary>The largest em, in pixels, whose line metrics the Windows layout takes from its hinted sizes. Above
    /// it they are linear in the size.</summary>
    private const long LargestHintedEm = 254;

    internal static bool TryMeasure(PdfTrueTypeFont drawn, string text, double sizeMm, out double width, out double ascent,
        bool allowOtherSizes = false)
    {
        width = ascent = 0;
        // Shared symbol annotations use the verified 12 pt layout. Title block labels use their saved size.
        return (allowOtherSizes || Math.Abs(sizeMm - 64 * MillimetresPerPixel) <= 1e-6)
            && TryMeasureAtSize(drawn, text, sizeMm, out width, out ascent);
    }

    internal static double SnapWidth(double width) => Math.Round(width / MillimetresPerPixel) * MillimetresPerPixel;

    internal static double? MeasureRevisionHeading(PdfTrueTypeFont drawn, string text, double capHeightMm)
    {
        // Revit measures regular Arial at a 136-pixel em and scales the 98-pixel cap to the saved height.
        const double emSize = 136 * MillimetresPerPixel;
        const double capHeight = 98 * MillimetresPerPixel;
        return text.Length > 0 && TryMeasureAtSize(drawn, text, emSize, out double width, out _)
            ? width * capHeightMm / capHeight : null;
    }

    internal static bool TryMeasureAtSize(PdfTrueTypeFont drawn, string text, double sizeMm, out double width, out double ascent)
        => TryMeasureAtSize(drawn, text, sizeMm, out width, out ascent, out _);

    internal static bool TryMeasureAtSize(PdfTrueTypeFont drawn, string text, double sizeMm, out double width, out double ascent,
        out double height, bool bold = false)
    {
        width = ascent = height = 0;
        if (!TryPixels(sizeMm, out long em)) return false;
        var font = PdfFonts.FindBundled("Arial", bold)!;
        long pixels = 0;
        foreach (char character in text)
            pixels += Scale(drawn.AdvanceOf(drawn.GlyphOf(character)), em, drawn.UnitsPerEm);
        var line = LineMetrics("Arial", bold, italic: false, font, em);
        width = pixels * MillimetresPerPixel;
        ascent = line.Ascent * MillimetresPerPixel;
        height = line.Height * MillimetresPerPixel;
        return width > 0 && ascent > 0;
    }

    /// <summary>The ascent of a face at a size in the Windows layout at 384 dpi, in millimetres. It fails for a face
    /// that no bundled font stands in for.</summary>
    internal static bool TryMeasureAscent(string face, bool bold, bool italic, double sizeMm, out double ascent)
    {
        ascent = 0;
        if (string.IsNullOrEmpty(face) || !TryPixels(sizeMm, out long em)
            || PdfFonts.FindBundled(face, bold, italic) is not { } font) return false;
        ascent = LineMetrics(face, bold, italic, font, em).Ascent * MillimetresPerPixel;
        return ascent > 0;
    }

    private static bool TryPixels(double sizeMm, out long em)
    {
        double pixels = Math.Round(sizeMm / MillimetresPerPixel);
        bool valid = pixels is > 0 and <= int.MaxValue;
        em = valid ? (long)pixels : 0;
        return valid;
    }

    /// <summary>Font units as pixels, rounded to the nearest pixel.</summary>
    private static long Scale(long units, long em, int unitsPerEm = 2048) => (units * em + unitsPerEm / 2) / unitsPerEm;

    private static (long Ascent, long Height) LineMetrics(string face, bool bold, bool italic, PdfTrueTypeFont font, long em)
    {
        // Fitted to the line metrics Windows reports for Arial 7.07 and Courier New 6.95 at 5 to 40 pt.
        (int Ascent, int Height)? hinted = em > LargestHintedEm ? null : (face.ToUpperInvariant(), bold, italic) switch
        {
            ("ARIAL", false, false) => (1837, 2283),
            ("ARIAL", true, false) => (1899, 2347),
            ("ARIAL", false, true) => (1836, 2280),
            ("ARIAL", true, true) => (1885, 2330),
            ("COURIER NEW", false, false) => (1634, 2195),
            ("COURIER NEW", true, false) => (1713, 2325),
            ("COURIER NEW", false, true) => (1668, 2230),
            ("COURIER NEW", true, true) => (1732, 2347),
            _ => null,
        };
        if (hinted is { } units) return (Scale(units.Ascent, em), Scale(units.Height, em));
        long ascent = Scale(font.Ascent, em);
        return (ascent, ascent + Scale(-font.Descent, em));
    }
}
