using RvtIO.Pdf;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The fonts of the print pipeline: the folders of <c>RVTIO_FONTS</c>, then the bundled fonts, and never a font
/// installed on the machine.</summary>
public class PdfFontsTests
{
    private static string? NoFolders(string name) => null;

    [Fact]
    public void WithoutExtraFolders_NoFileOfTheMachineIsTried()
    {
        Assert.Empty(PdfFonts.DocumentFiles(NoFolders));
        Assert.Empty(PdfFonts.DocumentFiles(_ => "  "));
        foreach (string name in new[] { "Arial", "Courier New", "Arial Narrow", "Arial Black", "Times New Roman" })
            foreach (bool bold in new[] { false, true })
                foreach (bool italic in new[] { false, true })
                    Assert.Empty(PdfFonts.NamedFiles(name, bold, italic, NoFolders));
    }

    [Fact]
    public void DocumentFiles_ListTheExtraFoldersInOrderAndNothingElse()
    {
        string extra = string.Join(Path.PathSeparator, ["/fonts/a", "/fonts/b"]);
        var files = PdfFonts.DocumentFiles(name => name == PdfFonts.FontsEnvVar ? extra : null);

        Assert.Equal(10, files.Count);
        Assert.All(files.Take(5), file => Assert.StartsWith("/fonts/a", file));
        Assert.All(files.Skip(5), file => Assert.StartsWith("/fonts/b", file));
        Assert.Equal(["arial.ttf", "Arial.ttf", "LiberationSans-Regular.ttf", "Arimo-Regular.ttf", "DejaVuSans.ttf"],
            files.Take(5).Select(file => Path.GetFileName(file)));
    }

    [Theory]
    [InlineData("Courier New", true, true, "courbi.ttf", "LiberationMono-BoldItalic.ttf")]
    [InlineData("courier new", false, false, "cour.ttf", "LiberationMono-Regular.ttf")]
    [InlineData("Arial", false, true, "ariali.ttf", "LiberationSans-Italic.ttf")]
    [InlineData("Arial Narrow", false, false, "ARIALN.TTF", "LiberationSansNarrow-Regular.ttf")]
    public void NamedFiles_ListTheFaceBeforeItsSubstituteInTheSameStyle(string name, bool bold, bool italic,
        string face, string substitute)
    {
        var files = PdfFonts.NamedFiles(name, bold, italic, _ => "/fonts/a").Select(file => Path.GetFileName(file)).ToList();

        Assert.Equal(face, files[0]);
        Assert.True(files.IndexOf(substitute) > 0);
    }

    [Fact]
    public void TryFind_WithoutExtraFoldersReturnsTheBundledFontAndNoPath()
    {
        var font = PdfFonts.TryFind(NoFolders, out string? path);

        Assert.Null(path);
        Assert.Equal("LiberationSans-Regular", font.Name);
        Assert.Same(font, PdfFonts.TryFind(NoFolders, out _));
    }

    [Theory]
    [InlineData("Arial", false, false, "LiberationSans-Regular", 1, 1854, -434, 67, 1467)]
    [InlineData("arial", true, false, "LiberationSans-Bold", 1, 1854, -434, 67, 1467)]
    [InlineData("Arial", false, true, "LiberationSans-Italic", 1, 1854, -434, 67, 1467)]
    [InlineData("Arial", true, true, "LiberationSans-BoldItalic", 1, 1854, -434, 67, 1467)]
    [InlineData("Courier New", false, false, "LiberationMono-Regular", 1, 1705, -615, 0, 1170)]
    [InlineData("Courier New", true, false, "LiberationMono-Bold", 1, 1705, -615, 0, 1170)]
    [InlineData("Courier New", false, true, "LiberationMono-Italic", 1, 1705, -615, 0, 1170)]
    [InlineData("Courier New", true, true, "LiberationMono-BoldItalic", 1, 1705, -615, 0, 1170)]
    [InlineData("Arial Narrow", false, false, "LiberationSans-Regular", 0.82, 1916, -434, 0, 1467)]
    [InlineData("Arial Narrow", true, false, "LiberationSans-Bold", 0.82, 1916, -434, 0, 1467)]
    [InlineData("Arial Narrow", true, true, "LiberationSans-BoldItalic", 0.82, 1916, -434, 0, 1467)]
    [InlineData("Arial Black", false, false, "LiberationSans-Bold", 1.15, 2254, -634, 0, 1466)]
    [InlineData("Arial Black", true, false, "LiberationSans-Bold", 1.15, 2254, -634, 0, 1466)]
    [InlineData("ARIAL BLACK", false, true, "LiberationSans-BoldItalic", 1.15, 2254, -634, 0, 1466)]
    public void TryFindNamed_DrawsTheKnownFacesWithABundledFont(string name, bool bold, bool italic, string file,
        double widthScale, int ascent, int descent, int lineGap, int capHeight)
    {
        var font = PdfFonts.TryFindNamed(name, bold, italic, NoFolders);

        Assert.NotNull(font);
        Assert.Equal(file, font.Name);
        Assert.Equal(widthScale, font.WidthScale);
        Assert.Equal((ascent, descent, lineGap, capHeight), (font.Ascent, font.Descent, font.LineGap, font.CapHeight));
    }

    [Theory]
    [InlineData("Times New Roman")]
    [InlineData("Segoe UI")]
    [InlineData("")]
    public void TryFindNamed_OtherFacesAreMissing(string name) =>
        Assert.Null(PdfFonts.TryFindNamed(name, getEnv: NoFolders));

    [Fact]
    public void LoadBundled_NamesAMissingResource()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PdfFonts.LoadBundled("LiberationSerif-Regular"));

        Assert.Contains("RvtIO.Fonts.LiberationSerif-Regular.ttf", error.Message);
    }

    [Fact]
    public void TruncatedFont_ReportsUnsupportedInsteadOfOverrunningTables()
    {
        // The review's repro: a 16-byte file with a valid magic and one declared
        // but truncated table directory entry.
        var error = Assert.Throws<NotSupportedException>(() => new PdfTrueTypeFont(Truncated(), "bad"));
        Assert.Contains("runcated", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExtraFolders_AnInvalidFontFallsThroughToTheBundledOne() => InFolder(folder =>
    {
        File.WriteAllBytes(Path.Combine(folder, "arial.ttf"), Truncated());

        var font = PdfFonts.TryFind(_ => folder, out string? path);

        Assert.Null(path);
        Assert.Equal("LiberationSans-Regular", font.Name);
        Assert.Equal("LiberationSans-Regular", PdfFonts.TryFindNamed("Arial", getEnv: _ => folder)?.Name);
    });

    [Fact]
    public void ExtraFolders_ReplaceTheBundledFonts() => InFolder(folder =>
    {
        string regular = Path.Combine(folder, "arial.ttf");
        File.WriteAllBytes(regular, PdfFonts.LoadBundled("LiberationMono-Regular").File_);
        File.WriteAllBytes(Path.Combine(folder, "arialbd.ttf"), PdfFonts.LoadBundled("LiberationMono-Bold").File_);

        Assert.Equal("arial", PdfFonts.TryFind(_ => folder, out string? path).Name);
        Assert.Equal(regular, path);
        Assert.Equal("arialbd", PdfFonts.TryFindNamed("Arial", bold: true, getEnv: _ => folder)?.Name);
        // A face the folder does not hold still has its bundled font.
        Assert.Equal("LiberationSans-Italic", PdfFonts.TryFindNamed("Arial", italic: true, getEnv: _ => folder)?.Name);
    });

    [Theory]
    [InlineData(true, false, "LiberationSansNarrow-Bold")]
    [InlineData(false, true, "LiberationSansNarrow-Italic")]
    [InlineData(true, true, "LiberationSansNarrow-BoldItalic")]
    public void ExtraFolders_ArialNarrowTakesTheSubstituteOfItsStyle(bool bold, bool italic, string name) => InFolder(folder =>
    {
        File.WriteAllBytes(Path.Combine(folder, name + ".ttf"), PdfFonts.LoadBundled("LiberationSans-Regular").File_);

        var font = PdfFonts.TryFindNamed("Arial Narrow", bold, italic, _ => folder);

        Assert.Equal(name, font?.Name);
        Assert.Equal(1, font?.WidthScale);
    });

    private static byte[] Truncated()
    {
        byte[] file = new byte[16];
        file[1] = 1;
        file[5] = 1;
        return file;
    }

    private static void InFolder(Action<string> test)
    {
        string folder = Path.Combine(Path.GetTempPath(), "rvtio-fonts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            test(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
