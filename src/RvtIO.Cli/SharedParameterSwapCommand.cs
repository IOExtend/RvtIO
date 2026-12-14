using System.Globalization;
using System.Text;

namespace RvtIO.Cli;

internal static class SharedParameterSwapCommand
{
    internal const string Usage =
        "Usage: rvtio swap-shared-parameters <source.rvt|.rte|.rfa> <output> <shared-parameters.txt> <map.txt>";

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["--help"] or ["-h"])
        {
            output.WriteLine(Usage);
            return RvtExitCodes.Success;
        }
        if (args.Length != 4 || args.Any(string.IsNullOrWhiteSpace) || args.Any(a => a.StartsWith("--", StringComparison.Ordinal)))
        {
            error.WriteLine(Usage);
            return RvtExitCodes.Usage;
        }

        List<RvtSharedParameterSwap> swaps;
        try
        {
            var standard = SharedParameterAudit.ReadFop(args[2]).GroupBy(p => p.Guid).ToDictionary(g => g.Key, g => g.ToArray());
            swaps = ReadMap(File.ReadAllText(args[3], new UTF8Encoding(false, true)), guid =>
                standard.TryGetValue(guid, out var found) ? found.Length == 1 ? found[0]
                    : throw new InvalidDataException($"{guid} is listed more than once in the shared parameter file.")
                : throw new InvalidDataException($"{guid} is not in the shared parameter file."));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            error.WriteLine($"error: {ex.Message}");
            return RvtExitCodes.InputError;
        }

        try
        {
            var result = RvtWriter.SwapSharedParameters(args[0], args[1], swaps);
            output.WriteLine(result.RewrittenRecordCount == 0
                ? $"Saved: {Path.GetFileName(result.OutputPath)} (every parameter already matched)"
                : $"Saved: {Path.GetFileName(result.OutputPath)} ({result.RewrittenRecordCount} records revised)");
            return RvtExitCodes.Success;
        }
        catch (RvtWriteRefusedException ex)
        {
            error.WriteLine($"error [{ex.Kind}]: {ex.Message}");
            return SaveAsCommand.Refused;
        }
        catch (RvtLimitException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return RvtExitCodes.LimitExceeded;
        }
        catch (Exception ex) when (ex is RvtInputException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"error: {ex.Message}");
            return RvtExitCodes.InputError;
        }
    }

    /// <summary>Reads one swap per line: the model's GUID and, when it changes, the GUID it gets. The new GUID's row of the
    /// shared parameter file gives the name, description and data type the parameter must already have.</summary>
    internal static List<RvtSharedParameterSwap> ReadMap(string text, Func<Guid, SharedParameterAudit.FopParameter> definition)
    {
        var swaps = new List<RvtSharedParameterSwap>();
        int number = 0;
        foreach (string raw in text.Split('\n'))
        {
            number++;
            string line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            string[] cells = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (cells.Length is not (1 or 2) || !Guid.TryParse(cells[0], out var from)
                || !Guid.TryParse(cells[^1], out var to))
                throw new InvalidDataException($"Map line {number.ToString(CultureInfo.InvariantCulture)}: expected an old GUID and an optional new GUID.");
            var row = definition(to);
            swaps.Add(new(from, to, row.Name, row.Description, row.DataType.ToUpperInvariant(), row.DataCategory));
        }
        if (swaps.Count == 0)
            throw new InvalidDataException("The map lists no shared parameters.");
        return swaps;
    }
}
