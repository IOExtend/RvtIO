using System.Text;
using RvtIO.Diagnostics;
using RvtIO.Internal;

namespace RvtIO.Cli;

internal static class SharedParameterAuditCommand
{
    private const string Usage = "Usage: rvtio audit-shared-parameters <model.rvt|model.rte|model.rfa> <shared-parameters.txt> [--report <report.json>]";

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["--help"] or ["-h"])
        {
            output.WriteLine(Usage);
            return RvtExitCodes.Success;
        }

        string? model = null, fop = null, reportPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--report")
            {
                if (reportPath != null || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return UsageError(error, "--report takes one path and can be given once.");
                reportPath = args[++i];
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
                return UsageError(error, $"Unknown option: {arg}.");
            else if (model == null)
                model = arg;
            else if (fop == null)
                fop = arg;
            else
                return UsageError(error, "Expected a model and a shared parameter file.");
        }

        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(fop) ||
            reportPath != null && string.IsNullOrWhiteSpace(reportPath))
            return UsageError(error, "A file path is missing or empty.");

        try
        {
            model = Path.GetFullPath(model);
            fop = Path.GetFullPath(fop);
            if (reportPath != null)
            {
                reportPath = Path.GetFullPath(reportPath);
                if (Directory.Exists(reportPath) || FileIdentity.SameFile(reportPath, model) || FileIdentity.SameFile(reportPath, fop))
                    return UsageError(error, "--report must name a file distinct from both inputs.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return UsageError(error, ex.Message);
        }

        SharedParameterAudit.Report report;
        try
        {
            var standard = SharedParameterAudit.ReadFop(fop);
            report = SharedParameterAudit.Compare(SharedParameterInventory.Read(model), standard);
        }
        catch (RvtLimitException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return RvtExitCodes.LimitExceeded;
        }
        catch (Exception ex) when (ex is RvtInputException or InvalidDataException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            error.WriteLine($"error: {ex.Message}");
            return RvtExitCodes.InputError;
        }

        if (reportPath == null)
            output.WriteLine(DowngradeCommand.SerializeReport(report));
        else if (DowngradeCommand.WriteReport(error, reportPath, report, RvtExitCodes.Success) != RvtExitCodes.Success)
            return RvtExitCodes.Usage;

        return report.UnreadableDefinitions.Count == 0 ? RvtExitCodes.Success : RvtExitCodes.PartialRead;
    }

    private static int UsageError(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine(Usage);
        return RvtExitCodes.Usage;
    }
}
