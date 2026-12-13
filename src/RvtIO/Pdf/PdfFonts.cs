namespace RvtIO.Pdf;

/// <summary>Where the print pipeline finds a TrueType font to embed.</summary>
public static class PdfFonts
{
    /// <summary>Environment variable with extra folders of font files, searched first.
    /// Several folders are separated by <c>:</c> on Linux/macOS and <c>;</c> on Windows,
    /// as in rvt-prt's <c>RVT_PRT_FONTS</c>.</summary>
    public const string FontsEnvVar = "RVTIO_FONTS";

    /// <summary>File names tried in each extra folder first: Arial and its metric-compatible
    /// substitutes (Liberation Sans, Arimo), which wrap and fit text as Arial does.</summary>
    private static readonly string[] ExtraFileNames =
    [
        "arial.ttf",
        "Arial.ttf",
        "LiberationSans-Regular.ttf",
        "Arimo-Regular.ttf",
        "DejaVuSans.ttf",
    ];

    /// <summary>The font files tried in order: Arial and its metric-compatible substitutes
    /// (Liberation Sans, Arimo) on Linux, Arial on macOS and Windows, then Segoe UI and Tahoma
    /// on Windows, DejaVu Sans and Helvetica Neue. A substitute keeps the widths of Arial,
    /// so a title wraps the same on every machine.</summary>
    private static readonly string[] Candidates =
    [
        // Debian Bookworm and later ship Liberation Sans in fonts-liberation2.
        "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        "/usr/share/fonts/TTF/LiberationSans-Regular.ttf",
        "/usr/share/fonts/truetype/arimo/Arimo-Regular.ttf",
        "/usr/share/fonts/TTF/Arimo-Regular.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/TTF/DejaVuSans.ttf",
        "/System/Library/Fonts/Supplemental/Arial.ttf",
        "/System/Library/Fonts/Helvetica.ttc",
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\segoeui.ttf",
        @"C:\Windows\Fonts\tahoma.ttf",
    ];

    /// <summary>Loads the first font file of <see cref="Candidates"/> that exists and parses,
    /// after the folders of <see cref="FontsEnvVar"/>.</summary>
    /// <param name="path">The file that was used, or null when none exists.</param>
    /// <returns>The font, or null when no candidate is a TrueType font this reader supports.</returns>
    public static PdfTrueTypeFont? TryFind(out string? path) =>
        TryFind(Environment.GetEnvironmentVariable, out path);

    internal static PdfTrueTypeFont? TryFind(Func<string, string?> getEnv, out string? path) =>
        TryFind(CandidateFiles(getEnv), out path);

    internal static PdfTrueTypeFont? TryFindBold() => TryFind(
        [
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
            "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf",
            "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
            @"C:\Windows\Fonts\arialbd.ttf",
            @"C:\Windows\Fonts\segoeuib.ttf",
            @"C:\Windows\Fonts\tahomabd.ttf"
        ], out _);

    internal static PdfTrueTypeFont? TryFindNamed(string name, bool bold = false, bool italic = false,
        Func<string, string?>? getEnv = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        string[] files = (name.ToUpperInvariant(), bold, italic) switch
        {
            ("ARIAL NARROW", false, false) => ["ARIALN.TTF", "arialn.ttf", "Arial Narrow.ttf"],
            ("ARIAL BLACK", _, false) => ["ariblk.ttf", "Arial Black.ttf"],
            ("ARIAL", false, false) => ["arial.ttf", "Arial.ttf"],
            ("ARIAL", true, false) => ["arialbd.ttf", "Arial Bold.ttf"],
            ("ARIAL", false, true) => ["ariali.ttf", "Arial Italic.ttf"],
            ("ARIAL", true, true) => ["arialbi.ttf", "Arial Bold Italic.ttf"],
            ("COURIER NEW", false, false) => ["cour.ttf", "Courier New.ttf"],
            ("COURIER NEW", true, false) => ["courbd.ttf", "Courier New Bold.ttf"],
            ("COURIER NEW", false, true) => ["couri.ttf", "Courier New Italic.ttf"],
            ("COURIER NEW", true, true) => ["courbi.ttf", "Courier New Bold Italic.ttf"],
            _ => [],
        };
        // A face with no installed file of its own (bold or italic Arial Narrow) can still have a substitute.
        string[] folders = [.. ExtraDirectories(getEnv),
            @"C:\Windows\Fonts", "/System/Library/Fonts/Supplemental", "/usr/share/fonts/truetype/msttcorefonts"];
        return TryFind(folders.SelectMany(folder => files.Select(file => Path.Combine(folder, file))), out _)
            ?? TryFind(MetricSubstitutes(name, bold, italic, getEnv), out _);
    }

    /// <summary>The files of the free fonts that keep the advance widths and vertical metrics of a named font, tried
    /// when the font itself is missing (most Linux machines): Liberation Sans or Arimo for Arial, Liberation Mono or
    /// Cousine for Courier New, Liberation Sans Narrow for Arial Narrow, in the same style. Arial Black has none.</summary>
    internal static IEnumerable<string> MetricSubstitutes(string name, bool bold, bool italic,
        Func<string, string?>? getEnv = null)
    {
        string style = (bold, italic) switch
        {
            (false, false) => "Regular",
            (true, false) => "Bold",
            (false, true) => "Italic",
            _ => "BoldItalic",
        };
        string[] families = name.ToUpperInvariant() switch
        {
            "ARIAL" => ["LiberationSans", "Arimo"],
            "COURIER NEW" => ["LiberationMono", "Cousine"],
            "ARIAL NARROW" => ["LiberationSansNarrow"],
            _ => [],
        };
        string[] folders =
        [
            .. ExtraDirectories(getEnv ?? Environment.GetEnvironmentVariable),
            // Debian Bookworm and later ship Liberation in fonts-liberation2, older releases in fonts-liberation.
            "/usr/share/fonts/truetype/liberation2", "/usr/share/fonts/truetype/liberation",
            "/usr/share/fonts/truetype/croscore", "/usr/share/fonts/truetype/arimo", "/usr/share/fonts/truetype/cousine",
            "/usr/share/fonts/TTF", "/usr/share/fonts/liberation-sans", "/usr/share/fonts/liberation-mono",
        ];
        return families.SelectMany(family => folders.Select(folder => Path.Combine(folder, $"{family}-{style}.ttf")));
    }

    private static PdfTrueTypeFont? TryFind(IEnumerable<string> candidates, out string? path)

    {
        path = null;
        foreach (string candidate in candidates)
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                var font = new PdfTrueTypeFont(candidate);
                path = candidate;
                return font;
            }
            catch (Exception exception) when (exception is NotSupportedException or IOException or UnauthorizedAccessException
                // A corrupt candidate must not abort the search: every out-of-range table read already
                // reports NotSupportedException, this covers any other malformed-input failure.
                or ArgumentException)
            {
                // A .ttc collection, a font without a Unicode cmap or a corrupt file: try the next candidate.
            }
        }
        return null;
    }

    /// <summary>Every font file tried in order, without touching the disk: the files of the
    /// <see cref="FontsEnvVar"/> folders first, then <see cref="Candidates"/>.</summary>
    internal static IReadOnlyList<string> CandidateFiles(Func<string, string?> getEnv)
    {
        return [.. ExtraDirectories(getEnv).SelectMany(folder => ExtraFileNames.Select(name => Path.Combine(folder, name))),
            .. Candidates];
    }

    private static string[] ExtraDirectories(Func<string, string?> getEnv)
    {
        string? extra = null;
        try
        {
            extra = getEnv(FontsEnvVar);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // No extra folders then; the machine candidates still stand.
        }
        return extra?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
    }
}
