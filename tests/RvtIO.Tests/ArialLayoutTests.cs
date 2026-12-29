using RvtIO.Pdf;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The managed Arial layout at 384 dpi. The pinned pixels must be the same on every system.</summary>
public class ArialLayoutTests
{
    private const double Pixel = 25.4 / 384;
    private static PdfTrueTypeFont Sans => PdfFonts.LoadBundled("LiberationSans-Regular");

    // Up to 254 px the line metrics are the fitted ones of Windows, above it they are linear in the size.
    [Theory]
    [InlineData("A101", 64, false, 151, 57, 71)]
    [InlineData("A101", 64, true, 154, 59, 73)]
    [InlineData("Level 1", 100, false, 324, 90, 111)]
    [InlineData("План этажа", 100, false, 545, 90, 111)]
    [InlineData("W", 254, false, 240, 228, 283)]
    [InlineData("W", 255, false, 241, 231, 285)]
    [InlineData("W", 254, true, 240, 236, 291)]
    [InlineData("W", 255, true, 241, 231, 285)]
    public void TryMeasureAtSize_GivesWholePixels(string text, int em, bool bold, int width, int ascent, int height)
    {
        Assert.True(ArialLayout.TryMeasureAtSize(PdfFonts.FindBundled("Arial", bold)!, text, em * Pixel, out double w, out double a, out double h, bold));

        Assert.Equal((width, ascent, height), (Pixels(w), Pixels(a), Pixels(h)));
    }

    [Fact]
    public void TryMeasureAtSize_RoundsEveryCharacterAndAppliesNoKerning()
    {
        // 1366 and 1139 of 2048 units: "AV" is a kerning pair, and each advance is rounded by itself.
        Assert.True(ArialLayout.TryMeasureAtSize(Sans, "AV", 50 * Pixel, out double pair, out _));
        Assert.True(ArialLayout.TryMeasureAtSize(Sans, "A", 50 * Pixel, out double a, out _));
        Assert.True(ArialLayout.TryMeasureAtSize(Sans, "V", 50 * Pixel, out double v, out _));

        Assert.Equal(33, Pixels(a));
        Assert.Equal(33, Pixels(v));
        Assert.Equal(66, Pixels(pair));
    }

    [Theory]
    [InlineData("Arial", false, false, 100, 90)]
    [InlineData("Arial", true, false, 100, 93)]
    [InlineData("arial", false, true, 100, 90)]
    [InlineData("Arial", true, true, 100, 92)]
    [InlineData("Courier New", false, false, 100, 80)]
    [InlineData("Courier New", true, false, 100, 84)]
    [InlineData("Courier New", false, true, 100, 81)]
    [InlineData("Courier New", true, true, 64, 54)]
    [InlineData("Courier New", true, true, 300, 250)]
    [InlineData("Arial", true, true, 300, 272)]
    [InlineData("Arial Narrow", false, false, 100, 94)]
    [InlineData("Arial Black", false, false, 100, 110)]
    [InlineData("Arial Black", false, false, 300, 330)]
    public void TryMeasureAscent_KnowsTheFacesWithABundledFont(string face, bool bold, bool italic, int em, int ascent)
    {
        Assert.True(ArialLayout.TryMeasureAscent(face, bold, italic, em * Pixel, out double measured));

        Assert.Equal(ascent, Pixels(measured));
    }

    [Theory]
    [InlineData("Times New Roman", 10)]
    [InlineData("", 10)]
    [InlineData("Arial", 0)]
    [InlineData("Arial", -1)]
    [InlineData("Arial", double.NaN)]
    public void TryMeasureAscent_FailsForOtherFacesAndSizes(string face, double sizeMm)
    {
        Assert.False(ArialLayout.TryMeasureAscent(face, false, false, sizeMm, out double ascent));
        Assert.Equal(0, ascent);
    }

    [Theory]
    [InlineData("", 10)]
    [InlineData("A", 0)]
    [InlineData("A", -5)]
    [InlineData("A", double.NaN)]
    [InlineData("A", double.PositiveInfinity)]
    public void TryMeasureAtSize_FailsWithoutTextOrSize(string text, double sizeMm) =>
        Assert.False(ArialLayout.TryMeasureAtSize(Sans, text, sizeMm, out _, out _));

    [Fact]
    public void TryMeasure_TakesOtherSizesThan12PointsOnlyWhenAllowed()
    {
        Assert.True(ArialLayout.TryMeasure(Sans, "A", 64 * Pixel, out _, out _));
        Assert.False(ArialLayout.TryMeasure(Sans, "A", 65 * Pixel, out _, out _));
        Assert.True(ArialLayout.TryMeasure(Sans, "A", 65 * Pixel, out _, out _, allowOtherSizes: true));
    }

    private static int Pixels(double millimetres)
    {
        double pixels = millimetres / Pixel;
        Assert.Equal(Math.Round(pixels), pixels, 6);
        return (int)Math.Round(pixels);
    }
}
