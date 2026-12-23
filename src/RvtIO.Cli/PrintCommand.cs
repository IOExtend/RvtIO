using System.Globalization;
using RvtIO.Internal;
using RvtIO;
using RvtIO.Pdf;
using RvtIO.Print;
using RvtIO.Sheets;

namespace RvtIO.Cli;

/// <summary>
/// <c>rvtio print &lt;file.rvt&gt; &lt;out.pdf|out.svg&gt; [--level &lt;id|name&gt;] [--view &lt;id|name&gt;] [--sheet &lt;id|number&gt;] [--where FILTER] [--scale &lt;n&gt;]
/// [--paper A4|A3|A2|A1|A0] [--export-dpi &lt;n&gt;]</c>: renders the plan of one level to PDF or SVG (<c>.svg</c>), or one or more plan views or sheets at their own scales to PDF
/// (see <see cref="PlanPrinter"/>). <c>--list-levels</c> and <c>--list-views</c> print what can be printed instead.
/// <c>--where NAME=VALUE</c> (also <c>!=</c> and <c>~</c> for contains, <c>*</c> and <c>?</c> wildcards, repeatable) keeps
/// only the sheets whose parameters match; it needs <c>--sheet</c>, <c>--all-sheets</c> or <c>--list-sheets</c>.
/// Exit codes: 0 written, 1 usage error or an output path that cannot be written (also a level or view that is not
/// printable), 2 the file cannot be read, 3 a reader limit cut a stream, 4 nothing to draw.
/// </summary>
internal static class PrintCommand
{
    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        string? file = null, outputPath = null, levelText = null;
        var viewTexts = new List<string>();
        var sheetTexts = new List<string>();
        var whereTexts = new List<string>();
        var imageFiles = new Dictionary<int, (double X, double Y, double Width, double Height, string Path)>();
        int scale = 100, exportDpi = 600;
        PdfPageSize? paper = null;
        bool listLevels = false, listViews = false, listSheets = false, allViews = false, allSheets = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--list-levels":
                    listLevels = true;
                    break;
                case "--list-views":
                    listViews = true;
                    break;
                case "--list-sheets":
                    listSheets = true;
                    break;
                case "--all-views":
                    allViews = true;
                    break;
                case "--all-sheets":
                    allSheets = true;
                    break;
                case "--level" or "--view" or "--sheet" or "--scale" or "--paper" or "--export-dpi":
                    if (i + 1 >= args.Length) return Usage(error, arg + " requires a value.");
                    string value = args[++i];
                    if (arg == "--level") levelText = value;
                    else if (arg == "--export-dpi")
                    {
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out exportDpi) || exportDpi <= 0)
                            return Usage(error, "--export-dpi requires a positive whole number.");
                    }
                    else if (arg == "--view") viewTexts.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    else if (arg == "--sheet") sheetTexts.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    else if (arg == "--scale")
                    {
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out scale) || scale <= 0)
                            return Usage(error, "--scale requires a positive whole number.");
                    }
                    else if (Paper(value) is { } size) paper = size;
                    else return Usage(error, "--paper requires one of A4, A3, A2, A1, A0.");
                    break;
                case "--where":
                    if (i + 1 >= args.Length) return Usage(error, "--where needs a filter: NAME=VALUE, NAME!=VALUE or NAME~TEXT.");
                    whereTexts.Add(args[++i]);
                    break;
                case "--viewport-image":
                    if (i + 6 >= args.Length
                        || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int viewportId)
                        || viewportId <= 0 || !Coordinate(i + 2, out double x) || !Coordinate(i + 3, out double y)
                        || !Coordinate(i + 4, out double width) || width <= 0
                        || !Coordinate(i + 5, out double height) || height <= 0 || string.IsNullOrWhiteSpace(args[i + 6])
                        || !imageFiles.TryAdd(viewportId, (x, y, width, height, args[i + 6])))
                        return Usage(error, "--viewport-image requires a unique viewport ID, X Y WIDTH HEIGHT in mm, and a JPEG path.");
                    i += 6;
                    break;
                default:
                    if (arg.StartsWith("--where=", StringComparison.Ordinal))
                    {
                        whereTexts.Add(arg["--where=".Length..]);
                        break;
                    }
                    if (arg.StartsWith("--", StringComparison.Ordinal)) return Usage(error, "Unknown option for print: " + arg + ".");
                    if (file == null) file = arg;
                    else if (outputPath == null) outputPath = arg;
                    else return Usage(error, "print takes one file and one output path.");
                    break;
            }
        }
        bool Coordinate(int index, out double value) =>
            double.TryParse(args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        if (file == null) return Usage(error, "print requires the file.");
        var whereFilters = new List<SheetFilter>();
        foreach (string text in whereTexts)
        {
            var parsed = SheetFilter.TryParse(text, out string? parseError);
            if (parsed == null) return Usage(error, parseError!);
            whereFilters.Add(parsed);
        }
        if (whereFilters.Count > 0 && sheetTexts.Count == 0 && !allSheets && !listSheets)
            return Usage(error, "--where selects sheets; it needs --sheet, --all-sheets or --list-sheets.");
        bool listing = listLevels || listViews || listSheets;
        if (imageFiles.Count > 0 && (listing || (!allSheets && sheetTexts.Count == 0) || allViews))
            return Usage(error, "--viewport-image requires --sheet or --all-sheets.");
        if (!listing && outputPath == null) return Usage(error, "print requires the output PDF path (or .svg for a level plan).");
        bool svgOutput = outputPath != null && outputPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        if (svgOutput && (allSheets || allViews || sheetTexts.Count > 0 || viewTexts.Count > 0 || whereFilters.Count > 0))
            return Usage(error, "SVG output supports level plan rendering only (--level, --scale, --paper); use a .pdf path for views and sheets.");
        // File identity also catches when a link in the output path points to the input model.
        if (outputPath != null && FileIdentity.SameFile(outputPath, file))
        {
            error.WriteLine("The output path is the input file. Nothing was read or written.");
            return RvtExitCodes.Usage;
        }

        var composeOptions = new SheetComposeOptions { PaperSize = paper, ExportDpi = exportDpi };
        if (imageFiles.Count > 0)
        {
            var images = new Dictionary<int, SheetViewportImage>();
            foreach (var (id, input) in imageFiles)
            {
                if (FileIdentity.SameFile(outputPath!, input.Path))
                    return Usage(error, "The PDF output path is a viewport image input.");
                try
                {
                    using var stream = File.OpenRead(input.Path);
                    if (stream.Length is < 4 or > 64 * 1024 * 1024)
                        return Usage(error, $"Viewport image {id} must be a JPEG no larger than 64 MiB.");
                    var bytes = new byte[(int)stream.Length];
                    stream.ReadExactly(bytes);
                    // The header is read here so that a file that is not a JPEG is reported by name, without the
                    // parameter name of the constructor.
                    var header = JpegHeader.Read(bytes);
                    if (header.Width <= 0 || header.Height <= 0)
                        return Usage(error, $"Viewport image {id} ({input.Path}) is not a JPEG.");
                    images.Add(id, new SheetViewportImage(new PdfJpegImage(bytes, header),
                        input.X, input.Y, input.Width, input.Height));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    error.WriteLine($"Cannot read viewport image {input.Path}: {exception.Message}");
                    return RvtExitCodes.InputError;
                }
            }
            composeOptions.ViewportImages = images;
        }

        RvtDocument document;
        try
        {
            document = RvtDocument.Open(file);
        }
        catch (RvtInputException exception)
        {
            error.WriteLine($"Cannot read {Path.GetFileName(file)}: {exception.Message}");
            return RvtExitCodes.InputError;
        }
        catch (RvtLimitException exception)
        {
            error.WriteLine($"Cannot read {Path.GetFileName(file)}: a reader limit cut the stream ({exception.Hit.Limit}).");
            return RvtExitCodes.LimitExceeded;
        }

        IReadOnlyList<PlanLevel> levels = PlanPrinter.Levels(document);
        IReadOnlyList<PlanView> views = PlanPrinter.Views(document);
        IReadOnlyList<ElevationView> elevations = ElevationPrinter.Views(document);
        IReadOnlyList<PrintableSheet> sheets = SheetPrinter.Sheets(document);
        IReadOnlyList<ComposedSheet> composed = SheetComposer.Sheets(document);
        HashSet<int>? whereSheets = null;
        if (whereFilters.Count > 0)
        {
            // A misspelt name stops with the names there are, as in rvt-prt and rvtio sheets.
            SheetCatalog catalog = SheetCatalog.Extract(document);
            var available = SheetFilter.AvailableNames(catalog);
            foreach (var filter in whereFilters)
            {
                if (!available.Contains(filter.Name))
                {
                    error.WriteLine($"Unknown sheet parameter '{filter.Name}'. Available: {string.Join(", ", available)}.");
                    return RvtExitCodes.Usage;
                }
            }
            whereSheets = catalog.Sheets.Where(sheet => whereFilters.All(filter => filter.Matches(sheet)))
                .Select(sheet => sheet.ElementId).ToHashSet();
            if (whereSheets.Count == 0)
            {
                error.WriteLine("[print] no sheet matches the --where filters; nothing was written.");
                return RvtExitCodes.Usage;
            }
        }
        IReadOnlyList<PrintableSheet> ListedSheets() =>
            whereSheets == null ? sheets : sheets.Where(sheet => whereSheets.Contains(sheet.SheetId)).ToList();
        IReadOnlyList<ComposedSheet> ListedComposed() =>
            whereSheets == null ? composed : composed.Where(sheet => whereSheets.Contains(sheet.SheetId)).ToList();
        if (listSheets)
        {
            WriteListedSheets(ListedSheets(), ListedComposed(), output, error);
            return RvtExitCodes.Success;
        }
        if (listLevels)
        {
            WriteListedLevels(levels, output);
            if (!listViews) return RvtExitCodes.Success;
        }
        if (listViews)
        {
            WriteListedViews(document, views, elevations, output, error);
            return RvtExitCodes.Success;
        }

        try
        {
            if (svgOutput)
            {
                if (levels.Count == 0)
                {
                    error.WriteLine("No level with a wall or column was found; nothing to print.");
                    return RvtExitCodes.DecodeError;
                }
                int? levelId = ResolveLevelId(levelText, levels);
                if (levelText != null && levelId == null)
                {
                    error.WriteLine($"No printable level is named or numbered '{levelText}'. --list-levels shows them.");
                    return RvtExitCodes.Usage;
                }

                PdfPageSize svgPaper;
                double effectiveScale;
                string temporarySvg = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var fs = File.Create(temporarySvg))
                        PlanPrinter.WriteSvg(document, fs, levelId, scale, new PlanPrintOptions { PaperSize = paper },
                            out svgPaper, out effectiveScale);
                    File.Move(temporarySvg, outputPath!, overwrite: true);
                }
                catch
                {
                    if (File.Exists(temporarySvg)) File.Delete(temporarySvg);
                    throw;
                }
                error.WriteLine($"[print] 1 page(s), first {svgPaper.WidthMillimetres:0} x {svgPaper.HeightMillimetres:0} mm (1:{effectiveScale:0}) -> {outputPath}");
                return RvtExitCodes.Success;
            }

            // Says which characters or fonts of the file the print has no glyphs for.
            using var diagnostics = DiagnosticSink.Use(error);
            PdfDocument pdf;
            if (allSheets)
            {
                IReadOnlyList<ComposedSheet> toCompose = ListedComposed();
                if (toCompose.Count == 0)
                {
                    error.WriteLine("No numbered sheet was found; nothing to compose.");
                    return RvtExitCodes.DecodeError;
                }
                var composeIds = toCompose.Select(sheet => sheet.SheetId).ToList();
                if (SheetComposer.ViewportImageProblem(document, composeIds, composeOptions.ViewportImages) is { } problem)
                    return Usage(error, problem);
                pdf = SheetComposer.RenderSheets(document, composeIds, composeOptions);
            }
            else if (allViews)
            {
                var ids = new List<int>();
                foreach (PlanView view in views) ids.Add(view.ViewId);
                foreach (ElevationView view in elevations) ids.Add(view.ViewId);
                // A view set is complete with the 3D views and the renderings.
                foreach (RvtIO.Model.Element other in ViewPrinter.OtherViews(document)) ids.Add(other.Id);
                if (ids.Count == 0)
                {
                    error.WriteLine("No printable view was found; nothing to print.");
                    return RvtExitCodes.DecodeError;
                }
                pdf = ViewPrinter.Render(document, ids, new PlanPrintOptions { PaperSize = paper });
            }
            else if (sheetTexts.Count > 0)
            {
                // Explicit names resolve against the complete catalogue; the --where filters
                // then intersect. Resolving against the filtered lists first would report a
                // filtered-out sheet as nonexistent instead of skipping it.
                ExplicitSheetSelection selection = SelectExplicitSheets(sheetTexts, sheets, composed, whereSheets);
                if (selection.Missing is { } missing)
                {
                    error.WriteLine($"No printable sheet is named or numbered '{missing}'. --list-sheets shows them.");
                    return RvtExitCodes.Usage;
                }
                if (selection.ComposedIds.Count == 0 && selection.SheetIds.Count == 0)
                {
                    error.WriteLine("[print] no sheet matches the --where filters; nothing was written.");
                    return RvtExitCodes.Usage;
                }
                var sheetIds = selection.SheetIds;
                var composedIds = selection.ComposedIds;
                if (composeOptions.ViewportImages != null && sheetIds.Count > 0)
                    return Usage(error, "Viewport images require sheets with decoded viewports.");
                if (SheetComposer.ViewportImageProblem(document, composedIds, composeOptions.ViewportImages) is { } imageProblem)
                    return Usage(error, imageProblem);
                pdf = sheetIds.Count == 0
                    ? SheetComposer.RenderSheets(document, composedIds, composeOptions)
                    : SheetPrinter.RenderSheets(document, sheetIds, new SheetPrintOptions { PaperSize = paper });
            }
            else if (viewTexts.Count > 0)
            {
                var viewIds = new List<int>();
                foreach (string text in viewTexts)
                {
                    int? resolved = ResolveView(text, views, elevations, ViewPrinter.OtherViews(document), document.RawData);
                    if (resolved == null)
                    {
                        error.WriteLine($"No printable view is named or numbered '{text}'. --list-views shows them.");
                        return RvtExitCodes.Usage;
                    }
                    viewIds.Add(resolved.Value);
                }
                pdf = ViewPrinter.Render(document, viewIds, new PlanPrintOptions { PaperSize = paper });
            }
            else
            {
                if (levels.Count == 0)
                {
                    error.WriteLine("No level with a wall or column was found; nothing to print.");
                    return RvtExitCodes.DecodeError;
                }
                int? levelId = ResolveLevelId(levelText, levels);
                if (levelText != null && levelId == null)
                {
                    error.WriteLine($"No printable level is named or numbered '{levelText}'. --list-levels shows them.");
                    return RvtExitCodes.Usage;
                }
                pdf = PlanPrinter.Render(document, levelId, scale, new PlanPrintOptions { PaperSize = paper });
            }

            // The PDF is written beside the target and moved over it, so a failure leaves the target as it was and the
            // output keeps its own directory (the temporary file is on the same volume).
            string temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                pdf.Save(temporary);
                File.Move(temporary, outputPath!, overwrite: true);
            }
            catch
            {
                if (File.Exists(temporary)) File.Delete(temporary);
                throw;
            }
            PdfPageSize page = pdf.Pages[0].Size;
            error.WriteLine($"[print] {pdf.Pages.Count} page(s), first {page.WidthMillimetres:0} x {page.HeightMillimetres:0} mm -> {outputPath}");
            return RvtExitCodes.Success;
        }
        catch (InvalidOperationException exception)
        {
            error.WriteLine(exception.Message);
            return RvtExitCodes.DecodeError;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Cannot write {outputPath}: {exception.Message}");
            return RvtExitCodes.Usage;
        }
    }

    internal static void WriteListedSheets(
        IReadOnlyList<PrintableSheet> listedSheets,
        IReadOnlyList<ComposedSheet> listedComposed,
        TextWriter output,
        TextWriter error)
    {
        if (listedComposed.Count > 0)
        {
            foreach (ComposedSheet sheet in listedComposed)
            {
                string sourceSuffix = sheet.SourceElementId is { } sourceId ? $"\tsource={sourceId}" : "";
                output.WriteLine($"{sheet.SheetId}\t{sheet.Number}\t{sheet.Name ?? ""}\t"
                    + $"{sheet.Page.WidthMillimetres:0}x{sheet.Page.HeightMillimetres:0} mm\t"
                    + $"{sheet.ViewportCount} views\t{sheet.TextCount} texts{sourceSuffix}");
            }
        }
        else
        {
            foreach (PrintableSheet sheet in listedSheets)
            {
                string sourceSuffix = sheet.SourceElementId is { } sourceId ? $"\tsource={sourceId}" : "";
                output.WriteLine($"{sheet.SheetId}\t{sheet.Number ?? ""}\t{sheet.Name ?? ""}\t"
                    + $"{sheet.WidthMillimetres:0}x{sheet.HeightMillimetres:0} mm\t{sheet.CurveCount} curves\t{sheet.TextCount} texts{sourceSuffix}");
            }
            if (listedSheets.Count == 0) error.WriteLine("No sheet with decoded linework was found.");
        }
    }

    internal static void WriteListedLevels(IReadOnlyList<PlanLevel> levels, TextWriter output)
    {
        foreach (PlanLevel level in levels)
        {
            string elevation = level.ElevationFeet is double feet
                ? (feet * 304.8).ToString("0", CultureInfo.InvariantCulture) + " mm" : "elevation not decoded";
            string sourceSuffix = level.SourceElementId is { } sourceId ? $"\tsource={sourceId}" : "";
            output.WriteLine($"{level.LevelId}\t{level.Name ?? "(unnamed)"}\t{elevation}{sourceSuffix}");
        }
    }

    internal static void WriteListedViews(
        RvtDocument document,
        IReadOnlyList<PlanView> views,
        IReadOnlyList<ElevationView> elevations,
        TextWriter output,
        TextWriter error)
    {
        foreach (PlanView view in views)
        {
            // New fields go after the existing ones, which keep their text.
            string levelSuffix = view.SourceLevelId is { } sourceLevelId ? $"\tlevel-source={sourceLevelId}" : "";
            string sourceSuffix = view.SourceElementId is { } sourceId ? $"\tsource={sourceId}" : "";
            output.WriteLine($"{view.ViewId}\t{view.Name}\t1:{view.Scale}\tlevel {view.LevelId}\tplan{sourceSuffix}{levelSuffix}");
        }
        foreach (ElevationView view in elevations)
        {
            string sourceSuffix = view.SourceElementId is { } sourceId ? $"\tsource={sourceId}" : "";
            output.WriteLine($"{view.ViewId}\t{view.Name}\t1:{view.Scale}\t{view.Direction}\televation{sourceSuffix}");
        }
        IReadOnlyList<RvtIO.Model.Element> otherViews = ViewPrinter.OtherViews(document);
        foreach (RvtIO.Model.Element other in otherViews)
        {
            string kind = other.RootClassName == "DBViewRendering" ? "rendering" : "3d";
            int otherScale = other.LookupParameter(RvtIO.BuiltIns.BuiltInParameter.VIEW_SCALE)?.Value is int value
                ? value : 0;
            string? otherSourceId = RvtIO.Sheets.SheetCatalog.SourceIdText(document.RawData, other.Id, other);
            string sourceSuffix = otherSourceId is { } sourceId ? $"\tsource={sourceId}" : "";
            output.WriteLine($"{other.Id}\t{other.Name}\t1:{otherScale}\t-\t{kind}{sourceSuffix}");
        }
        if (views.Count == 0 && elevations.Count == 0 && otherViews.Count == 0)
            error.WriteLine("No printable view was found.");
    }

    /// <summary>The id of the printable view a text names: a plan, elevation, 3D view, or rendering, by local id, native 64-bit id, or exact name.</summary>
    internal static int? ResolveView(
        string text,
        IReadOnlyList<PlanView> views,
        IReadOnlyList<ElevationView> elevations,
        IReadOnlyList<RvtIO.Model.Element>? otherViews = null,
        RvtIO.Model.RevitFileInfo? rawData = null)
    {
        foreach (PlanView view in views)
        {
            if (MatchesId(text, view.ViewId, view.SourceElementId) || string.Equals(view.Name, text, StringComparison.OrdinalIgnoreCase))
                return view.ViewId;
        }
        foreach (ElevationView view in elevations)
        {
            if (MatchesId(text, view.ViewId, view.SourceElementId) || string.Equals(view.Name, text, StringComparison.OrdinalIgnoreCase))
                return view.ViewId;
        }
        if (otherViews != null)
        {
            foreach (RvtIO.Model.Element other in otherViews)
            {
                string? otherSourceId = rawData != null
                    ? RvtIO.Sheets.SheetCatalog.SourceIdText(rawData, other.Id, other)
                    : other.SourceElementId;
                if (MatchesId(text, other.Id, otherSourceId) || string.Equals(other.Name, text, StringComparison.OrdinalIgnoreCase))
                    return other.Id;
            }
        }
        return null;
    }

    private static PdfPageSize? Paper(string name) => name.ToUpperInvariant() switch
    {
        "A4" => PdfPageSize.A4,
        "A3" => PdfPageSize.A3,
        "A2" => PdfPageSize.A2,
        "A1" => PdfPageSize.A1,
        "A0" => PdfPageSize.A0,
        _ => null,
    };

    /// <summary>Explicit <c>--sheet</c> texts resolved against the complete catalogue, then intersected
    /// with the <c>--where</c> filter: a sheet prints when it is one of those numbered and matches the
    /// filters. <see cref="Missing"/> names the first text no printable sheet carries; when it is null
    /// and both id lists are empty, the intersection removed everything.</summary>
    internal sealed record ExplicitSheetSelection(
        IReadOnlyList<int> SheetIds, IReadOnlyList<int> ComposedIds, string? Missing);

    /// <summary>Resolves explicit sheet names against every printable sheet, then keeps only the ids
    /// the <c>--where</c> filter matched (null keeps everything).</summary>
    internal static ExplicitSheetSelection SelectExplicitSheets(
        IEnumerable<string> sheetTexts,
        IReadOnlyList<PrintableSheet> sheets,
        IReadOnlyList<ComposedSheet> composed,
        ISet<int>? whereSheets)
    {
        var sheetIds = new List<int>();
        var composedIds = new List<int>();
        foreach (string text in sheetTexts)
        {
            ComposedSheet? composedMatch = null;
            foreach (ComposedSheet sheet in composed)
            {
                if (MatchesId(text, sheet.SheetId, sheet.SourceElementId)
                    || string.Equals(sheet.Number, text, StringComparison.OrdinalIgnoreCase))
                    composedMatch = sheet;
                if (composedMatch != null) break;
            }
            if (composedMatch != null)
            {
                composedIds.Add(composedMatch.SheetId);
                continue;
            }
            PrintableSheet? match = null;
            foreach (PrintableSheet sheet in sheets)
            {
                if (MatchesId(text, sheet.SheetId, sheet.SourceElementId)
                    || string.Equals(sheet.Number, text, StringComparison.OrdinalIgnoreCase))
                    match = sheet;
                if (match != null) break;
            }
            if (match == null) return new ExplicitSheetSelection([], [], text);
            sheetIds.Add(match.SheetId);
        }
        if (whereSheets != null)
        {
            composedIds.RemoveAll(id => !whereSheets.Contains(id));
            sheetIds.RemoveAll(id => !whereSheets.Contains(id));
        }
        return new ExplicitSheetSelection(sheetIds, composedIds, null);
    }

    internal static int? ResolveLevelId(string? levelText, IReadOnlyList<PlanLevel> levels)
    {
        if (levelText == null) return null;
        foreach (PlanLevel level in levels)
        {
            if (MatchesId(levelText, level.LevelId, level.SourceElementId)
                || string.Equals(level.Name, levelText, StringComparison.OrdinalIgnoreCase))
                return level.LevelId;
        }
        return null;
    }

    internal static bool MatchesId(string selector, int localId, string? sourceElementId)
    {
        const string SourcePrefix = "source:";
        const string NativePrefix = "native:";
        if (selector.StartsWith(SourcePrefix, StringComparison.OrdinalIgnoreCase))
            return MatchesExplicitSource(selector.AsSpan(SourcePrefix.Length), localId, sourceElementId);
        if (selector.StartsWith(NativePrefix, StringComparison.OrdinalIgnoreCase))
            return MatchesExplicitSource(selector.AsSpan(NativePrefix.Length), localId, sourceElementId);

        if (!long.TryParse(selector, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
            return false;
        if (sourceElementId != null && string.Equals(sourceElementId, selector, StringComparison.Ordinal))
            return true;
        return parsed <= int.MaxValue && (int)parsed == localId;
    }

    private static bool MatchesExplicitSource(ReadOnlySpan<char> idSpan, int localId, string? sourceElementId)
    {
        if (!long.TryParse(idSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
            return false;
        return sourceElementId != null
            ? long.TryParse(sourceElementId, NumberStyles.None, CultureInfo.InvariantCulture, out long sourceId) && sourceId == parsed
            : parsed <= int.MaxValue && (int)parsed == localId;
    }

    private static int Usage(TextWriter error, string problem)
    {
        error.WriteLine(problem);
        error.WriteLine("Usage: rvtio print <file.rvt> <out.pdf|out.svg> [--level <id|name>] [--view <id|name>] [--sheet <id|number>] "
            + "[--where FILTER] [--all-views] [--all-sheets] [--scale <n>] [--paper A4|A3|A2|A1|A0] [--export-dpi <n>] "
            + "[--viewport-image ID X Y WIDTH HEIGHT JPEG] [--list-levels] [--list-views] [--list-sheets]");
        return RvtExitCodes.Usage;
    }
}
