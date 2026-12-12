using System.Text;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The embedded TrueType font (src/RvtIO/Pdf/PdfTrueTypeFont): cmap lookup, advances and the Type0 objects
/// written into the PDF. The tests need a TrueType font on the machine and are skipped otherwise.</summary>
public class PdfTrueTypeFontTests
{
    private static PdfTrueTypeFont Font() =>
        PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");

    [SkippableFact]
    public void Font_ParsesTheMetrics()
    {
        PdfTrueTypeFont font = Font();

        Assert.True(font.UnitsPerEm > 0);
        Assert.True(font.GlyphOf('A') > 0);
        Assert.True(font.GlyphOf('А') > 0); // Cyrillic A
        Assert.True(font.AdvanceOf(font.GlyphOf('A')) > 0);
        Assert.False(string.IsNullOrWhiteSpace(font.Name));
    }

    [SkippableFact]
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

    [SkippableFact]
    public void Document_ScalesTheFontInPoints()
    {
        var document = new PdfDocument { Font = Font() };
        document.AddPage(PdfPageSize.A4).DrawText("A", 0, 0, heightMillimetres: 10);

        using var stream = new MemoryStream();
        document.Save(stream);
        string pdf = Encoding.ASCII.GetString(stream.ToArray());

        Assert.Contains("BT /F2 28.3465 Tf", pdf);
    }

    [SkippableFact]
    public void Document_EmbedsBoldTextWithItsOwnCharacterMap()
    {
        var bold = PdfFonts.TryFindBold() ?? throw new SkipException("No bold TrueType font was found on this machine.");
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

    [SkippableFact]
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

    [SkippableFact]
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

    private static readonly string[] LiberationSansFiles =
    [
        "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        "/usr/share/fonts/TTF/LiberationSans-Regular.ttf",
    ];

    private static PdfTrueTypeFont LiberationSans() =>
        LiberationSansFiles.FirstOrDefault(File.Exists) is { } path
            ? new PdfTrueTypeFont(path)
            : throw new SkipException("Liberation Sans is not installed on this machine.");

    [SkippableFact]
    public void LiberationSans_TakesTheCapHeightOfArial()
    {
        PdfTrueTypeFont font = LiberationSans();

        Assert.Equal(2048, font.UnitsPerEm);
        Assert.Equal(PdfTrueTypeFont.ArialCapHeight, font.CapHeight);
    }

    [SkippableFact]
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

    [Theory]
    [InlineData("Courier New", true, true, "LiberationMono-BoldItalic.ttf")]
    [InlineData("courier new", false, false, "LiberationMono-Regular.ttf")]
    [InlineData("Arial", false, true, "LiberationSans-Italic.ttf")]
    [InlineData("Arial Narrow", true, false, "LiberationSansNarrow-Bold.ttf")]
    public void MetricSubstitutes_NameTheCloneInTheSameStyle(string name, bool bold, bool italic, string file) =>
        Assert.Contains(PdfFonts.MetricSubstitutes(name, bold, italic), path => Path.GetFileName(path) == file);

    [Theory]
    [InlineData("Arial Black")]
    [InlineData("Times New Roman")]
    public void MetricSubstitutes_NameNoneForFontsWithoutAClone(string name) =>
        Assert.Empty(PdfFonts.MetricSubstitutes(name, false, false));

    [SkippableFact]
    public void LiberationMono_StandsInForCourierNewAtItsPrintedSize()
    {
        // rst_advanced S-2.x: Revit prints the Courier New Bold Italic schedule titles of 2.4 mm caps at 12 pt.
        string path = new[]
        {
            "/usr/share/fonts/truetype/liberation2/LiberationMono-Regular.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
            "/usr/share/fonts/TTF/LiberationMono-Regular.ttf",
        }.FirstOrDefault(File.Exists) ?? throw new SkipException("Liberation Mono is not installed on this machine.");
        var font = new PdfTrueTypeFont(path);

        Assert.Equal(PdfTrueTypeFont.CourierNewCapHeight, font.CapHeight);
        Assert.Equal(12 * 25.4 / 72, SheetComposer.NamedFontSize(2.4, font.UnitsPerEm, font.CapHeight), 9);
    }

    [SkippableFact]
    public void LiberationSans_LaysTextOutAsArial()
    {
        // rme_advanced M701: the schedule's Arial header cells wrap only under fonts with the layout of Arial.
        Assert.True(LiberationSans().HasArialMetrics);
    }

    [SkippableFact]
    public void OtherFonts_KeepTheirOwnCapHeight()
    {
        const string path = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
        if (!File.Exists(path)) throw new SkipException("DejaVu Sans is not installed on this machine.");
        var font = new PdfTrueTypeFont(path);

        Assert.NotEqual(PdfTrueTypeFont.ArialCapHeight, font.CapHeight);
        Assert.False(font.HasArialMetrics);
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
