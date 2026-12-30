using System.Text.Json;
using System.Text.Json.Serialization;
using RvtIO.Internal;
using RvtIO;
using RvtIO.Compact;
using RvtIO.Csv;
using RvtIO.BuiltIns;
using RvtIO.Ifc;
using RvtIO.Gltf;
using RvtIO.Model;
using RvtIO.Parsing;

internal static partial class Program
{
    /// <summary>The values of the command line that decide the export.</summary>
    private sealed record ExportArguments(string[] Args, string RvtPath, string? IfcPath, string? GlbPath, string? CsvPath, string? CompactJsonPath, string? FullJsonPath, string? ScenePath,
        string? ExternalDumpPath, string? ExternalDumpClassPrefix,
        IfcProfile Profile, string JsonClassPrefix,
        IfcExportConfiguration MergedIfcConfiguration, string? SaveIfcConfigPath);

    private sealed record ExportInput(RevitFileInfo Geometry, RevitFileInfo Json, JsonReadFacts GeometryNames,
        JsonReadFacts JsonFacts, ParsingState? QuantityState, IReadOnlyCollection<uint> TableRows);

    private static ExportInput ReadExportInput(string path, RvtReaderOptions options, bool compact, bool dumpSolids, bool debugNative)
    {
        JsonReadFacts? scratchNames = null;
        uint[]? scratchRows = null;
        var reader = new RvtFileReader(options)
        {
            ReleaseExportPartitions = compact && !debugNative && !dumpSolids,
            CaptureScratchExportFacts = options.CreatePartitionScratch is null ? null : state =>
            {
                scratchNames = new JsonReadFacts(state, withValues: false);
                scratchRows = state.ElemTable.Keys.ToArray();
            },
        };
        var model = reader.Read(path);
        if (scratchNames is not null && scratchRows is not null)
            return new(model, model, scratchNames, scratchNames, null, scratchRows);
        var state = reader.LastParsingState ?? throw new InvalidOperationException("The reader kept no parsing state.");
        var json = reader.WideModel ?? model;
        var names = new JsonReadFacts(state, compact && reader.WideState == null, debugNative && reader.WideState == null);
        // The quantity pass may still need raw geometry. All other consumers read the model and named maps only.
        var quantities = compact && (json.GeometryUndecoded || dumpSolids) && (state.R22View || !model.GeometryUndecoded)
            ? state : null;
        return new(model, json, names, reader.WideState is { } wide ? new JsonReadFacts(wide, compact, debugNative) : names, quantities, state.ElemTable.Keys);
    }

    // The caller owns the archive until the exporter has finished reading geometry and parameters from it.
    internal static int RunIfcWithScratch(string[] args, Func<Stream> createPartitions, Stream archive, IProgress<RvtReadProgress> progress)
        => RunSourceIfcExport(args, progress, options =>
        {
            var storage = new PartitionChunks.Backing(archive);
            options.CreatePartitionScratch = createPartitions;
            options.ArchiveExportGeometry = new GeometryFaceStore(storage).ArchiveForExport;
            options.ArchiveSceneParameters = new ElementParameterArchive(storage).Archive;
        });

    internal static int RunIfcFromSource(string[] args, IProgress<RvtReadProgress> progress) =>
        RunSourceIfcExport(args, progress, configureScratch: null);

    private static int RunSourceIfcExport(string[] args, IProgress<RvtReadProgress> progress, Action<RvtReaderOptions>? configureScratch)
    {
        if (args is not [_, _] and not [_, _, "--ifc-revit-parameters"] ||
            !Path.GetExtension(args[1]).Equals(".ifc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a Revit input and an IFC destination.", nameof(args));
        return Run(args, options =>
        {
            options.R22Layout = false;
            options.ReadSourceSceneGeometry = true;
            // Like the scene, the IFC takes only the elements of the project. The content of the loaded families' documents and the
            // records no longer in the document are most of the records of a large file; the IFC does not read them.
            options.ProjectElementsOnly = true;
            options.Progress = progress;
            configureScratch?.Invoke(options);
        });
    }

    // The export: reads the file and writes the requested formats (IFC, GLB, element CSV, scene JSON, compact JSON, full JSON).
    private static int Export(ExportArguments arguments, Action<RvtReaderOptions>? configureReader)
    {
        var (args, rvtPath, ifcPath, glbPath, csvPath, compactJsonPath, fullJsonPath, scenePath, externalDumpPath, externalDumpClassPrefix, profile, jsonClassPrefix, mergedIfcConfig, saveIfcConfigPath) = arguments;
        WarnIfRevitLocalization(args);

        var exportOutputs = new List<(string Option, string Path)>();
        if (ifcPath != null) exportOutputs.Add(("--ifc", ifcPath));
        if (glbPath != null) exportOutputs.Add(("--glb", glbPath));
        if (csvPath != null) exportOutputs.Add(("--csv", csvPath));
        if (compactJsonPath != null) exportOutputs.Add(("--compact-json", compactJsonPath));
        if (fullJsonPath != null) exportOutputs.Add(("--full-json", fullJsonPath));
        if (scenePath != null) exportOutputs.Add(("--scene", scenePath));

        foreach (var (opt, outPath) in exportOutputs)
        {
            if (string.IsNullOrWhiteSpace(outPath))
            {
                Console.Error.WriteLine($"{opt} requires a non-empty path.");
                return 1;
            }
            if (FileIdentity.SameFile(outPath, rvtPath))
            {
                Console.Error.WriteLine($"An export destination must not name the input file: '{outPath}'. Nothing was read or written.");
                return 1;
            }
        }

        for (int i = 0; i < exportOutputs.Count; i++)
        {
            for (int j = i + 1; j < exportOutputs.Count; j++)
            {
                if (FileIdentity.SameFile(exportOutputs[i].Path, exportOutputs[j].Path))
                {
                    Console.Error.WriteLine($"Export destinations must not name the same file: '{exportOutputs[i].Path}'. Nothing was read or written.");
                    return 1;
                }
            }
        }

        bool needIfcLayout = ifcPath != null || scenePath != null || glbPath != null || csvPath != null;
        bool multiJson = compactJsonPath != null && fullJsonPath != null;
        bool needR22 = needIfcLayout || multiJson;
        bool hasJsonOutput = compactJsonPath != null || fullJsonPath != null;
        bool explicitR22 = args.Contains("--r22-layout");
        bool noR22 = args.Contains("--no-r22-layout");
        var options = new RvtReaderOptions
        {
            DiagnosticOutput = Console.Error,
            ExternalDumpPath = externalDumpPath,
            ExternalDumpClassPrefix = externalDumpClassPrefix,
            SystemFamilyNameLocale = profile == RvtIO.Ifc.IfcProfile.Current ? "ENU" : null,
            SeparateFacesWithDistinctOpenings = profile == RvtIO.Ifc.IfcProfile.Current,
            // CSV uses the same element layout as GLB; --no-r22-layout keeps the 64-bit schema path alone.
            R22Layout = (needR22 && !noR22) || explicitR22,
            ReadSceneHostQuantities = scenePath != null,
            PreserveWideLayout = (needIfcLayout || multiJson) && hasJsonOutput && !explicitR22 && !noR22,
            ResolveCurrentCopies = RvtIO.Cli.CurrentCopiesOption.Resolve(args),
        };
        configureReader?.Invoke(options);

        // --report <json>: the machine-readable report of the run; --allow-partial: export a read that a reader limit cut (exit 0 instead of 3);
        // --strict: fail when a read is partial even without hitting a limit (exit 6 instead of 0);
        // --raise-limits: raise the limits that cut a damaged stream while it is recovered (very large models)
        bool allowPartial = args.Contains("--allow-partial");
        bool strict = args.Contains("--strict");
        bool raiseLimits = args.Contains("--raise-limits");
        if (allowPartial && strict)
        {
            Console.Error.WriteLine("--allow-partial and --strict exclude each other.");
            return RvtExitCodes.Usage;
        }
        string? reportPath = ValueOf(args, "--report");
        if (args.Contains("--report") && (reportPath is null or "" || reportPath.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("--report requires one value: the path of the JSON report.");
            return 1;
        }
        if (reportPath != null && (FileIdentity.SameFile(reportPath, rvtPath)
            || exportOutputs.Any(outPath => FileIdentity.SameFile(reportPath, outPath.Path))
            || (externalDumpPath != null && FileIdentity.SameFile(reportPath, externalDumpPath))
            || RvtIO.Cli.ReportPathOption.OutputPaths(args, rvtPath, exportOutputs.FirstOrDefault().Path, externalDumpPath).Any(path => FileIdentity.SameFile(reportPath, path))))
        {
            Console.Error.WriteLine("--report must not name the input file or an output of the run; nothing was read or written.");
            return 1;
        }
        var readDiagnostics = new RvtReadDiagnostics();
        options.RaiseLimits = raiseLimits;
        options.Diagnostics = readDiagnostics;
        string inputName = Path.GetFileName(rvtPath);
        long inputBytes = File.Exists(rvtPath) ? new FileInfo(rvtPath).Length : 0;

        var swRead = System.Diagnostics.Stopwatch.StartNew();
        ExportInput input;
        try { input = ReadExportInput(rvtPath, options, compactJsonPath != null, args.SkipLast(1).Contains("--dev-solids"), args.Contains("--dev-native")); }
        catch (RvtInputException ex)
        {
            return EndRun(reportPath, ExportReport.Failed(inputName, inputBytes, ex.Kind, ex.Message, RvtExitCodes.InputError, readDiagnostics, raiseLimits, allowPartial, null, strict),
                $"error: {ex.Message} Nothing was exported (exit code {RvtExitCodes.InputError}).");
        }
        catch (RvtLimitException ex)
        {
            readDiagnostics.LimitHits.Add(ex.Hit);
            return EndRun(reportPath, ExportReport.Failed(inputName, inputBytes, "limit-exceeded", ex.Message, RvtExitCodes.LimitExceeded, readDiagnostics, raiseLimits, allowPartial, null, strict),
                $"error ({ex.Hit.Limit}): {ex.Message}. The limit cannot be raised. Nothing was exported (exit code {RvtExitCodes.LimitExceeded}).");
        }
        // The container is readable, so this is a decoder failure on damaged or unsupported content: one line on the console, the stack trace in the report.
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string message = $"The content of '{inputName}' could not be decoded: {ex.GetType().Name}: {ex.Message}";
            return EndRun(reportPath, ExportReport.Failed(inputName, inputBytes, "decode-failure", message, RvtExitCodes.DecodeError, readDiagnostics, raiseLimits, allowPartial, ex.ToString(), strict),
                $"error: {message}. Nothing was exported (exit code {RvtExitCodes.DecodeError}). The report (--report) holds the stack trace.");
        }
        Console.Error.WriteLine($"Timing: read {swRead.Elapsed.TotalSeconds:F1}s");
        var report = ExportReport.ForRead(inputName, inputBytes, readDiagnostics, raiseLimits, allowPartial,
            input.TableRows, input.Geometry, strict);
        foreach (var hit in readDiagnostics.LimitHits)
            Console.Error.WriteLine($"warning: stream {hit.Stream} was cut by the reader limit {hit.Limit} ({hit.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}): {hit.Detail}");
        if (report.ExitCode == RvtExitCodes.LimitExceeded)
            return EndRun(reportPath, report,
                $"error: a stream exceeded a reader limit and the read was cut. Nothing was exported (exit code {report.ExitCode}). "
                + (raiseLimits ? "The limits are already raised; use --allow-partial to export what was read."
                    : "Use --raise-limits to raise the limits, or --allow-partial to export what was read."));
        if (report.ExitCode == RvtExitCodes.PartialRead)
        {
            string reasons = report.Issues.Count > 0
                ? string.Join("; ", report.Issues.Select(issue => $"{issue.Stream}: {issue.Detail}"))
                : "partial stream decode";
            return EndRun(reportPath, report,
                $"error: the read of '{inputName}' was partial ({reasons}). Nothing was exported (exit code {report.ExitCode}). Omit --strict to export what was read.");
        }

        // The GLB and CSV exporters create the folder of their output; the other outputs get theirs here, once the read has succeeded.
        foreach (var (_, outPath) in exportOutputs) CreateParentDirectory(outPath);

        var jsonModel = input.Json;
        var jsonState = input.JsonFacts;
        var ifcModel = input.Geometry;
        GlbExportResult? glbResult = null;
        var sceneDocument = scenePath != null || glbPath != null || csvPath != null
            ? RvtDocument.ForSceneExport(ifcModel) : null;

        if (scenePath != null || glbPath != null)
        {
            var doc = sceneDocument!;
            var sharedMeshes = RvtIO.Meshes.ElementMeshes.Extract(doc);
            if (scenePath != null)
            {
                var swScene = System.Diagnostics.Stopwatch.StartNew();
                var sceneResult = RvtIO.Scene.RvtSceneReader.Read(doc, sharedMeshes, new RvtIO.Scene.RvtSceneOptions
                {
                    ModelKey = Path.GetFileName(rvtPath)
                });
                foreach (var diag in sceneResult.Diagnostics)
                    Console.Error.WriteLine($"{diag.Severity} {diag.Code}: {diag.Message}");
                IOScene.SceneJson.Save(sceneResult.Document, scenePath);
                Console.Error.WriteLine($"Timing: scene {swScene.Elapsed.TotalSeconds:F1}s");
                Console.Error.WriteLine($"Scene written to {scenePath}");
            }
            if (glbPath != null)
            {
                var swGlb = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    glbResult = GlbExporter.Export(doc, sharedMeshes, glbPath, new GlbExportOptions
                    {
                        DiagnosticOutput = Console.Error,
                        CollectExportReport = reportPath != null,
                    });
                }
                catch (GlbExporter.FamilyGeometryUnavailableException ex)
                {
                    report.Status = "failed";
                    report.ExitCode = RvtExitCodes.DecodeError;
                    report.Error = new ExportReport.ReportError { Kind = "glb-family-geometry-unavailable", Message = ex.Message };
                    return EndRun(reportPath, report, $"error: {ex.Message}");
                }
                Console.Error.WriteLine($"Timing: glb {swGlb.Elapsed.TotalSeconds:F1}s");
                Console.Error.WriteLine($"GLB written to {glbPath} ({glbResult.ElementCount} elements, {glbResult.MeshCount} meshes)");
            }
        }

        if (csvPath != null)
        {
            var swCsv = System.Diagnostics.Stopwatch.StartNew();
            int count = ElementCsvExporter.Export(sceneDocument!, csvPath);
            Console.Error.WriteLine($"Timing: csv {swCsv.Elapsed.TotalSeconds:F1}s");
            Console.Error.WriteLine($"CSV written to {csvPath} ({count} elements)");
        }

        if (ifcPath != null)
        {
            // Without the option the current profile exports the rooms of the last project phase that exists as a phase element (the
            // exporter resolves it); the legacy profile target exports every room. "all" keeps every room, "last" and an ID are explicit.
            var phases = mergedIfcConfig.Phases;
            bool lastRoomPhase = phases.RoomScope == IfcRoomPhaseScope.LastPhase;
            int? roomPhase = lastRoomPhase ? ifcModel.SerializedDefaultExportPhaseId : phases.RoomPhaseId;
            if (ifcModel.SerializedProjectPhaseIds is { } authoredPhases)
                Console.Error.WriteLine($"Project phases (authored order): {string.Join(",", authoredPhases)}");
            if ((lastRoomPhase || roomPhase.HasValue)
                && (roomPhase is not int roomId || ifcModel.SerializedProjectPhaseIds?.Contains(roomId) != true))
            {
                Console.Error.WriteLine("Room export phase cannot be resolved from the validated project phase order.");
                return 1;
            }

            bool lastExportPhase = phases.Scope == IfcPhaseScope.LastPhase;
            int? exportPhase = lastExportPhase ? ifcModel.SerializedDefaultExportPhaseId : phases.PhaseId;
            if ((lastExportPhase || exportPhase.HasValue)
                && (exportPhase is not int phaseId || ifcModel.SerializedProjectPhaseIds?.Contains(phaseId) != true))
            {
                Console.Error.WriteLine("Export phase cannot be resolved from the validated project phase order.");
                return 1;
            }
            if (exportPhase != null) Console.Error.WriteLine($"IFC export phase: {exportPhase}");
            if (roomPhase != null) Console.Error.WriteLine($"IFC room export phase: {roomPhase}");
            // A 64-bit-id file has no scanned fallback names: the exporter reads the validated ones, as the JSON dump does.
            if (ifcModel.GeometryUndecoded)
                RvtIO.Export.ValidatedElementNames.Apply(ifcModel, input.GeometryNames);

            // Pin the validated phase for this export and keep "last" in the reusable setup.
            var runtimeConfig = mergedIfcConfig with
            {
                Phases = phases with
                {
                    Scope = lastExportPhase ? IfcPhaseScope.SpecificPhase : phases.Scope,
                    PhaseId = exportPhase,
                    RoomScope = lastRoomPhase ? IfcRoomPhaseScope.SpecificPhase : phases.RoomScope,
                    RoomPhaseId = roomPhase,
                },
            };
            var skipLog = new SkipLog();
            var exporter = new IfcExporter(runtimeConfig, Console.Error) { SkipLog = skipLog };
            var swExport = System.Diagnostics.Stopwatch.StartNew();
            exporter.Export(ifcModel, ifcPath);
            Console.Error.WriteLine($"Timing: export {swExport.Elapsed.TotalSeconds:F1}s");
            Console.Error.WriteLine($"IFC written to {ifcPath}");
            report.SetExport("ifc", exporter.ExportedProducts, skipLog, exporter.ExportedElementQualities);
            if (saveIfcConfigPath != null && !RvtIO.Cli.IfcConfigurationOptions.SaveConfiguration(saveIfcConfigPath, mergedIfcConfig))
                return RvtExitCodes.Usage;
        }

        if (compactJsonPath != null)
        {
            // The compact export reads Element.Name only where it is validated (the IFC branch above keeps the fallback names).
            var names = new CompactElementNames(jsonModel, jsonState);
            names.ApplyValidatedNames(jsonModel, jsonState);
            var compactIdentity = new CompactIdentity(CompactUniverse.Enumerate(jsonModel));
            // --dev-candidates <tsv>: measurement run without the value gate; writes (id, parameter, stored text, derived text, class) of every
            // listed parameter for the value gate. --dev-trace <tsv>: writes (id, class, parameter, reason) of every listed parameter
            // (reason empty: written) and of every element whose list is unknown (parameter 0). --dev-facts <tsv>: writes the facts that decide
            // the phase parameters of every element and, in further columns, the facts named by --dev-fact-names (comma separated).
            string? candidatesPath = null, tracePath = null, factsPath = null, solidsPath = null, userParamsPath = null, collisionsPath = null;
            string[] factNames = [];
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--dev-candidates") candidatesPath = args[i + 1];
                if (args[i] == "--dev-trace") tracePath = args[i + 1];
                if (args[i] == "--dev-facts") factsPath = args[i + 1];
                if (args[i] == "--dev-user-params") userParamsPath = args[i + 1];
                if (args[i] == "--dev-collisions") collisionsPath = args[i + 1];
                if (args[i] == "--dev-fact-names") factNames = args[i + 1].Split(',');
                if (args[i] == "--dev-solids") solidsPath = args[i + 1];
            }
            // Wide JSON properties use the file's schema even when another output needs the Revit 2022 layout.
            var compactGate = RvtIO.Compact.CompactValueGate.ForLayout(jsonModel.GeometryUndecoded);
            CompactSolidQuantities? compactQuantities = null;
            if (jsonModel.GeometryUndecoded)
            {
                compactQuantities = CompactSolidQuantities.Read(rvtPath, options, compactGate.HasSolidRules);
            }
            else if (solidsPath != null && input.QuantityState is { } quantityState)
            {
                compactQuantities = CompactSolidQuantities.From(ifcModel, quantityState, compactGate.HasSolidRules);
            }
            // --dev-solids <tsv>: measurement dump of the solid quantities of decoded elements;
            // --dev-solids-only stops after it
            if (solidsPath != null)
            {
                var measured = compactQuantities ?? CompactSolidQuantities.Read(rvtPath, options, null);
                using var solidsWriter = new StreamWriter(solidsPath, false, new System.Text.UTF8Encoding(false));
                RvtIO.Compact.CompactSolidFacts.Dump(measured, jsonModel.SerializedFormatSettings, solidsWriter);
                if (args.Contains("--dev-solids-only")) return 0;
            }
            // A project (.rvt) is a document without an owner family; an .rfa is not decided.
            var compactSource = CompactPropertySources.Create(jsonModel, jsonState,
                rvtPath.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) ? true : null,
                gated: candidatesPath == null, identity: compactIdentity, quantities: compactQuantities, names: names);
            using var candidatesWriter = candidatesPath == null ? null : new StreamWriter(candidatesPath, false, new System.Text.UTF8Encoding(false));
            using var traceWriter = tracePath == null ? null : new StreamWriter(tracePath, false, new System.Text.UTF8Encoding(false));
            using var factsWriter = factsPath == null ? null : new StreamWriter(factsPath, false, new System.Text.UTF8Encoding(false));
            static string TsvText(string? text) => text == null ? "\\N"
                : text.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r");
            candidatesWriter?.Write("id\tpid\tstored\tderived\tcls\n");
            if (candidatesWriter != null)
                compactSource.Builtin.Candidates = (element, id, stored, derived) => candidatesWriter.Write(
                    $"{element.Id}\t{id}\t{TsvText(stored)}\t{TsvText(derived)}\t{RvtIO.Compact.ElementListFacts.RecordClassName(element)}\n");
            traceWriter?.Write("id\tcls\tpid\treason\n");
            if (traceWriter != null)
                compactSource.Builtin.Trace = (element, id, reason) => traceWriter.Write(
                    $"{element.Id}\t{RvtIO.Compact.ElementListFacts.RecordClassName(element)}\t{id}\t{reason}\n");
            factsWriter?.Write("id\tcls\theader\tfamId\tunplaced\townerView\tcreatedPhase\ttypeBodyCategory\theaderDesignOption\tstoredIds\tfields\tcells\t" + string.Join("\t", factNames) + "\n");
            if (factsWriter != null)
                compactSource.Builtin.FactsTrace = (element, facts) => factsWriter.Write(
                    $"{element.Id}\t{RvtIO.Compact.ElementListFacts.RecordClassName(element)}\t{facts.Get("headerCategory")}\t{facts.Get("famId")}\t{facts.Get("unplacedOwnerId")}\t{facts.Get("ownerViewId")}\t{facts.Get("createdPhaseId")}\t{facts.Get("typeBodyCategory")}\t{element.NativeHeaderDesignOptionId}\t{(facts.StoredBuiltinIds is { } storedIds ? string.Join(",", storedIds.Where(id => id < 0)) : "?")}\t{(element.NativeListFields is { } listFields ? string.Join(";", listFields.Select(pair => pair.Key + "=" + pair.Value + (pair.Key.Contains(":m_p") || pair.Key.Contains(":m_o") || pair.Key.EndsWith(":m_data", StringComparison.Ordinal) ? "{" + (RvtIO.Parsing.TfBlockDeserializer.Schemas.TryGetValue(pair.Value, out var pointee) ? pointee.Name : "") + "}" : ""))) : "")}\t{(element.NativeCellListTag == 0 ? "-" : element.NativeCellClasses is { } cellClasses ? string.Join(",", cellClasses.Select(cell => RvtIO.Parsing.TfBlockDeserializer.Schemas.TryGetValue(cell, out var cellSchema) ? cellSchema.Name : "#" + cell)) : "?")}\t{string.Join("\t", factNames.Select(name => facts.Get(name)))}\n");
            // --dev-collisions <tsv>: writes (id, class, group, label, earlier value, user parameter value) of every user parameter that shares
            // its (group, label) with an earlier entry of the list
            using var collisionsWriter = collisionsPath == null ? null : new StreamWriter(collisionsPath, false, new System.Text.UTF8Encoding(false));
            collisionsWriter?.Write("id\tcls\tgroup\tlabel\tfirst\tuser\n");
            if (collisionsWriter != null)
                compactSource.Collision = (element, first, user) => collisionsWriter.Write(
                    $"{element.Id}\t{RvtIO.Compact.ElementListFacts.RecordClassName(element)}\t{TsvText(first.Group)}\t{TsvText(first.Label)}\t{TsvText(first.Value)}\t{TsvText(user.Value)}\n");
            // --dev-user-params <tsv>: the parameter definitions of the file (family, shared, project parameters) and their group
            if (userParamsPath != null && jsonModel.UserParameters is { } userCatalog)
                File.WriteAllLines(userParamsPath,
                    new[] { "id\telemClass\tdefClass\tcaption\tgroupId\tgroupTypeId\ttypeId\tspec\tinstance\tbindings(category + i|t)" }.Concat(
                        userCatalog.Definitions.Values.OrderBy(d => d.Id).Select(d =>
                            $"{d.Id}\t{d.ElementClass}\t{d.DefinitionClass}\t{TsvText(d.Caption)}\t{d.GroupId}\t{d.GroupTypeId}\t{d.TypeId}\t{d.SpecTypeId}\t{d.Instance}\t{string.Join(",", userCatalog.BindingsOf(d.Id).Select(b => b.CategoryId + (b.Instance ? "i" : "t")))}")),
                    new System.Text.UTF8Encoding(false));
            // --dev-native <ids>: diagnostic dump of the native record (fields, parameter stores) the reader holds for the listed elements
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] != "--dev-native") continue;
                foreach (uint nativeId in args[i + 1].Split(',').Select(uint.Parse))
                {
                    if (jsonState is not { } nativeState || !nativeState.NativeParams.TryGetValue(nativeId, out var native)) { Console.Error.WriteLine($"native {nativeId}: none"); continue; }
                    Console.Error.WriteLine($"native {nativeId}: storesComplete={native.RootParameterStoresComplete} tail={native.TailWalkComplete}");
                    foreach (var (key, value) in native.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal)) Console.Error.WriteLine($"  f {key} = {value}");
                    foreach (var (key, value) in native.StringFields.OrderBy(pair => pair.Key, StringComparer.Ordinal)) Console.Error.WriteLine($"  s {key} = {value}");
                    foreach (var (pid, value) in native.Doubles) Console.Error.WriteLine($"  D {pid} = {value}");
                    foreach (var (pid, value) in native.Ints) Console.Error.WriteLine($"  I {pid} = {value}");
                    foreach (var (pid, value) in native.Strings) Console.Error.WriteLine($"  S {pid} = {value}");
                    foreach (var (pid, value) in native.ElementIds) Console.Error.WriteLine($"  E {pid} = {value}");
                }
            }
            CompactJsonExporter.Export(jsonModel, compactJsonPath, compactSource, Console.Error, compactIdentity,
                new CompactJsonExportOptions { JsonClassNamePrefix = jsonClassPrefix });
            compactSource.Builtin.WriteReport(Console.Error);
            if (reportPath != null && ifcPath == null)
                report.SetJsonExport(jsonModel, full: false);
        }

        if (fullJsonPath != null)
        {
            var jsonOpts = new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Converters = { new JsonStringEnumConverter() },
            };
        #if !NET9_0_OR_GREATER
            jsonOpts.Converters.Add(new RvtIO.Cli.ShortestDoubleConverter());
        #endif

            // "Name" is the Revit API element name: keep the validated names and omit the rest (null is not written).
            // Element.Name is a fallback value that scanned strings can fill with another element's name; the IFC branch above
            // keeps reading it, so only the JSON branch replaces it.
            int validatedNames = RvtIO.Export.ValidatedElementNames.Apply(jsonModel, jsonState);
            Console.Error.WriteLine($"JSON names: {validatedNames} of {jsonModel.Elements.Count} elements have a validated name");

            // De-duplicate parameter definitions into a shared table so each element parameter only stores its value (keyed by id).
            jsonModel.BuildParameterDefinitionTable();
            jsonOpts.Converters.Add(new ParameterListConverter(jsonModel.ParameterDefinitions!.Keys, jsonOpts.Encoder));

            // Stream directly to the file (avoids building one ~GB string in memory, which runs out of memory on large files).
            using (var fs = File.Create(fullJsonPath))
                FullJsonOutput.Write(fs, jsonModel, jsonOpts);
            Console.Error.WriteLine($"JSON written to {fullJsonPath} ({jsonModel.Elements.Count} elements, " +
                $"{jsonModel.ParameterDefinitions?.Count ?? 0} param defs)");
            if (reportPath != null && ifcPath == null && compactJsonPath == null)
                report.SetJsonExport(jsonModel, full: true);
        }
        if (glbResult != null && reportPath != null)
            report.SetGlbExport(glbResult);
        return EndRun(reportPath, report, null);
    }

    // Ends a run: writes the report when asked (a failed write is a usage-level error), prints the message, returns the exit code of the report.
    private static int EndRun(string? reportPath, ExportReport report, string? message)
    {
        if (message != null) Console.Error.WriteLine(message);
        if (reportPath == null) return report.ExitCode;
        // Written beside the target and moved over it: a hard link to the input or to the export output keeps its content.
        string temporary = reportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CreateParentDirectory(reportPath);
            File.WriteAllText(temporary, report.ToJson(), new System.Text.UTF8Encoding(false));
            File.Move(temporary, reportPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            Console.Error.WriteLine($"error: the report cannot be written to '{reportPath}': {ex.Message}");
            return report.ExitCode != RvtExitCodes.Success ? report.ExitCode : RvtExitCodes.Usage;
        }
        Console.Error.WriteLine($"Report written to {reportPath}");
        return report.ExitCode;
    }

    private static void CreateParentDirectory(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
    }

    // --revit-localization <dir> is a deprecated no-op: the system family names are built in.
    private static void WarnIfRevitLocalization(string[] arguments)
    {
        if (Array.IndexOf(arguments, "--revit-localization") >= 0)
            Console.Error.WriteLine("warning: --revit-localization is ignored: texts are built in");
    }
}
