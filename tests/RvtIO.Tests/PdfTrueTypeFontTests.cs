using System.Globalization;
using System.Text;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The embedded TrueType font (src/RvtIO/Pdf/PdfTrueTypeFont): cmap lookup, advances and the Type0 objects
/// written into the PDF.</summary>
public class PdfTrueTypeFontTests
{
    private static PdfTrueTypeFont Font() =>
        PdfFonts.TryFind(_ => null, out _);

    [Fact]
    public void Font_ParsesTheMetrics()
    {
        PdfTrueTypeFont font = Font();

        Assert.True(font.UnitsPerEm > 0);
        Assert.True(font.GlyphOf('A') > 0);
        Assert.True(font.GlyphOf('А') > 0); // Cyrillic A
        Assert.True(font.AdvanceOf(font.GlyphOf('A')) > 0);
        Assert.False(string.IsNullOrWhiteSpace(font.Name));
    }

    [Fact]
    public void Document_EmbedsTheFontAndWritesCyrillicAsGlyphIds()
    {
        PdfTrueTypeFont font = Font();
        var document = new PdfDocument { Font = font };
        document.AddPage(PdfPageSize.A4).DrawText("Лист 1", 10, 10, 5);

        using var stream = new MemoryStream();
        document.Save(stream);
        string pdf = Encoding.ASCII.GetString(stream.ToArray());

        Assert.Contains("/Type0", pdf);
        Assert.Contains("/Identity-H", pdf);
        Assert.Contains("/ToUnicode", pdf);
        Assert.Contains("/FontFile2", pdf);
        Assert.Contains("/F2", pdf);
        Assert.Contains(" Tj ET", pdf);
        // Each character is a four-digit glyph id; six characters make 24 hex digits.
        Assert.Matches("<[0-9A-F]{24}> Tj", pdf);
    }

    [Fact]
    public void Document_ScalesTheFontInPoints()
    {
        var document = new PdfDocument { Font = Font() };
        document.AddPage(PdfPageSize.A4).DrawText("A", 0, 0, heightMillimetres: 10);

        using var stream = new MemoryStream();
        document.Save(stream);
        string pdf = Encoding.ASCII.GetString(stream.ToArray());

        Assert.Contains("BT /F2 28.3465 Tf", pdf);
    }

    [Fact]
    public void Document_EmbedsBoldTextWithItsOwnCharacterMap()
    {
        var bold = PdfFonts.TryFindNamed("Arial", bold: true)!;
        var document = new PdfDocument { Font = Font(), BoldFont = bold };
        var page = document.AddPage(PdfPageSize.A4);
        page.DrawText("A", 10, 10);
        page.DrawStyledText("?", 30, 30, 5, PdfTextAlignment.Center, 0, true, new PdfColor(.9, .9, .9));

        using var stream = new MemoryStream();
        document.Save(stream);
        string pdf = Encoding.ASCII.GetString(stream.ToArray());

        Assert.Contains("BT /F2", pdf);
        Assert.Contains("0.9 0.9 0.9 rg", pdf);
        Assert.Contains("BT /F3", pdf);
        Assert.Contains($"<{bold.GlyphOf('?'):X4}> <003F>", pdf);
    }

    [Fact]
    public void Document_EscapesEmbeddedFontNamesInAllFontDictionaries()
    {
        var font = new PdfTrueTypeFont(Font().File_, "Arial Bold/#é");
        var document = new PdfDocument { Font = font };
        document.AddPage(PdfPageSize.A4).DrawText("A", 10, 10);
        using var stream = new MemoryStream();
        document.Save(stream);

        string pdf = Encoding.ASCII.GetString(stream.ToArray());
        const string name = "/Arial#20Bold#2F#23#C3#A9";
        Assert.Contains($"/Subtype /Type0 /BaseFont {name} /Encoding", pdf);
        Assert.Contains($"/Subtype /CIDFontType2 /BaseFont {name} /CIDSystemInfo", pdf);
        Assert.Contains($"/Type /FontDescriptor /FontName {name} /Flags", pdf);
    }

    [Fact]
    public void Document_WiresTheEmbeddedFontsThroughThePageResourcesAndTheCrossReference()
    {
        byte[] file = Font().File_;
        // A macOS style name with a space, on both fonts, so the names are escaped in every dictionary of each.
        var regular = new PdfTrueTypeFont(file, "Arial Regular");
        var bold = new PdfTrueTypeFont(file, "Arial Bold");
        var narrow = new PdfTrueTypeFont(file, "Arial Narrow");
        var document = new PdfDocument { Font = regular, BoldFont = bold };
        var page = document.AddPage(PdfPageSize.A4);
        page.DrawText("A", 10, 10);
        page.DrawStyledText("B", 30, 30, 5, PdfTextAlignment.Center, 0, true, new PdfColor(.9, .9, .9));
        page.DrawTextRotated("C", 30, 30, 5, 30, PdfTextAlignment.Left, 0, null, narrow);
        page.DrawTextRotated("D", 30, 20, 5, 30, PdfTextAlignment.Left, 0, null, narrow);

        // The table is checked object by object: every offset must point at the object it names.
        var objects = PdfObjects.Write(document);

        string pageObject = objects[objects.IdOf("/Type /Page /Parent")];
        int helvetica = objects.Reference(pageObject, "/F1 ");
        int regularId = objects.Reference(pageObject, "/F2 ");
        int boldId = objects.Reference(pageObject, "/F3 ");
        int narrowId = objects.Reference(pageObject, "/F4 ");
        Assert.Equal(4, new[] { helvetica, regularId, boldId, narrowId }.Distinct().Count());
        Assert.Single(document.AdditionalFonts);
        Assert.Contains("BT /F4 ", page.Content);
        Assert.StartsWith("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica", objects[helvetica]);
        foreach (var (id, font, name, characters) in new[]
            { (regularId, regular, "Arial#20Regular", "A"), (boldId, bold, "Arial#20Bold", "B"), (narrowId, narrow, "Arial#20Narrow", "CD") })
        {
            // Type0 font, its CID font, the descriptor, the font file and the character map each in an object of its own.
            string type0 = objects[id];
            Assert.StartsWith($"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H", type0);
            string cid = objects[objects.Reference(type0, "/DescendantFonts ")];
            Assert.StartsWith($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} ", cid);
            string descriptor = objects[objects.Reference(cid, "/FontDescriptor ")];
            Assert.StartsWith($"<< /Type /FontDescriptor /FontName /{name} ", descriptor);
            string fontFile = objects[objects.Reference(descriptor, "/FontFile2 ")];
            Assert.StartsWith($"<< /Length {file.Length} /Length1 {file.Length} >>\nstream\n", fontFile);
            string toUnicode = objects[objects.Reference(type0, "/ToUnicode ")];
            foreach (char character in characters)
                Assert.Contains($"<{font.GlyphOf(character):X4}> <{(int)character:X4}>", toUnicode);
        }
    }

    [Theory]
    [InlineData("LiberationSans-Regular", true)]
    [InlineData("LiberationSans-Bold", true)]
    [InlineData("LiberationSans-Italic", true)]
    [InlineData("Arimo-Regular", true)]
    [InlineData("arial", false)]
    [InlineData("DejaVuSans", false)]
    [InlineData("LiberationSerif-Regular", false)]
    [InlineData("LiberationMono-Regular", false)]
    public void IsArialMetricClone_KnowsTheArialSubstitutes(string name, bool clone) =>
        Assert.Equal(clone, PdfTrueTypeFont.IsArialMetricClone(name));

    private static PdfTrueTypeFont LiberationSans() => PdfFonts.LoadBundled("LiberationSans-Regular");

    [Fact]
    public void LiberationSans_TakesTheCapHeightOfArial()
    {
        PdfTrueTypeFont font = LiberationSans();

        Assert.Equal(2048, font.UnitsPerEm);
        Assert.Equal(PdfTrueTypeFont.ArialCapHeight, font.CapHeight);
    }

    [Fact]
    public void LiberationSans_SetsALabelAtTheHalfPointSizeRevitWritesWithArial()
    {
        // rst_basic S202: Revit exports the sheet name label in ArialMT at 31.5 pt. Its stored cap height is the cap
        // of Arial at that size; Liberation Sans's own cap height (1409) would round it up to 33 pt.
        PdfTrueTypeFont font = LiberationSans();
        const double PtToMm = 25.4 / 72;
        double capFeet = 31.5 * PtToMm * 1467 / 2048 / 304.8;

        double sizeMm = SheetComposer.SymbolLabelTextSize(font, frameHeight: 0, capHeightFeet: capFeet);

        Assert.Equal(31.5, sizeMm / PtToMm, 6);
    }

    [Fact]
    public void LiberationMono_StandsInForCourierNewAtItsPrintedSize()
    {
        // rst_advanced S-2.x: Revit prints the Courier New Bold Italic schedule titles of 2.4 mm caps at 12 pt.
        var font = PdfFonts.LoadBundled("LiberationMono-Regular");

        Assert.Equal(PdfTrueTypeFont.CourierNewCapHeight, font.CapHeight);
        Assert.Equal(12 * 25.4 / 72, SheetComposer.NamedFontSize(2.4, font.UnitsPerEm, font.CapHeight), 9);
    }

    [Fact]
    public void LiberationSans_LaysTextOutAsArial()
    {
        // rme_advanced M701: the schedule's Arial header cells wrap only under fonts with the layout of Arial.
        Assert.True(LiberationSans().HasArialMetrics);
    }

    [Theory]
    [InlineData("arial", true)]
    [InlineData("arialbd", true)]
    [InlineData("Arial Bold Italic", true)]
    [InlineData("Arimo-Bold", true)]
    [InlineData("LiberationSansNarrow-Regular", false)]
    [InlineData("LiberationMono-Regular", false)]
    [InlineData("DejaVuSans", false)]
    [InlineData("ARIALN", false)]
    [InlineData("ariblk", false)]
    public void HasArialMetrics_GoesByTheFileName(string name, bool expected) =>
        Assert.Equal(expected, new PdfTrueTypeFont(LiberationSans().File_, name).HasArialMetrics);

    [Fact]
    public void OtherFonts_KeepTheirOwnCapHeightAndUnderline()
    {
        var font = new PdfTrueTypeFont(LiberationSans().File_, "DejaVuSans");

        Assert.Equal(1409, font.CapHeight);
        Assert.NotEqual(PdfTrueTypeFont.ArialUnderlinePosition, font.UnderlinePosition);
    }

    [Theory]
    [InlineData("LiberationSans-Regular", -217)]
    [InlineData("LiberationSans-BoldItalic", -217)]
    [InlineData("LiberationMono-Regular", -477)]
    public void BundledFonts_UnderlineWhereTheFontsTheyStandInForDo(string name, int position) =>
        Assert.Equal(position, PdfFonts.LoadBundled(name).UnderlinePosition);

    [Fact]
    public void ScaledCopy_KeepsTheAdvancesAndIsNotLaidOutAsArial()
    {
        var narrow = PdfFonts.FindBundled("Arial Narrow")!;
        var regular = LiberationSans();

        Assert.False(narrow.HasArialMetrics);
        Assert.Equal(regular.AdvanceOf(regular.GlyphOf('W')), narrow.AdvanceOf(narrow.GlyphOf('W')));
        Assert.Same(regular, narrow.Embedded);
    }

    [Fact]
    public void FindNamedFont_KeepsTheWidthOfArialNarrowBesideTheSameFile()
    {
        var document = new PdfDocument { Font = LiberationSans() };

        Assert.Same(document.Font, document.FindNamedFont("Arial"));
        Assert.Equal(0.82, document.FindNamedFont("Arial Narrow")!.WidthScale);
    }

    [Theory]
    [InlineData("Arial Narrow", PdfTextAlignment.Left, 0)]
    [InlineData("Arial Narrow", PdfTextAlignment.Center, 0.82 / 2)]
    [InlineData("Arial Narrow", PdfTextAlignment.Right, 0.82)]
    [InlineData("Arial Black", PdfTextAlignment.Right, 1.15)]
    public void ScaledText_IsAlignedByItsScaledWidthAndSetsTheScaleBack(string name, PdfTextAlignment alignment, double share)
    {
        var document = new PdfDocument { Font = LiberationSans() };
        var page = document.AddPage(PdfPageSize.A4);
        var font = document.FindNamedFont(name)!;
        page.DrawTextRotated("WW", 100, 50, 10, 0, alignment, 0, null, font);

        double width = 2 * font.AdvanceOf(font.GlyphOf('W')) * 10.0 / 2048;
        string glyph = font.GlyphOf('W').ToString("X4", CultureInfo.InvariantCulture);
        string x = ((100 - share * width) * 72 / 25.4).ToString("0.####", CultureInfo.InvariantCulture);
        string scale = name == "Arial Black" ? "115" : "82";
        Assert.Contains($" {x} 141.7323 Tm {scale} Tz <{glyph}{glyph}> Tj 100 Tz ET\n", page.Content);
    }

    [Fact]
    public void UnscaledText_WritesNoScale()
    {
        var document = new PdfDocument { Font = LiberationSans() };
        var page = document.AddPage(PdfPageSize.A4);
        page.DrawTextRotated("A", 10, 10, 5, 0, PdfTextAlignment.Left, 0, null, document.FindNamedFont("Courier New"));
        page.DrawTextRotated("A", 10, 10, 5, 90);

        Assert.DoesNotContain("Tz", page.Content);
    }

    [Fact]
    public void Document_WritesEachFontFileOnceForAllTheFacesDrawnWithIt()
    {
        var document = new PdfDocument { Font = LiberationSans() };
        var page = document.AddPage(PdfPageSize.A4);
        page.DrawText("A", 10, 10);
        page.DrawTextRotated("B", 10, 20, 5, 0, PdfTextAlignment.Left, 0, null, document.FindNamedFont("Arial Narrow"));
        // Arial Black takes the bold file before the document has a bold font.
        page.DrawTextRotated("C", 10, 30, 5, 0, PdfTextAlignment.Left, 0, null, document.FindNamedFont("Arial Black"));
        document.BoldFont = PdfFonts.TryFindNamed("Arial", bold: true, getEnv: _ => null);
        page.DrawStyledText("D", 10, 40, 5, PdfTextAlignment.Left, 0, true);

        var objects = PdfObjects.Write(document);

        string pageObject = objects[objects.IdOf("/Type /Page /Parent")];
        int regular = objects.Reference(pageObject, "/F2 "), bold = objects.Reference(pageObject, "/F3 ");
        Assert.NotEqual(regular, bold);
        Assert.Equal(regular, objects.Reference(pageObject, "/F4 "));
        Assert.Equal(bold, objects.Reference(pageObject, "/F5 "));
        foreach (var (id, font, characters) in new[] { (regular, document.Font!, "AB"), (bold, document.BoldFont!, "CD") })
        {
            string cid = objects[objects.Reference(objects[id], "/DescendantFonts ")];
            string toUnicode = objects[objects.Reference(objects[id], "/ToUnicode ")];
            foreach (char character in characters)
            {
                Assert.Contains($"<{font.GlyphOf(character):X4}> <{(int)character:X4}>", toUnicode);
                Assert.Contains($" {font.GlyphOf(character)} [ ", cid);
            }
            // The descriptor describes the file, not the face that was drawn with it.
            Assert.Contains("/Ascent 905.2734 /Descent -211.9141 ", objects[objects.Reference(cid, "/FontDescriptor ")]);
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        Assert.Equal(2, Encoding.ASCII.GetString(stream.ToArray()).Split("/Type /FontDescriptor").Length - 1);
    }

    [Fact]
    public void Document_ReportsEachMissingGlyphAndFontOnce()
    {
        using var output = new StringWriter();
        using (DiagnosticSink.Use(output))
        {
            var document = new PdfDocument { Font = LiberationSans() };
            var page = document.AddPage(PdfPageSize.A4);
            page.DrawText("A\u20BD\u20BD", 10, 10);
            page.DrawTextRotated("\u20BD\u2300", 10, 10, 5, 90);
            Assert.Null(document.FindNamedFont("Times New Roman"));
            Assert.Null(document.FindNamedFont("Times New Roman", bold: true));
            Assert.NotNull(document.FindNamedFont("Arial Black"));
            // A missing character is drawn as the empty box of the font, its glyph 0.
            Assert.Contains("00000000> Tj", page.Content);
        }

        string[] lines = output.ToString().Split(output.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains("'LiberationSans-Regular' has no glyph for U+20BD", lines[0]);
        Assert.Contains("U+2300", lines[1]);
        Assert.Contains("'Times New Roman' is not bundled", lines[2]);
    }

    [Fact]
    public void Document_WithoutAFont_StillUsesHelvetica()
    {
        var document = new PdfDocument();
        document.AddPage(PdfPageSize.A4).DrawText("A101", 10, 10);

        using var stream = new MemoryStream();
        document.Save(stream);
        string pdf = Encoding.ASCII.GetString(stream.ToArray());

        Assert.Contains("BT /F1", pdf);
        Assert.DoesNotContain("/Type0", pdf);
    }
}
