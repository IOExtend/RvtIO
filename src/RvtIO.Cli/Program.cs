using RvtIO;
using RvtIO.Ifc;

/// <summary>The command line of the <c>rvtio</c> tool. This file holds the entry point and the usage text; the commands are in
/// ExportCommand.cs (export), ReadCommands.cs (reports through the library), DiagnosticsCommands.cs (structure reports) and
/// DeveloperCommands.cs (raw analysis).</summary>
internal static partial class Program
{
    private const string UsageText = """
        Usage: rvtio <file.rvt|file.rfa> [output.ifc|output.json|output.glb] [options]
               rvtio --help | --version

        Reads a Revit file and writes IFC, GLB, element CSV, JSON, or an IOScene scene. A .ifc output path writes IFC and a .glb
        output path writes binary glTF 2.0 (GLB); any other path writes JSON (default output.json). Pass multiple output
        options (--ifc, --glb, --csv, --scene, --compact-json, --full-json) to write several formats from a single file read.
        Diagnostics go to standard error.

        Export options:
          --ifc <file.ifc>                  write IFC output to the specified path
          --glb <file.glb>                  write binary glTF 2.0 (.glb) output to the specified path
          --csv <file.csv>                  write one record per element with GLB identifiers and SI quantities
          --scene <file.json>               write IOScene scene JSON to the specified path
          --compact-json [file.json]        write compact JSON (optionally to the specified path)
          --full-json <file.json>           write the full JSON dump to the specified path
          --json <file.json>                write JSON to the specified path (compact by default, full if --json-full)
          --json-full                       write the full JSON dump (every parameter and the geometry) instead of the compact JSON
          --json-indent                     indent the full JSON dump (requires full JSON output)
          --compact-json                    write the compact JSON, which is the default for a JSON output
          --json-class-prefix <text>        text put in front of the class names in the compact JSON "name" field
                                            (--json-class-prefix=<text> also takes text that starts with "--")
          --ifc-profile <legacy|current>    IFC output profile (default: current)
          --ifc-revit-parameters            write the Revit parameters as IFC property sets
          --ifc-revit-parameter-groups      write them as one property set per parameter group (implies --ifc-revit-parameters)
          --ifc-revit-parameter-units <ifc|internal>
                                            unit system for Revit parameters: ifc (IFC length/area/volume/angle units and SI
                                            units for other physical specs; implies --ifc-revit-parameters) or internal (default)
          --ifc-revit-parameter-names <display|builtin>
                                            property naming for Revit parameters: display (display names with BuiltInParameter
                                            in Description, user parameter names instead of IDs; implies --ifc-revit-parameters)
                                            or builtin (default)
          --ifc-no-base-quantities          leave out the base quantity sets
          --ifc-opening-legacy-axes         name the sides of the opening of a door or window by the frame they are measured in (Height
                                            along the wall, Width vertical), as earlier releases did; by default the opening has the Width
                                            (along the wall) and Height of the door or window, as Revit has them
          --ifc-opening-host-axes           accepted and ignored: this is now the default
          --ifc-split-rebar-sets            write each bar of a rebar set as its own IfcReinforcingBar, with an IfcGroup per set, as
                                            Revit 2021's exporter does; by default a set is one IfcReinforcingBar (current profile)
          --ifc-braces-as-beams             write braces as IfcBeam, as Revit 2021's exporter does; by default a brace is an IfcMember
                                            (current profile)
          --ifc-phase <last|all|id>         phase whose state is exported: elements demolished at or before it or created after it and, unless
                                            --ifc-room-phase says otherwise, rooms of other phases are left out. Default: the last phase for the
                                            current profile, every phase for the legacy profile (IFC only)
          --ifc-room-phase <last|all|id>    rooms to export: the last phase, every phase or one native phase id (IFC only)
          --ifc-length-unit <mm|cm|m|in|ft> length unit family written to the IFC file: millimetres, centimetres, metres, inches or feet.
                                            Default: the unit stored in the project for the current profile (mm, m or ft; mm for any other
                                            unit), mm for the legacy profile (IFC only)
          --ifc-timestamp <timestamp>       UTC timestamp for the STEP FILE_NAME header (ISO-8601 or Unix epoch seconds; IFC only)
          --revit-localization <dir>        deprecated, ignored: the system family names are built in
          --r22-layout, --no-r22-layout      deprecated, ignored: every release is read by the layout it stores
          --keep-all-copies                 decode every copy of an element that several partition streams hold, instead of only the current one
                                            (a file saved in several increments; the current copy is kept by default)
          --resolve-current-copies          the earlier opt-in for the default, accepted without effect
          --report <report.json>            write the JSON report of the run (read streams, limits, skipped elements, exported fraction)
          --allow-partial                   export what was read when a reader limit cut a stream (exit code 0 instead of 3)
          --strict                          fail when a read is partial even without hitting a limit (exit code 6 instead of 0; nothing is exported)
          --raise-limits                    raise the limits that cut a damaged stream while it is recovered (very large models)

        Exit codes: 0 done; 1 usage error; 2 the input cannot be read (missing, not a Revit file, cut or damaged);
        3 a stream exceeded a reader limit and the read was cut; 4 a decoder failed on the content of a readable file;
        6 the read was partial and --strict was given.
        The report format is described in docs/export-report.md.

        Report options (read the file and print or write a report instead of exporting):
          --api-demo                        print a tour of the document API
          --inspect <id1,id2,...>           print identity, parameters and geometry counts of elements
          --diag-dump <id1,id2,...>         hex dump of the blocks of elements
          --find-str <text>                 find a UTF-16 text in the decompressed partition chunks
          --sketch-owner-dump <path.csv>    write the closed sketch loops of every sketch-owning element
          --inspect-batch <ids-file> <out.csv>    inspect many ids in one pass (ids: one per line or comma separated)
          --list-category <categoryId> <out.csv>  list the elements of one category
          info <file-or-dir> [output] [--format text|json|jsonl|csv] [--csv|--jsonl|--json] [--output <path>] [--no-recursive] [--redact]
                                            inspect metadata without reading geometry or Partitions (single file or recursive folder inventory)
          diff <left.rvt> <right.rvt> [output.json] [--json [path]] [--output <path>] [--category <name|id>] [--element <uniqueId|id>] [--redact]
                                            compare two Revit revisions (additions, removals, parameters, types, placement, geometry, links)
          sheets <file.rvt|file.rfa> [output.json] [--where FILTER] [--params] [--csv] [--json]
                                            write the sheet catalog (sheets, viewports, parameters, limits not decoded) as JSON
          print <file.rvt> <out.pdf|out.svg> [--level <id|name>] [--view <id|name>] [--sheet <id|number>] [--where FILTER] [--scale <n>]
                                            [--all-views] [--all-sheets] [--paper A4|A3|A2|A1|A0] [--export-dpi <n>]
                                            [--viewport-image ID X Y WIDTH HEIGHT JPEG]
                                            [--list-levels] [--list-views] [--list-sheets]
                                            render the plan of one level (to PDF or SVG), one or more views (plans and elevations) or all of
                                            them, or one or more sheets, to PDF

        Developer options (measurement and comparison dumps, not a stable interface):
          --dev-external-dump <path>        text dump of the model for CompoundStructure layers
          --dev-external-dump-prefix <regex>  class name prefix in that dump
          --dev-candidates <tsv>            compact JSON: write every listed parameter before the value gate
          --dev-trace <tsv>                 compact JSON: write why each listed parameter was written or dropped
          --dev-facts <tsv>                 compact JSON: write the facts that decide the phase parameters
          --dev-fact-names <a,b,...>        extra facts for --dev-facts
          --dev-user-params <tsv>           compact JSON: write the parameter definitions of the file
          --dev-collisions <tsv>            compact JSON: write user parameters that share a group and label
          --dev-solids <tsv>                compact JSON: write the solid quantities; with --dev-solids-only stop after it
          --dev-native <ids>                compact JSON: print the native record of elements
          downgrade <source.rvt> --target-profile <file> (--check | --output <file>) [--guid-rule exact|minimal] [--allow-loss] [--restore-legacy-analytics] [--report <report.json>]
                                            (first argument) plan the class table edit that would let an older release load a newer
                                            project (--check) and write a downgraded copy with BasicFileInfo pointed
                                            at the target release (--output, same-width edit or cross-width transcode); the profile is a project or
                                            family saved by that older release; exit code 5 when the releases are out of scope
          save-as <source.rvt|source.rfa> [<output.rvt|output.rfa>] [--check] [--report <report.json>]
                                            (first argument) inspect the write-capability matrix (--check) or write a verified lossless
                                            copy of a local 2020-2027 project or family; exit code 5 when refused by the matrix
          set-parameter <source.rvt> <output.rvt> <element-id> <parameter-id|built-in-name> <value>
                                            replace a supported parameter in a local Revit 2020-2027 project
          set-family-parameter <source.rfa> <output.rfa> <type-name> <parameter-id|built-in-name> <value>
                                            replace a supported parameter on a type in a local Revit 2020-2027 family
          edit-parameters <source.rvt|source.rfa> <output.rvt|output.rfa> <edits.json>
                                            apply an ordered batch of supported parameter assignments and clears atomically
          audit-shared-parameters <model.rvt|model.rte|model.rfa> <shared-parameters.txt> [--report <report.json>]
                                            compare shared parameter definitions by GUID and write a JSON report
          swap-shared-parameters <source.rvt|.rte|.rfa> <output> <shared-parameters.txt> <map.txt>
                                            write a copy in which shared parameters get the GUID, name and description of
                                            another row of the shared parameter file (map: old GUID, new GUID per line)
          coverage <file.rvt> [--report <report.json>] [--top <n>]
                                            (first argument) count the records of the partition streams that the class schema of the
                                            file walks to their last byte, per channel and class; writes nothing but the report
          coverage <file.rvt> --trace <class|owner,...> [--trace-reason <text>] [--trace-max <n>] [--trace-channel <n>]
                                            [--trace-bytes <n>] [--trace-family]
                                            (developer aid) print the field walk of single records instead of counting them
          --schema-dump <file> <out.json>   (first argument) write the class schema embedded in a file
          --schema-check <file|json> [out.txt]   (first argument) validate a class schema
          --schema-diff <a> <b> [out.txt]   (first argument) compare two class schemas
          --rebar-dump <file> ...           (first argument) dump rebar records
          --parse-block <block.bin>...      (first argument) decode raw geometry block files
          --elemtable-diag [--wide] [--wide-at n] [--wide-lo n] [--wide-hi n] [--blocks] [--no-recover] [--no-d64] [--trim]
                                            [--sweep n] [--pin1 n] [--force idx:delta,...] [--dump-partial]
          --class-census <out.json>  --tf-calibrate  --episode-check <ids>  --test-decoders <gzfile>
          --dump-chunks <dir>  --dump-storage <name> <dir>  --name-scan  --typemap  --block-map  --block-dump <0xCLASS>
          --decode-blocks  --decode-catc  --search-global <text>  --hex-search <hex>  --chunk-dump <idx>:<off>:<len>
          --block-scan <ids>  --rec-dump <ids>  --grep-inspect <ids>
        """;

    // Options that take one value, and options that take two; every other option starting with "--" is a switch.
    private static readonly HashSet<string> OneValueOptions =
    [
        "--ifc", "--glb", "--csv", "--scene", "--full-json", "--json",
        "--ifc-profile", "--ifc-phase", "--ifc-room-phase",
        RvtIO.Cli.IfcConfigurationOptions.SchemaOption,
        RvtIO.Cli.IfcConfigurationOptions.ModelViewOption,
        RvtIO.Cli.IfcConfigurationOptions.ModelViewAliasOption,
        RvtIO.Cli.IfcConfigurationOptions.PresetOption,
        RvtIO.Cli.IfcConfigurationOptions.ConfigOption,
        RvtIO.Cli.IfcConfigurationOptions.SaveConfigOption,
        RvtIO.Cli.IfcConfigurationOptions.RevitParameterUnitsOption,
        RvtIO.Cli.IfcConfigurationOptions.RevitParameterNamesOption,
        RvtIO.Cli.IfcLengthUnitOption.Name, RvtIO.Cli.IfcTimestampOption.Name, "--json-class-prefix", "--revit-localization", "--inspect", "--diag-dump", "--find-str",
        "--sketch-owner-dump", "--dev-external-dump", "--dev-external-dump-prefix", "--dev-candidates", "--dev-trace", "--dev-facts",
        "--dev-fact-names", "--dev-user-params", "--dev-collisions", "--dev-solids", "--dev-native", "--class-census", "--episode-check",
        "--test-decoders", "--dump-chunks", "--block-dump", "--search-global", "--hex-search", "--chunk-dump", "--block-scan", "--rec-dump",
        "--grep-inspect", "--wide-at", "--wide-lo", "--wide-hi", "--sweep", "--pin1", "--force", "--report",
    ];

    private static readonly HashSet<string> TwoValueOptions = ["--dump-storage", "--inspect-batch", "--list-category"];

    private static readonly HashSet<string> SwitchOptions =
    [
        "--json-full", "--json-indent", "--compact-json", "--ifc-revit-parameters", "--ifc-revit-parameter-groups", "--ifc-no-base-quantities",
        RvtIO.Cli.IfcConfigurationOptions.NoSpacesOption, RvtIO.Cli.IfcConfigurationOptions.SplitRebarSetsOption,
        RvtIO.Cli.IfcConfigurationOptions.BracesAsBeamsOption,
        RvtIO.Cli.IfcConfigurationOptions.CapabilitiesOption,
        ..RvtIO.Cli.OpeningAxesOption.Names, "--r22-layout",
        "--no-r22-layout", ..RvtIO.Cli.CurrentCopiesOption.Names, "--allow-partial", "--strict", "--raise-limits", "--api-demo", "--dev-solids-only", "--elemtable-diag", "--tf-calibrate", "--name-scan", "--typemap", "--block-map",
        "--decode-blocks", "--decode-catc", "--wide", "--blocks", "--no-recover", "--no-d64", "--trim", "--dump-partial",
    ];

    internal static int Main(string[] args) => Run(args);

    private static int Run(string[] args, Action<RvtReaderOptions>? configureReader = null)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine(UsageText);
            return 1;
        }
        if (args[0] is "--help" or "-h")
        {
            Console.Out.WriteLine(UsageText);
            return 0;
        }
        if (args[0] == "--version")
        {
            var version = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
                ?? typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown";
            Console.Out.WriteLine($"rvtio {version.Split('+')[0]}");
            return 0;
        }

        // The library prints nothing by itself: the tool routes the diagnostics of every parser to standard error.
        using var diagnostics = DiagnosticSink.Use(Console.Error);

        // Accepted for scripts written for the releases that had them; no read rewrites a file into another layout any more.
        foreach (string obsolete in args.Where(arg => arg is "--r22-layout" or "--no-r22-layout").Distinct())
            Console.Error.WriteLine($"warning: {obsolete} is obsolete and ignored: every release is read by the layout it stores.");

        // --schema-dump / --schema-check / --schema-diff: the class schema embedded in a Revit file (Formats/Latest), see TfSchemaTools.
        if (args[0].StartsWith("--schema-")) return RvtIO.Parsing.TfSchemaTools.Run(args, Console.Out, Console.Error);
        if (args[0] == "downgrade") return RvtIO.Cli.DowngradeCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "save-as") return RvtIO.Cli.SaveAsCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "set-parameter") return RvtIO.Cli.SetParameterCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "set-family-parameter") return RvtIO.Cli.SetParameterCommand.Run(args[1..], Console.Out, Console.Error, familyFile: true);
        if (args[0] == "edit-parameters") return RvtIO.Cli.SetParameterCommand.RunBatch(args[1..], Console.Out, Console.Error);
        if (args[0] == "swap-shared-parameters") return RvtIO.Cli.SharedParameterSwapCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "audit-shared-parameters") return RvtIO.Cli.SharedParameterAuditCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "coverage") return RvtIO.Cli.CoverageCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "info") return RvtIO.Cli.InfoCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "diff") return RvtIO.Cli.DiffCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "sheets") return RvtIO.Cli.SheetsCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "print") return RvtIO.Cli.PrintCommand.Run(args[1..], Console.Out, Console.Error);
        if (args[0] == "--rebar-dump") return RvtIO.RebarDump.Run(args[1..]);
        if (args[0] == "--parse-block") return ParseBlock(args);

        if (FindUnknownOption(args) is { } unknownOption)
        {
            Console.Error.WriteLine($"Unknown option: {unknownOption}. Run 'rvtio --help' for the list of options.");
            return 1;
        }

        if (!RvtIO.Cli.JsonClassPrefixOption.TryParse(args, out string jsonClassPrefix, out string? jsonClassPrefixError, ValueCount))
        {
            Console.Error.WriteLine(jsonClassPrefixError);
            return 1;
        }
        bool jsonIndent = HasSwitch(args, "--json-indent");
        if (args[0] == "--json-indent")
        {
            Console.Error.WriteLine("--json-indent must follow the input file.");
            return 1;
        }

        string rvtPath = args[0];
        string? positionalOutput = args.Length >= 2 && !args[1].StartsWith("--") ? args[1] : null;
        if (positionalOutput != null && string.IsNullOrWhiteSpace(positionalOutput))
        {
            Console.Error.WriteLine("Output destination path must not be empty.");
            return 1;
        }

        string? ifcPath = null;
        string? glbPath = null;
        string? csvPath = null;
        string? scenePath = null;
        string? fullJsonPath = null;
        string? explicitJsonPath = null;
        string? compactJsonPath = null;
        bool hasCompactJsonOption = false;

        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--ifc" or "--glb" or "--csv" or "--scene" or "--full-json" or "--json")
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    Console.Error.WriteLine($"{arg} requires a path.");
                    return 1;
                }
                string path = args[++i];
                if (arg == "--ifc") ifcPath = path;
                else if (arg == "--glb") glbPath = path;
                else if (arg == "--csv") csvPath = path;
                else if (arg == "--scene") scenePath = path;
                else if (arg == "--full-json") fullJsonPath = path;
                else if (arg == "--json") explicitJsonPath = path;
            }
            else if (arg == "--compact-json")
            {
                hasCompactJsonOption = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    string candidate = args[++i];
                    if (string.IsNullOrWhiteSpace(candidate))
                    {
                        Console.Error.WriteLine("--compact-json requires a path.");
                        return 1;
                    }
                    compactJsonPath = candidate;
                }
            }
        }

        bool jsonFull = args.Contains("--json-full");
        if (jsonFull && hasCompactJsonOption)
        {
            Console.Error.WriteLine("--compact-json and --json-full exclude each other.");
            return 1;
        }

        if (explicitJsonPath != null)
        {
            if (jsonFull) fullJsonPath ??= explicitJsonPath;
            else compactJsonPath ??= explicitJsonPath;
        }

        static bool IsNonJsonPositionalExtension(string path) =>
            path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase);

        if (positionalOutput != null)
        {
            if (positionalOutput.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase))
            {
                ifcPath ??= positionalOutput;
            }
            else if (positionalOutput.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            {
                glbPath ??= positionalOutput;
            }
            else
            {
                if (jsonFull) fullJsonPath ??= positionalOutput;
                else compactJsonPath ??= positionalOutput;
            }
        }

        if (hasCompactJsonOption && compactJsonPath == null)
        {
            compactJsonPath = (positionalOutput != null && !IsNonJsonPositionalExtension(positionalOutput))
                ? positionalOutput
                : "output.json";
        }

        bool anyExplicitOutput = ifcPath != null || glbPath != null || csvPath != null || scenePath != null || compactJsonPath != null || fullJsonPath != null;
        if (!anyExplicitOutput)
        {
            if (jsonFull) fullJsonPath = "output.json";
            else compactJsonPath = "output.json";
        }

        // A full-output switch used as another option's value does not request a dump.
        if (jsonIndent && (fullJsonPath == null || !(HasSwitch(args, "--json-full") || HasSwitch(args, "--full-json"))))
            return JsonIndentUsageError();

        // Refuse indentation only when dispatch actually selects an operation in place of the export.
        int RunInsteadOfExport(Func<int> run) => jsonIndent ? JsonIndentUsageError() : run();

        string? externalDumpPath = null;
        string? externalDumpClassPrefix = null;
        string? diagDumpIds = null;
        bool apiDemo = args.Contains("--api-demo");
        bool revitParameterGroups = args.Contains("--ifc-revit-parameter-groups");
        bool includeIfcRevitParameters = args.Contains("--ifc-revit-parameters") || revitParameterGroups;
        bool baseQuantities = !args.Contains("--ifc-no-base-quantities");
        bool openingLegacyAxes = RvtIO.Cli.OpeningAxesOption.Legacy(args);
        string? roomPhaseOption = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--ifc-room-phase") continue;
            if (roomPhaseOption != null || i + 1 >= args.Length
                || (args[i + 1] is not ("last" or "all") && (!int.TryParse(args[i + 1],
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                    out int phase) || phase < 0)))
            {
                Console.Error.WriteLine("--ifc-room-phase requires one value: last, all or a native phase ID.");
                return 1;
            }
            roomPhaseOption = args[++i];
        }
        string? exportPhaseOption = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--ifc-phase") continue;
            if (exportPhaseOption != null || i + 1 >= args.Length
                || (args[i + 1] is not ("last" or "all") && !int.TryParse(args[i + 1],
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)))
            {
                Console.Error.WriteLine("--ifc-phase requires one value: last, all or a native phase ID.");
                return 1;
            }
            exportPhaseOption = args[++i];
        }
        var profile = RvtIO.Ifc.IfcProfile.Current;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--ifc-profile") continue;
            if (i + 1 >= args.Length || args[i + 1] is not ("legacy" or "current"))
            {
                Console.Error.WriteLine("--ifc-profile requires one value: legacy or current.");
                return 1;
            }
            profile = args[i + 1] == "legacy" ? RvtIO.Ifc.IfcProfile.Legacy : RvtIO.Ifc.IfcProfile.Current;
        }
        if (!RvtIO.Cli.IfcTimestampOption.TryParse(args, out DateTimeOffset? ifcTimestamp, out string? ifcTimestampError))
        {
            Console.Error.WriteLine(ifcTimestampError);
            return 1;
        }
        if (!RvtIO.Cli.IfcLengthUnitOption.TryParse(args, out IfcUnitFamily? ifcLengthUnit, out string? ifcLengthUnitError))
        {
            Console.Error.WriteLine(ifcLengthUnitError);
            return 1;
        }
        if (!RvtIO.Cli.IfcConfigurationOptions.TryParse(args, out var cliIfcOptions, out string? ifcConfigCliError))
        {
            Console.Error.WriteLine(ifcConfigCliError);
            return 1;
        }
        if (cliIfcOptions.ShowCapabilities)
        {
            if (jsonIndent) return JsonIndentUsageError();
            RvtIO.Cli.IfcConfigurationOptions.WriteCapabilities(Console.Out);
            return 0;
        }
        bool hasIfcOutput = ifcPath != null;
        if ((jsonFull || hasCompactJsonOption) && positionalOutput != null && IsNonJsonPositionalExtension(positionalOutput) && compactJsonPath == null && fullJsonPath == null)
        {
            Console.Error.WriteLine("--compact-json and --json-full write JSON: use a non-.ifc/.glb output path.");
            return 1;
        }
        if (exportPhaseOption != null && !hasIfcOutput)
        {
            Console.Error.WriteLine("--ifc-phase requires IFC output.");
            return 1;
        }
        if (roomPhaseOption != null && !hasIfcOutput)
        {
            Console.Error.WriteLine("--ifc-room-phase requires IFC output.");
            return 1;
        }
        if (ifcTimestamp != null && !hasIfcOutput)
        {
            Console.Error.WriteLine("--ifc-timestamp requires IFC output.");
            return 1;
        }
        if (ifcLengthUnit != null && !hasIfcOutput)
        {
            Console.Error.WriteLine("--ifc-length-unit requires IFC output.");
            return 1;
        }
        if ((cliIfcOptions.Schema.HasValue || cliIfcOptions.ModelView.HasValue || cliIfcOptions.Preset.HasValue || cliIfcOptions.ConfigPath != null || cliIfcOptions.NoSpaces || cliIfcOptions.SplitRebarSets || cliIfcOptions.BracesAsBeams || cliIfcOptions.RevitParameterUnits.HasValue || cliIfcOptions.RevitParameterNames.HasValue) && !hasIfcOutput && cliIfcOptions.SaveConfigPath == null)
        {
            Console.Error.WriteLine("IFC schema, model view, preset, config, Revit parameter formatting, space, rebar set and brace options require IFC output.");
            return 1;
        }

        if (cliIfcOptions.SaveConfigPath is { } saveConfigPath
            && !RvtIO.Cli.IfcConfigurationOptions.CanSaveConfiguration(
                saveConfigPath, hasIfcOutput || !rvtPath.StartsWith("--", StringComparison.Ordinal) ? rvtPath : null,
                cliIfcOptions.ConfigPath, hasIfcOutput ? [
                    ifcPath, glbPath, csvPath, compactJsonPath, fullJsonPath, scenePath, ValueOf(args, "--report"), ValueOf(args, "--dev-external-dump"),
                    ..RvtIO.Cli.ReportPathOption.DumpOptions.Select(option => ValueOf(args, option)),
                ] : []))
            return 1;

        if (!RvtIO.Cli.IfcConfigurationOptions.TryBuildConfiguration(
                cliIfcOptions,
                profile,
                profileWasExplicit: args.Contains("--ifc-profile"),
                revitParameters: includeIfcRevitParameters,
                revitParameterGroups: revitParameterGroups,
                baseQuantities: baseQuantities,
                baseQuantitiesWasExplicit: args.Contains("--ifc-no-base-quantities"),
                openingQuantitiesSwapped: openingLegacyAxes,
                openingQuantitiesWasExplicit: args.Any(a => RvtIO.Cli.OpeningAxesOption.Names.Contains(a)),
                exportPhaseId: int.TryParse(exportPhaseOption, out int parsedExportPhase) ? parsedExportPhase : null,
                exportAllPhases: string.Equals(exportPhaseOption, "all", StringComparison.OrdinalIgnoreCase),
                exportPhaseWasExplicit: exportPhaseOption != null,
                roomExportPhaseId: int.TryParse(roomPhaseOption, out int parsedRoomPhase) ? parsedRoomPhase : null,
                exportRoomsOfAllPhases: string.Equals(roomPhaseOption, "all", StringComparison.OrdinalIgnoreCase),
                roomPhaseWasExplicit: roomPhaseOption != null,
                lengthUnit: ifcLengthUnit,
                timestamp: ifcTimestamp,
                out var mergedIfcConfiguration,
                out var resolvedIfcConfiguration,
                out string? ifcConfigValidationError))
        {
            Console.Error.WriteLine(ifcConfigValidationError);
            return 1;
        }
        if (cliIfcOptions.SaveConfigPath is { } configOnlyPath && !hasIfcOutput)
            return RunInsteadOfExport(() => RvtIO.Cli.IfcConfigurationOptions.SaveConfiguration(configOnlyPath, mergedIfcConfiguration) ? 0 : 1);
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--dev-external-dump") externalDumpPath = args[i + 1];
            if (args[i] == "--dev-external-dump-prefix") externalDumpClassPrefix = args[i + 1];
            if (args[i] == "--diag-dump") diagDumpIds = args[i + 1];
        }

        string? inspectIds = ValueOf(args, "--inspect");
        string? searchStr = ValueOf(args, "--find-str");
        string? recDumpIds = ValueOf(args, "--rec-dump");
        string? hexSearch = ValueOf(args, "--hex-search");
        string? blockScanIds = ValueOf(args, "--block-scan");
        string? grepInspectIds = ValueOf(args, "--grep-inspect");
        string? chunkDumpArg = ValueOf(args, "--chunk-dump");
        string? classCensusPath = ValueOf(args, "--class-census");
        string? episodeCheckIds = ValueOf(args, "--episode-check");
        string? testDecodersFile = ValueOf(args, "--test-decoders");
        string? dumpChunksDir = ValueOf(args, "--dump-chunks");
        string? blockDumpArg = ValueOf(args, "--block-dump");
        string? searchStream = ValueOf(args, "--search-global");
        string? sketchOwnerDumpPath = ValueOf(args, "--sketch-owner-dump");

        // --dump-storage <name> <outDir>
        string? dumpStorageName = null, dumpStorageDir = null;
        for (int i = 0; i < args.Length - 2; i++)
            if (args[i] == "--dump-storage") { dumpStorageName = args[i + 1]; dumpStorageDir = args[i + 2]; }
        // --inspect-batch <ids-file> <out.csv>
        string? inspectBatchIdsFile = null;
        string? inspectBatchOutPath = null;
        for (int i = 0; i < args.Length - 2; i++)
            if (args[i] == "--inspect-batch") { inspectBatchIdsFile = args[i + 1]; inspectBatchOutPath = args[i + 2]; }
        // --list-category <categoryId> <out.csv>
        string? listCategoryOutPath = null;
        int? listCategoryId = null;
        for (int i = 0; i < args.Length - 2; i++)
            if (args[i] == "--list-category" && int.TryParse(args[i + 1], out int lcCat))
            { listCategoryId = lcCat; listCategoryOutPath = args[i + 2]; }

        if (chunkDumpArg != null) return RunInsteadOfExport(() => ChunkDump(rvtPath, chunkDumpArg));
        if (args.Contains("--elemtable-diag")) return RunInsteadOfExport(() => ElemTableDiag(args, rvtPath));
        if (grepInspectIds != null) return RunInsteadOfExport(() => GrepInspect(rvtPath, grepInspectIds));
        if (classCensusPath != null) return RunInsteadOfExport(() => ClassCensus(rvtPath, classCensusPath));
        if (args.Contains("--tf-calibrate")) return RunInsteadOfExport(() => TfCalibrate(rvtPath));
        if (blockScanIds != null) return RunInsteadOfExport(() => BlockScan(rvtPath, blockScanIds));
        if (hexSearch != null) return RunInsteadOfExport(() => HexSearch(rvtPath, hexSearch));
        if (recDumpIds != null) return RunInsteadOfExport(() => RecDump(rvtPath, recDumpIds));
        if (episodeCheckIds != null) return RunInsteadOfExport(() => EpisodeCheck(rvtPath, episodeCheckIds));
        if (testDecodersFile != null) return RunInsteadOfExport(() => TestDecoders(testDecodersFile));
        if (dumpChunksDir != null) return RunInsteadOfExport(() => DumpChunks(rvtPath, dumpChunksDir));
        if (args.Contains("--name-scan")) return RunInsteadOfExport(() => NameScan(rvtPath));
        if (args.Contains("--typemap")) return RunInsteadOfExport(() => TypeMap(rvtPath));
        if (args.Contains("--block-map")) return RunInsteadOfExport(() => BlockMap(rvtPath));
        if (blockDumpArg != null) return RunInsteadOfExport(() => BlockDump(rvtPath, blockDumpArg));
        if (args.Contains("--decode-blocks")) return RunInsteadOfExport(() => DecodeBlocks(rvtPath));
        if (args.Contains("--decode-catc")) return RunInsteadOfExport(() => DecodeCatc(rvtPath));
        if (searchStream != null) return RunInsteadOfExport(() => SearchGlobal(rvtPath, searchStream));
        if (searchStr != null) return RunInsteadOfExport(() => FindStr(rvtPath, searchStr));
        if (inspectIds != null) return RunInsteadOfExport(() => Inspect(rvtPath, externalDumpPath, externalDumpClassPrefix, inspectIds));
        if (diagDumpIds != null) return RunInsteadOfExport(() => DiagDumpIds(rvtPath, diagDumpIds));
        if (apiDemo) return RunInsteadOfExport(() => ApiDemo(rvtPath));
        if (dumpStorageName != null && dumpStorageDir != null)
            return RunInsteadOfExport(() => DumpStorage(rvtPath, dumpStorageName, dumpStorageDir));
        if (sketchOwnerDumpPath != null) return RunInsteadOfExport(() => SketchOwnerDump(rvtPath, sketchOwnerDumpPath));
        if (inspectBatchIdsFile != null && inspectBatchOutPath != null)
            return RunInsteadOfExport(() => InspectBatch(rvtPath, inspectBatchIdsFile, inspectBatchOutPath));
        if (listCategoryOutPath != null) return RunInsteadOfExport(() => ListCategory(rvtPath, listCategoryId, listCategoryOutPath));

        // A solids-only compact run stops before writing the full JSON dump.
        if (jsonIndent && compactJsonPath != null && args.Contains("--dev-solids-only") && ValueOf(args, "--dev-solids") != null)
            return JsonIndentUsageError();

        return Export(new ExportArguments(args, rvtPath, ifcPath, glbPath, csvPath, compactJsonPath, fullJsonPath, scenePath,
            externalDumpPath, externalDumpClassPrefix, resolvedIfcConfiguration.Profile,
            jsonClassPrefix, jsonIndent, mergedIfcConfiguration, cliIfcOptions.SaveConfigPath), configureReader);
    }

    /// <summary>The value after the last occurrence of <paramref name="option"/>, null when the option is absent or ends the arguments.</summary>
    private static string? ValueOf(string[] args, string option)
    {
        string? value = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == option) value = args[i + 1];
        return value;
    }

    // How many arguments after args[i] are its values. A value may itself resemble an option (for example a diagnostic
    // search string), so values are consumed before the class prefix and the indentation switch are recognized.
    private static int ValueCount(string[] args, int i)
    {
        if (args[i] == "--compact-json")
            return i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? 1 : 0;
        if (OneValueOptions.Contains(args[i])) return 1;
        return TwoValueOptions.Contains(args[i]) ? 2 : 0;
    }

    // True when the switch stands where an option is read, not as the value of another option.
    private static bool HasSwitch(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i += 1 + ValueCount(args, i))
            if (args[i] == name) return true;
        return false;
    }

    private static int JsonIndentUsageError()
    {
        Console.Error.WriteLine("--json-indent requires full JSON output (--json-full or --full-json).");
        return RvtExitCodes.Usage;
    }

    /// <summary>The first argument that starts with "--" and is neither a known option nor the value of one; null when there is none.</summary>
    private static string? FindUnknownOption(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--compact-json")
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    i += 1;
                continue;
            }
            if (OneValueOptions.Contains(arg))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    i += 1;
                continue;
            }
            if (TwoValueOptions.Contains(arg))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) i += 1;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) i += 1;
                continue;
            }
            // The --json-class-prefix=<text> form carries its value in the same argument.
            if (arg.StartsWith(RvtIO.Cli.JsonClassPrefixOption.Name + "=", StringComparison.Ordinal)) continue;
            if (arg.StartsWith("--", StringComparison.Ordinal) && !SwitchOptions.Contains(arg)) return arg;
        }
        return null;
    }
}
