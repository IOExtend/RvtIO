using System.Runtime.InteropServices;
using System.Text;

namespace RvtIO.Pdf;

internal static class WindowsArialLayout
{
    private const double MillimetresPerPixel = 25.4 / 384;
    internal const double HalfPixelMillimetres = MillimetresPerPixel / 2;

    internal static bool TryMeasure(string text, double sizeMm, out double width, out double ascent,
        bool allowOtherSizes = false)
    {
        width = ascent = 0;
        // Shared symbol annotations use the verified 12 pt layout. Title block labels use their saved size.
        return (allowOtherSizes || Math.Abs(sizeMm - 64 * MillimetresPerPixel) <= 1e-6)
            && TryMeasureAtSize(text, sizeMm, out width, out ascent);
    }

    internal static double SnapWidth(double width) => Math.Round(width / MillimetresPerPixel) * MillimetresPerPixel;

    internal static double? MeasureRevisionHeading(string text, double capHeightMm)
    {
        // Revit measures regular Arial at a 136-pixel em and scales the 98-pixel cap to the saved height.
        const double emSize = 136 * MillimetresPerPixel;
        const double capHeight = 98 * MillimetresPerPixel;
        return text.Length > 0 && TryMeasureAtSize(text, emSize, out double width, out _)
            ? width * capHeightMm / capHeight : null;
    }

    internal static bool TryMeasureAtSize(string text, double sizeMm, out double width, out double ascent)
        => TryMeasureAtSize(text, sizeMm, out width, out ascent, out _);

    internal static bool TryMeasureAtSize(string text, double sizeMm, out double width, out double ascent,
        out double height, bool bold = false)
    {
        width = ascent = height = 0;
        double pixels = Math.Round(sizeMm / MillimetresPerPixel);
        if (!OperatingSystem.IsWindows() || !(pixels is > 0 and <= int.MaxValue)) return false;
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint font = CreateFontW(-(int)pixels, 0, 0, 0, bold ? 700 : 400, 0, 0, 0, 1, 0, 0, 0, 0, "Arial");
        nint previous = 0;
        try
        {
            if (font == 0) return false;
            previous = SelectObject(dc, font);
            var face = new StringBuilder(32);
            if (previous == 0 || previous == -1 || GetTextFaceW(dc, face.Capacity, face) == 0
                || !string.Equals(face.ToString(), "Arial", StringComparison.OrdinalIgnoreCase)
                || !GetTextExtentPoint32W(dc, text, text.Length, out var size)
                || !GetTextMetricsW(dc, out var metrics))
                return false;
            width = size.Width * MillimetresPerPixel;
            ascent = metrics.Ascent * MillimetresPerPixel;
            height = metrics.Height * MillimetresPerPixel;
            return width > 0 && ascent > 0;
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(dc, previous);
            if (font != 0) DeleteObject(font);
            DeleteDC(dc);
        }
    }

    /// <summary>The ascent of a face at a size in the system layout at 384 dpi, in millimetres. It fails when the
    /// system has no such face, since it would then substitute another one.</summary>
    internal static bool TryMeasureAscent(string face, bool bold, bool italic, double sizeMm, out double ascent)
    {
        ascent = 0;
        double pixels = Math.Round(sizeMm / MillimetresPerPixel);
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(face) || !(pixels is > 0 and <= int.MaxValue)) return false;
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint font = CreateFontW(-(int)pixels, 0, 0, 0, bold ? 700 : 400, italic ? 1u : 0u, 0, 0, 1, 0, 0, 0, 0, face);
        nint previous = 0;
        try
        {
            if (font == 0) return false;
            previous = SelectObject(dc, font);
            var selected = new StringBuilder(32);
            if (previous == 0 || previous == -1 || GetTextFaceW(dc, selected.Capacity, selected) == 0
                || !string.Equals(selected.ToString(), face, StringComparison.OrdinalIgnoreCase)
                || !GetTextMetricsW(dc, out var metrics))
                return false;
            ascent = metrics.Ascent * MillimetresPerPixel;
            return ascent > 0;
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(dc, previous);
            if (font != 0) DeleteObject(font);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Explicit, Size = 60)]
    private struct TextMetrics
    {
        [FieldOffset(0)]
        public int Height;
        [FieldOffset(4)]
        public int Ascent;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateCompatibleDC(nint device);

    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeout, uint charSet, uint outputPrecision, uint clipPrecision,
        uint quality, uint pitchAndFamily, string face);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint SelectObject(nint device, nint obj);

    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetTextFaceW(nint device, int count, StringBuilder face);

    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTextExtentPoint32W(nint device, string text, int count, out TextSize size);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTextMetricsW(nint device, out TextMetrics metrics);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int DeleteObject(nint obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int DeleteDC(nint device);
}
