using System.Collections.Concurrent;

namespace RvtIO.Pdf;

/// <summary>The TrueType fonts the print pipeline embeds: the Liberation fonts bundled with the library, which have the
/// advance widths of Arial and Courier New. The fonts installed on the machine are never read, so a print is the same on
/// every system; only the folders of <see cref="FontsEnvVar"/> are searched before the bundled fonts.</summary>
public static class PdfFonts
{
    /// <summary>Environment variable with folders of font files that replace the bundled fonts, for example to print a
    /// script they do not cover. Several folders are separated by <c>:</c> on Linux/macOS and <c>;</c> on Windows,
    /// as in rvt-prt's <c>RVT_PRT_FONTS</c>.</summary>
    public const string FontsEnvVar = "RVTIO_FONTS";

    private const string ResourcePrefix = "RvtIO.Fonts.";

    /// <summary>File names tried in each folder of <see cref="FontsEnvVar"/>: Arial and its metric-compatible
    /// substitutes (Liberation Sans, Arimo), which wrap and fit text as Arial does, then DejaVu Sans.</summary>
    private static readonly string[] DocumentFileNames =
    [
        "arial.ttf",
        "Arial.ttf",
        "LiberationSans-Regular.ttf",
        "Arimo-Regular.ttf",
        "DejaVuSans.ttf",
    ];

    // Parsed fonts are immutable, so every document of the process shares them.
    private static readonly ConcurrentDictionary<string, Lazy<PdfTrueTypeFont>> Bundled = new(StringComparer.Ordinal);

    /// <summary>Loads the font for the text of a document: the first supported font file in the folders of
    /// <see cref="FontsEnvVar"/>, or else the bundled Liberation Sans.</summary>
    /// <param name="path">The file that was used, or null when the font is the bundled one.</param>
    /// <returns>The font; never null.</returns>
    public static PdfTrueTypeFont? TryFind(out string? path) =>
        TryFind(Environment.GetEnvironmentVariable, out path);

    internal static PdfTrueTypeFont TryFind(Func<string, string?> getEnv, out string? path) =>
        TryFind(DocumentFiles(getEnv), out path) ?? FindBundled("Arial")!;

    /// <summary>The font a named face is drawn with, or null when the face is neither in the folders of
    /// <see cref="FontsEnvVar"/> nor has a bundled font that stands in for it.</summary>
    internal static PdfTrueTypeFont? TryFindNamed(string name, bool bold = false, bool italic = false,
        Func<string, string?>? getEnv = null) =>
        TryFind(NamedFiles(name, bold, italic, getEnv ?? Environment.GetEnvironmentVariable), out _)
            ?? FindBundled(name, bold, italic);

    /// <summary>The bundled font that stands in for a face, or null when there is none. Liberation Sans and Liberation
    /// Mono have the advance widths of Arial and Courier New. Arial Narrow and Arial Black have no free font with their
    /// widths that could be bundled, so Liberation Sans is drawn narrower or wider under their line metrics.</summary>
    internal static PdfTrueTypeFont? FindBundled(string name, bool bold = false, bool italic = false) =>
        name.ToUpperInvariant() switch
        {
            "ARIAL" => LoadBundled("LiberationSans-" + Style(bold, italic)),
            "COURIER NEW" => LoadBundled("LiberationMono-" + Style(bold, italic)),
            "ARIAL NARROW" => LoadBundled("LiberationSans-" + Style(bold, italic))
                .WithLayout(widthScale: 0.82, ascent: 1916, descent: -434, lineGap: 0, capHeight: 1467),
            "ARIAL BLACK" => LoadBundled("LiberationSans-" + Style(bold: true, italic))
                .WithLayout(widthScale: 1.15, ascent: 2254, descent: -634, lineGap: 0, capHeight: 1466),
            _ => null,
        };

    /// <summary>A bundled font by its file name without the extension, parsed once per process.</summary>
    /// <exception cref="InvalidOperationException">The library was built without the font or with a damaged one.</exception>
    internal static PdfTrueTypeFont LoadBundled(string name) =>
        Bundled.GetOrAdd(name, static key => new(() => ReadBundled(key))).Value;

    private static PdfTrueTypeFont ReadBundled(string name)
    {
        string resource = ResourcePrefix + name + ".ttf";
        using var stream = typeof(PdfFonts).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The font resource '{resource}' is missing from the RvtIO assembly.");
        try
        {
            byte[] file = new byte[stream.Length];
            stream.ReadExactly(file);
            return new PdfTrueTypeFont(file, name);
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException)
        {
            throw new InvalidOperationException($"The font resource '{resource}' of the RvtIO assembly cannot be read.", exception);
        }
    }

    private static string Style(bool bold, bool italic) => (bold, italic) switch
    {
        (false, false) => "Regular",
        (true, false) => "Bold",
        (false, true) => "Italic",
        _ => "BoldItalic",
    };

    /// <summary>The files tried for the document font, in order and without touching the disk. Empty when
    /// <see cref="FontsEnvVar"/> is not set.</summary>
    internal static IReadOnlyList<string> DocumentFiles(Func<string, string?> getEnv) =>
        [.. ExtraDirectories(getEnv).SelectMany(folder => DocumentFileNames.Select(name => Path.Combine(folder, name)))];

    /// <summary>The files tried for a named face, in order and without touching the disk: the face itself, then the
    /// free fonts with its advance widths in the same style. Empty when <see cref="FontsEnvVar"/> is not set.</summary>
    internal static IReadOnlyList<string> NamedFiles(string name, bool bold, bool italic, Func<string, string?> getEnv)
    {
        string face = name.ToUpperInvariant();
        string[] files = (face, bold, italic) switch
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
        string[] substitutes = face switch
        {
            "ARIAL" => ["LiberationSans", "Arimo"],
            "COURIER NEW" => ["LiberationMono", "Cousine"],
            "ARIAL NARROW" => ["LiberationSansNarrow"],
            _ => [],
        };
        string[] folders = ExtraDirectories(getEnv);
        return [.. folders.SelectMany(folder => files.Select(file => Path.Combine(folder, file))),
            .. substitutes.SelectMany(family => folders.Select(folder =>
                Path.Combine(folder, $"{family}-{Style(bold, italic)}.ttf")))];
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

    private static string[] ExtraDirectories(Func<string, string?> getEnv)
    {
        string? extra = null;
        try
        {
            extra = getEnv(FontsEnvVar);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // No extra folders then; the bundled fonts still stand.
        }
        return extra?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
    }
}
