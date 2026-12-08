using OpenMcdf;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>
/// Writes a downgraded copy using the target class table. Tagged objects in the
/// partition and global streams are rewritten against that table even when the
/// element identifier width is unchanged, so the copy can be downgraded again.
/// </summary>
internal static class DowngradeWriter
{
    internal static Func<DowngradePayloadCache?>? CreatePayloadCache { get; set; }
    internal static Action<DowngradePayloadCache>? PayloadCacheCompleted { get; set; }
    internal static DowngradeRecordBatch.IQueue? RecordQueue { get; set; }

    internal sealed record DowngradeWriteResult(
        string OutputPath,
        int SourceRelease,
        int TargetRelease,
        int EditedClasses,
        int ReplacedStreams,
        IReadOnlyDictionary<string, int>? OmittedProjectElements,
        IReadOnlyList<ulong> OmittedRecordOwners,
        IReadOnlyList<DowngradeAnalytics.Element>? OmittedAnalyticalData,
        IReadOnlyList<LegacyAnalyticalMembers.Restored>? RestoredAnalyticalMembers,
        IReadOnlyList<long>? RestoredPointSupports,
        IReadOnlyList<LegacyAnalyticalMembers.Restored>? RestoredAnalyticalPanels,
        IReadOnlyList<LegacyAnalyticalMembers.RestoredOpening>? RestoredAnalyticalOpenings,
        IReadOnlyList<long>? RestoredLineSupports,
        IReadOnlyList<LegacyAnalyticalMembers.RestoredNode>? RestoredAttachedNodes,
        int? ArchivedEnergyAnalysisRecords,
        IReadOnlyList<long>? RestoredLineLoads);

    internal static DowngradeWriteResult Write(
        string sourcePath, string profilePath, string outputPath, GuidRule rule, bool includeOmittedAnalytics = false,
        bool restoreLegacyAnalytics = false, bool allowLoss = false, Action<DowngradeWriteResult>? beforePublish = null)
    {
        using var chainBuffer = new MemoryStream();
        return Write(sourcePath, profilePath, outputPath, DowngradePlanner.Plan(sourcePath, profilePath, rule, chainBuffer: chainBuffer),
            includeOmittedAnalytics, restoreLegacyAnalytics, allowLoss, beforePublish, chainBuffer);
    }

    internal static DowngradeWriteResult Write(
        string sourcePath, string profilePath, string outputPath, DowngradePlanner.Result planResult,
        bool includeOmittedAnalytics = false, bool restoreLegacyAnalytics = false, bool allowLoss = false,
        Action<DowngradeWriteResult>? beforePublish = null, MemoryStream? chainBuffer = null,
        Action<DowngradePlanner.Result>? afterCensus = null)
    {
        if (restoreLegacyAnalytics && (planResult.SourceRelease < 2023 || planResult.TargetRelease != 2022))
            throw new DowngradeRefusedException("unsupported-analytical-restore",
                "Legacy analytical restoration requires a Revit 2023 or newer source and its historical Revit 2022 project as the target profile.");
        int sourceWidth = SchemaRelease.IdWidth(planResult.SourceRelease)!.Value;
        int targetWidth = SchemaRelease.IdWidth(planResult.TargetRelease)!.Value;
        using var ownedChainBuffer = chainBuffer is null ? new MemoryStream() : null;
        return Transcode(sourcePath, profilePath, outputPath, planResult, sourceWidth, targetWidth, chainBuffer ?? ownedChainBuffer!,
            includeOmittedAnalytics, restoreLegacyAnalytics, allowLoss, beforePublish, afterCensus);
    }

    private static DowngradeWriteResult Transcode(
        string sourcePath, string profilePath, string outputPath, DowngradePlanner.Result planResult,
        int sourceWidth, int targetWidth, MemoryStream chainBuffer,
        bool includeOmittedAnalytics, bool restoreLegacyAnalytics, bool allowLoss,
        Action<DowngradeWriteResult>? beforePublish, Action<DowngradePlanner.Result>? afterCensus)
    {
        var plan = planResult.Plan;
        SchemaDocument sourceDoc, profileDoc;
        byte[] sourceSchemaBytes, profileStored, profileSchemaBytes;
        byte[] sourceBfi;
        byte[]? sourceContents;
        bool isProject;
        List<(string Path, Func<Stream> Open)> sourcePartitions = [];
        List<(string Name, byte[] Stored)> sourceGlobalStreams = [];
        byte[]? sourceElemTableStored = null;
        byte[]? sourceHistoryStored = null;
        byte[] sourceBfiProfile;
        byte[]? profileContents, profileLatest = null;
        using var sourceRoot = RootStorage.OpenRead(sourcePath);
        {
            sourceSchemaBytes = PagedGzipStream.Read(sourceRoot, "Formats", "Latest")
                ?? throw new RvtInputException("truncated-or-damaged", $"The class table (Formats/Latest) of the source file '{Path.GetFileName(sourcePath)}' is missing or cannot be read.");
            sourceDoc = TfSchemaReader.TryParse(sourceSchemaBytes)
                ?? throw new RvtInputException("truncated-or-damaged", $"The class table (Formats/Latest) of the source file '{Path.GetFileName(sourcePath)}' does not follow the expected layout.");
            sourceBfi = ReadRawStream(sourceRoot, "BasicFileInfo");
            sourceContents = TryReadOptionalStream(sourceRoot, "Contents");
            isProject = sourceRoot.EnumerateEntries().Any(e => e.Type == EntryType.Stream && e.Name == "ProjectInformation");
            if (!sourceRoot.TryOpenStorage("Partitions", out var partStorage))
                throw new DowngradeRefusedException("missing-partitions", "The source file has no Partitions storage to transcode.");
            foreach (var entry in partStorage.EnumerateEntries())
            {
                if (entry.Type != EntryType.Stream) continue;
                if (!int.TryParse(entry.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)) continue;
                sourcePartitions.Add(("Partitions/" + entry.Name, () => partStorage.OpenStream(entry.Name)));
            }
            if (sourceRoot.TryOpenStorage("Global", out var globalStorage))
            {
                foreach (var entry in globalStorage.EnumerateEntries())
                {
                    if (entry.Type != EntryType.Stream) continue;
                    using var s = globalStorage.OpenStream(entry.Name);
                    var raw = new byte[checked((int)s.Length)];
                    s.ReadExactly(raw);
                    sourceGlobalStreams.Add((entry.Name, raw));
                    if (string.Equals(entry.Name, "ElemTable", StringComparison.OrdinalIgnoreCase)) sourceElemTableStored = raw;
                    if (string.Equals(entry.Name, "History", StringComparison.OrdinalIgnoreCase)) sourceHistoryStored = raw;
                }
            }
        }
        using (var profileRoot = RootStorage.OpenRead(profilePath))
        {
            profileSchemaBytes = PagedGzipStream.Read(profileRoot, "Formats", "Latest")
                ?? throw new RvtInputException("truncated-or-damaged", $"The class table (Formats/Latest) of the profile file '{Path.GetFileName(profilePath)}' is missing or cannot be read.");
            profileDoc = TfSchemaReader.TryParse(profileSchemaBytes)
                ?? throw new RvtInputException("truncated-or-damaged", $"The class table (Formats/Latest) of the profile file '{Path.GetFileName(profilePath)}' does not follow the expected layout.");
            var profileFormats = profileRoot.OpenStorage("Formats");
            using var ps = profileFormats.OpenStream("Latest");
            profileStored = new byte[checked((int)ps.Length)];
            ps.ReadExactly(profileStored);
            sourceBfiProfile = ReadRawStream(profileRoot, "BasicFileInfo");
            profileContents = TryReadOptionalStream(profileRoot, "Contents");
            if (isProject && planResult.TargetRelease == 2021 &&
                profileDoc.Classes.Any(c => c.Name == "ESSchemaStorage" && c.Fields.Any(f => f.Name == "m_storedForgeSchemas")))
                profileLatest = PagedGzipStream.Read(profileRoot, "Global", "Latest")
                    ?? throw new DowngradeRefusedException("profile-missing-unit-data",
                        "Writing a Revit 2021 project requires a complete RVT saved in Revit 2021 with its unit schema catalogs (Global/Latest).");
            if (isProject && planResult.TargetRelease == 2020 && !profileRoot.TryOpenStorage("Partitions", out _))
                throw new DowngradeRefusedException("profile-missing-unit-data",
                    "Writing a Revit 2020 project requires a complete RVT saved in Revit 2020 with its project unit formats (Partitions).");
        }
        if (sourcePartitions.Count == 0)
            throw new DowngradeRefusedException("missing-partitions", "The source file has no numbered partition streams to transcode.");

        var sourceTags = PartitionFraming.TagsOf(new FormatsSchema(sourceDoc))
            ?? throw new DowngradeRefusedException("missing-framing-markers", "The source class table lacks the partition framing marker classes.");
        var targetTags = PartitionFraming.TagsOf(new FormatsSchema(profileDoc))
            ?? throw new DowngradeRefusedException("missing-framing-markers", "The profile class table lacks the partition framing marker classes.");

        // Extensible storage: the entity values are read by the schema each entity names; the
        // schemas live in the document's Latest.
        var latestStored = sourceGlobalStreams
            .FirstOrDefault(e => string.Equals(e.Name, "Latest", StringComparison.OrdinalIgnoreCase)).Stored;
        var latest = latestStored is null ? null : PagedGzipStream.Decompress(latestStored);
        var entitySchemas = latestStored is null ? null : EntitySchemaReader.Read(latest ?? [], sourceDoc);
        var transcoder = new R22Transcoder(sourceDoc, profileDoc, sourceWidth, entitySchemas, downgradeRelease: planResult.TargetRelease);
        var tagFixer = TagCellRewriter.Create(sourceDoc, profileDoc, entitySchemas, sourceWidth);
        using var payloadCache = CreatePayloadCache?.Invoke();
        var recordQueue = payloadCache is null ? RecordQueue : null;
        bool queueConfigured = false;
        if (recordQueue != null && Environment.GetEnvironmentVariable("RVTIO_PARALLEL_DOWNGRADE_INSPECTION") != "0")
        {
            queueConfigured = recordQueue.Configure(sourceSchemaBytes, profileSchemaBytes, latest ?? [], [], sourceWidth, planResult.TargetRelease);
            if (!queueConfigured) recordQueue = null;
        }

        // Clear references at the same transition as the omission, while their old owners are known.
        var knownOwners = new HashSet<ulong>();
        var knownDropped = new HashSet<ulong>();
        ElementCensus? projectElements = new(sourceDoc, sourceWidth);
        // The browser reads the same immutable File on each pass. Keep bounded evidence
        // from the first pass so the closure need only revisit records affected by omissions.
        const int inspectionLimit = 2_097_152;
        const int referenceLimit = 4_194_304;
        int remainingInspections = inspectionLimit;
        R22Transcoder.DropReferenceLog? dropReferences = OperatingSystem.IsBrowser() || payloadCache != null
            ? new(referenceLimit) : null;
        var inspections = new Dictionary<string, DowngradePartitionRewriter.InspectionResults>(StringComparer.OrdinalIgnoreCase);
        // The last copy in numeric partition order supplies the class for the omissions report.
        foreach (var (path, open) in sourcePartitions.OrderBy(p =>
                     int.Parse(p.Path.AsSpan("Partitions/".Length), System.Globalization.CultureInfo.InvariantCulture)))
        {
            using var partition = open();
            string name = path["Partitions/".Length..];
            var inspection = dropReferences != null && remainingInspections > 0
                ? new DowngradePartitionRewriter.InspectionResults(dropReferences, remainingInspections, payloadCache) : null;
            knownDropped.UnionWith(DowngradePartitionRewriter.Inspect(partition, sourceTags, sourceWidth, transcoder, chainBuffer,
                observe: record =>
                {
                    knownOwners.Add(record.Owner);
                    projectElements.Observe(record, name);
                }, censusPartition: planResult.CountInWriter ? name : null, previousInspection: inspection,
                recordQueue: queueConfigured ? recordQueue : null));
            if (inspection is { Count: > 0 })
            {
                inspections.Add(path, inspection);
                remainingInspections -= inspection.Count;
            }
            if (planResult.CountInWriter) projectElements.CheckClassTags();
        }
        if (planResult.CountInWriter && afterCensus is not null)
            afterCensus(DowngradePlanner.WithElementCounts(planResult, sourceDoc, profileDoc, projectElements.CountByClass()));
        transcoder.SetDroppedElementIds(knownDropped);
        UpdateWorkerDrops();
        // Orphaned rows: an element whose owning element is left out cannot stay, or the
        // older release reports a missing owner and fails the open. Close over the source
        // element table together with payload failures, or the rewrite keeps the orphan.
        List<(long Id, long Owning)>? sourceElemRows = null;
        if (sourceElemTableStored is not null)
        {
            try
            {
                var sourceElemDecompressed = PagedGzipStream.Decompress(sourceElemTableStored);
                var sourceElemParsed = sourceElemDecompressed is null ? null
                    : ElemTableLayout.TryParse(sourceElemDecompressed, new FormatsSchema(sourceDoc));
                if (sourceElemParsed is not null)
                    sourceElemRows = sourceElemParsed.Select(r => (r.Id, r.OwningId)).ToList();
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
            {
                sourceElemRows = null;
            }
        }
        // A payload that only fails once the universe is set (dangling-id rule) leaves
        // its owner out as well: close the dropped set before writing, or the rewrite
        // keeps an unknown 0xFFFE tag the older release refuses with verifyClass.
        var survivingOwnersByPartition = new Dictionary<string, Dictionary<int, uint>>(StringComparer.OrdinalIgnoreCase);
        bool dropsConverged = false;
        for (int iter = 0; iter < 10; iter++)
        {
            var added = new HashSet<ulong>();
            survivingOwnersByPartition.Clear();
            foreach (var (path, open) in sourcePartitions)
            {
                using var partition = open();
                var ownersByBlock = new Dictionary<int, uint>();
                added.UnionWith(DowngradePartitionRewriter.Inspect(partition, sourceTags, sourceWidth, transcoder, chainBuffer,
                    knownDropped, ownersByBlock, previousInspection: inspections.GetValueOrDefault(path),
                    recordQueue: queueConfigured ? recordQueue : null));
                survivingOwnersByPartition.Add(path, ownersByBlock);
            }
            if (sourceElemRows is not null)
            {
                foreach (var (id, owning) in sourceElemRows)
                {
                    if (id <= 0 || owning <= 0) continue;
                    ulong uid = unchecked((ulong)id), uown = unchecked((ulong)owning);
                    if (!knownDropped.Contains(uid) && knownDropped.Contains(uown)) added.Add(uid);
                }
            }
            if (added.Count == 0)
            {
                dropsConverged = true;
                break;
            }
            knownDropped.UnionWith(added);
            transcoder.SetDroppedElementIds(knownDropped);
            UpdateWorkerDrops();
        }

        Dictionary<string, List<DowngradePayloadCache.Entry>>? reusablePayloads = null;
        if (payloadCache is { Failed: false })
        {
            reusablePayloads = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, inspection) in inspections)
                if (inspection.KeepUnaffectedPayloads(knownDropped) is { } reusable)
                    reusablePayloads.Add(path, reusable);
        }
        inspections.Clear();
        dropReferences = null;
        var conversionProfile = profileSchemaBytes;

        byte[] patchedBfi;
        try { patchedBfi = BasicFileInfoPatcher.Patch(sourceBfi, planResult.SourceRelease, planResult.TargetRelease, sourceBfiProfile); }
        catch (InvalidDataException exception)
        {
            throw new DowngradeRefusedException("missing-metadata", exception.Message);
        }

        if (plan.Rule == GuidRule.Minimal)
        {
            var targetGuids = profileDoc.Classes.ToDictionary(c => c.Name, c => c.Guids, StringComparer.Ordinal);
            var edits = new List<SchemaEdit>();
            foreach (var c in sourceDoc.Classes)
            {
                if (!targetGuids.TryGetValue(c.Name, out var targetList)) continue;
                var intersection = c.Guids.Where(g => targetList.Contains(g, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (!intersection.SequenceEqual(targetList, StringComparer.OrdinalIgnoreCase))
                    edits.Add(new(c.Name, Guids: intersection));
            }
            if (edits.Count > 0)
            {
                profileSchemaBytes = SchemaStreamEditor.Apply(profileSchemaBytes, edits);
                profileStored = PagedStreamCodec.Reencode(profileStored, profileSchemaBytes);
            }
        }

        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Formats/Latest"] = profileStored,
            ["BasicFileInfo"] = patchedBfi,
        };
        if (ArchiveContents.ForTarget(sourceContents, profileContents, sourceDoc, profileDoc, transcoder) is { } contents
            && contents != sourceContents)
            replacements["Contents"] = contents;
        // Single-object Global streams: transcode the class object by class and field name.
        // A stream that does not open with a class of the source schema holds no class object
        // (a synthetic file, or opaque data) and is copied unchanged.
        foreach (string name in new[] { "Latest", "PartitionTable", "DocumentIncrementTable" })
        {
            var entry = sourceGlobalStreams.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (entry.Stored is null) continue;
            byte[] decompressed = PagedGzipStream.Decompress(entry.Stored)
                ?? throw new RvtInputException("truncated-or-damaged", $"Global/{name} of the source file '{Path.GetFileName(sourcePath)}' cannot be decompressed.");
            byte[] rewritten;
            try
            {
                rewritten = DowngradeGlobalRewriter.Rewrite(name, decompressed, sourceDoc, transcoder);
                if (name == "Latest" && profileLatest is not null)
                    rewritten = LegacySchemaCatalogs.Rewrite(rewritten, profileLatest, profileDoc);
            }
            catch (DowngradeRefusedException) { throw; }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("global-transcode-failed",
                    $"Global/{name} cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
            if (string.Equals(name, "DocumentIncrementTable", StringComparison.OrdinalIgnoreCase))
                rewritten = DocumentIncrementFixup.RefreshTotals(rewritten, profileDoc, (uint)knownOwners.Count(id => !knownDropped.Contains(id)));
            if (ReferenceEquals(rewritten, decompressed)) continue;
            replacements["Global/" + entry.Name] = PagedStreamCodec.Encode(PagedStreamCodec.ReadPrefix(entry.Stored), rewritten);
        }
        // Content documents: a block stream whose blocks open with the ContentMarker class tag.
        {
            var entry = sourceGlobalStreams.FirstOrDefault(e => string.Equals(e.Name, "ContentDocuments", StringComparison.OrdinalIgnoreCase));
            if (entry.Stored is not null)
            {
                byte[] decompressed = PagedGzipStream.Decompress(entry.Stored)
                    ?? throw new RvtInputException("truncated-or-damaged", $"Global/ContentDocuments of the source file '{Path.GetFileName(sourcePath)}' cannot be decompressed.");
                byte[] rewritten;
                try { rewritten = DowngradeContentDocumentsRewriter.Rewrite(decompressed, sourceTags, targetTags, transcoder); }
                catch (DowngradeRefusedException) { throw; }
                catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
                {
                    throw new DowngradeRefusedException("contentdocument-transcode-failed",
                        $"Global/ContentDocuments cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
                }
                replacements["Global/" + entry.Name] = PagedStreamCodec.Encode(PagedStreamCodec.ReadPrefix(entry.Stored), rewritten);
            }
        }
        var droppedOwners = knownDropped;
        if (sourceElemTableStored is not null)
        {
            byte[] sourceElemTableDecompressed = PagedGzipStream.Decompress(sourceElemTableStored)
                ?? throw new RvtInputException("truncated-or-damaged", $"The element table (Global/ElemTable) of the source file '{Path.GetFileName(sourcePath)}' cannot be decompressed.");
            byte[] targetElemTableDecompressed;
            try
            {
                targetElemTableDecompressed = DowngradeElemTableRewriter.Rewrite(sourceElemTableDecompressed, sourceDoc, profileDoc, droppedOwners);
            }
            catch (DowngradeRefusedException) { throw; }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("elemtable-transcode-failed",
                    $"The element table cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
            byte[] prefix;
            try { prefix = PagedStreamCodec.ReadPrefix(sourceElemTableStored); }
            catch (InvalidDataException exception)
            {
                throw new DowngradeRefusedException("elemtable-transcode-failed",
                    $"The element table cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
            replacements["Global/ElemTable"] = PagedStreamCodec.Encode(prefix, targetElemTableDecompressed);
        }
        if (sourceHistoryStored is not null)
        {
            byte[] sourceHistoryDecompressed = PagedGzipStream.Decompress(sourceHistoryStored)
                ?? throw new RvtInputException("truncated-or-damaged", $"The episode table (Global/History) of the source file '{Path.GetFileName(sourcePath)}' cannot be decompressed.");
            byte[] targetHistoryDecompressed;
            try
            {
                targetHistoryDecompressed = DowngradeHistoryRewriter.Rewrite(sourceHistoryDecompressed, sourceDoc, profileDoc);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("history-transcode-failed",
                    $"The episode table cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
            byte[] historyPrefix;
            try { historyPrefix = PagedStreamCodec.ReadPrefix(sourceHistoryStored); }
            catch (InvalidDataException exception)
            {
                throw new DowngradeRefusedException("history-transcode-failed",
                    $"The episode table cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
            replacements["Global/History"] = PagedStreamCodec.Encode(historyPrefix, targetHistoryDecompressed);
        }

        LegacyElectricalStyle.Addition? style = null;
        LegacyProjectDefaults.Addition? defaults = null;
        LegacyUnitFormats.Edit? unitFormats = null;
        if (planResult.TargetRelease == 2020 && isProject)
        {
            try
            {
                var partitionPaths = sourcePartitions.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                style = LegacyElectricalStyle.Restore(profileDoc, replacements, partitionPaths);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("legacy-style-transcode-failed", exception.Message);
            }
        }
        if (planResult.TargetRelease == 2020 && isProject)
        {
            try
            {
                unitFormats = LegacyUnitFormats.Prepare(profilePath, sourceDoc, profileDoc, sourceTags, sourceWidth,
                    targetTags, sourcePartitions, transcoder, knownDropped);

            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("legacy-unit-formats-transcode-failed", exception.Message);
            }
            if (sourceElemRows is not null)
            {
                try
                {
                    EnergyAnalysisTracking.Restore(sourceDoc, profileDoc, sourceTags, sourceWidth, sourcePartitions,
                        sourceElemRows, knownDropped, replacements);
                }
                catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
                {
                    throw new DowngradeRefusedException("legacy-energy-tracking-failed", exception.Message);
                }
            }
        }
        IReadOnlyList<DowngradeAnalytics.Element> analysis = [];
        if ((includeOmittedAnalytics || restoreLegacyAnalytics) && planResult.SourceRelease >= 2023 && planResult.TargetRelease <= 2022 &&
            droppedOwners.Count > 0)
            analysis = DowngradeAnalytics.Read(sourceDoc, latest, sourceWidth, sourceTags, sourcePartitions, droppedOwners, entitySchemas);

        LegacyAnalyticalMembers.Result? restored = null;
        if (restoreLegacyAnalytics)
        {
            if (!isProject || sourcePartitions.Count != 1 || sourceElemTableStored is null || sourceHistoryStored is null)
                throw new DowngradeRefusedException("unsupported-analytical-restore",
                    "Legacy analytical restoration requires a project with one numbered partition and its element history.");
            try
            {
                using var partition = sourcePartitions[0].Open();
                restored = LegacyAnalyticalMembers.Restore(profilePath, sourceDoc, profileDoc,
                    PagedGzipStream.Decompress(sourceElemTableStored) ?? throw new InvalidDataException("Missing source element table."),
                    PagedGzipStream.Decompress(sourceHistoryStored) ?? throw new InvalidDataException("Missing source episode history."),
                    latest, partition, sourceWidth, droppedOwners, analysis, transcoder, replacements);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("legacy-analytical-restore-failed", exception.Message);
            }
        }

        EnergyAnalysisArchive.Attachment? energyArchive = null;
        int? archivedEnergyAnalysisRecords = null;
        if (isProject && planResult.SourceRelease >= 2023 && planResult.TargetRelease <= 2023
            && entitySchemas?.ContainsKey(EnergyAnalysisArchive.SchemaId) != true)
        {
            try
            {
                if (EnergyAnalysisArchive.Capture(sourceDoc, sourceSchemaBytes, planResult.SourceRelease, sourceWidth,
                        sourceTags, sourcePartitions) is { } content)
                {
                    energyArchive = EnergyAnalysisArchive.Prepare(content, sourceDoc, profileDoc, sourceTags, sourceWidth,
                        sourcePartitions, transcoder, replacements, knownDropped);
                    if (energyArchive is not null) archivedEnergyAnalysisRecords = content.Records.Length;
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("energy-archive-transcode-failed", exception.Message);
            }
        }


        if (planResult.TargetRelease <= 2025 && isProject)
        {
            try
            {
                var partitionPaths = sourcePartitions.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                defaults = LegacyProjectDefaults.Restore(profilePath, profileDoc, replacements, partitionPaths,
                    planResult.TargetRelease);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("legacy-project-defaults-transcode-failed", exception.Message);
            }
        }

        Dictionary<(ulong, int), byte[]>? wireReferences = null;
        // A single partition supplies the current wire catalogue and element bodies.
        if (isProject && sourcePartitions.Count == 1)
        {
            try
            {
                using var partition = sourcePartitions[0].Open();
                wireReferences = LegacyWireReferences.Prepare(sourceDoc, profileDoc, sourceTags, sourceWidth,
                    partition, transcoder, knownDropped);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("legacy-wire-references-transcode-failed", exception.Message);
            }
        }

        int remainingPartitions = sourcePartitions.Count;
        var generated = new Dictionary<string, Func<Stream, ContainerEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, open) in sourcePartitions)
        {
            DowngradePartitionRewriter.ProjectEdits? edits = restored?.Edits;
            try
            {
                if (isProject && planResult.TargetRelease == 2023 && sourcePartitions.Count == 1)
                {
                    using var partition = open();
                    var picks = LegacyAnalyticalMembers.RestoreOpeningEdgePicks(sourceDoc, profileDoc, sourceTags,
                        sourceWidth, partition, entitySchemas, knownDropped, transcoder);
                    if (picks.Count != 0) edits = new([], picks);
                }
                var added = defaults?.PartitionPath == path ? defaults.Elements.AsEnumerable() : [];
                if (style?.PartitionPath == path)
                    added = added.Prepend(new(style.Owner, style.Payloads));
                if (style?.PartitionPath == path || defaults?.PartitionPath == path)
                    edits = new((edits?.Additions ?? []).Concat(added).ToArray(),
                        edits?.Replacements ?? new Dictionary<(ulong, int), byte[]>());
                if (energyArchive?.Partition == path || unitFormats?.Partition == path || wireReferences is { Count: > 0 })
                {
                    var bodies = edits?.Replacements.ToDictionary() ?? [];
                    if (energyArchive?.Partition == path) bodies.Add((energyArchive.Owner, 102), energyArchive.Body);
                    if (unitFormats?.Partition == path) bodies.Add((unitFormats.Owner, 102), unitFormats.Body);
                    if (wireReferences is not null)
                        foreach (var (key, body) in wireReferences) bodies.Add(key, body);
                    edits = new(edits?.Additions ?? [], bodies);
                }

                generated.Add(path, destination => RewritePartition(path, open, destination, edits));
            }
            catch (DowngradeRefusedException) { throw; }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("partition-transcode-failed",
                    $"Partition stream '{path}' cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
        }
        Dictionary<string, int>? omittedProjectElements = null;
        if (droppedOwners.Count != 0 || planResult.TargetRelease <= 2022)
        {
            omittedProjectElements = projectElements.CountByClass(droppedOwners);
        }
        projectElements = null;
        var omittedOwners = new HashSet<ulong>(droppedOwners);
        if (restored is not null)
        {
            var restoredIds = restored.Members.Concat(restored.Panels).Select(m => m.SourceElementId)
                .Concat(restored.Openings.Select(o => o.SourceElementId))
                .Concat(restored.PointSupports).Concat(restored.LineSupports).Concat(restored.LineLoads).ToHashSet();
            analysis = analysis.Where(e => !restoredIds.Contains((long)e.ElementId)).ToArray();
            omittedOwners.ExceptWith(restoredIds.Concat(restored.Instances).Where(id => id > 0).Select(id => (ulong)id));
            Subtract("AnalyticalMember", restored.Members.Length);
            Subtract("AnalyticalPanel", restored.Panels.Length);
            Subtract("AnalyticalOpening", restored.Openings.Length);
            Subtract("BoundaryConditions", restored.PointSupports.Length + restored.LineSupports.Length);
            Subtract("FamilyInstance", restored.Instances.Length);
            Subtract("LineLoad", restored.LineLoads.Length);
        }

        if (!allowLoss && omittedOwners.Count != 0)
            throw new DowngradeRefusedException("loss-not-allowed",
                $"The conversion omits records for {omittedOwners.Count} owners. Use --allow-loss with --report to write the file and review the omissions.");

        var result = new DowngradeWriteResult(outputPath, planResult.SourceRelease, planResult.TargetRelease, plan.Edits.Count,
            replacements.Count + generated.Count, omittedProjectElements, omittedOwners.Order().ToArray(),
            includeOmittedAnalytics && analysis.Count != 0 ? analysis : null,
            restoreLegacyAnalytics ? restored?.Members ?? [] : null, restoreLegacyAnalytics ? restored?.PointSupports ?? [] : null,
            restoreLegacyAnalytics ? restored?.Panels ?? [] : null, restoreLegacyAnalytics ? restored?.Openings ?? [] : null,
            restoreLegacyAnalytics ? restored?.LineSupports ?? [] : null,
            restoreLegacyAnalytics ? restored?.AttachedNodes ?? [] : null, archivedEnergyAnalysisRecords,
            restoreLegacyAnalytics ? restored?.LineLoads ?? [] : null);

        if (recordQueue != null && !queueConfigured && !recordQueue.Configure(sourceSchemaBytes, conversionProfile, latest ?? [],
                knownDropped.ToArray(), sourceWidth, planResult.TargetRelease))
            recordQueue = null;
        ContainerRewriter.Rewrite(sourcePath, outputPath, replacements,
            temporary => Verify(temporary, planResult.TargetRelease, profileSchemaBytes),
            beforePublish is null ? null : () => beforePublish(result), generated, VerifyGeneratedPartition);
        if (payloadCache != null) PayloadCacheCompleted?.Invoke(payloadCache);
        return result;

        void UpdateWorkerDrops()
        {
            if (queueConfigured && recordQueue != null && !recordQueue.SetDropped(knownDropped.ToArray()))
                recordQueue = null;
        }

        ContainerEntry RewritePartition(string path, Func<Stream> open, Stream destination,
            DowngradePartitionRewriter.ProjectEdits? edits)
        {
            try
            {
                using var partition = open();
                var keptCounts = survivingOwnersByPartition[path];
                if (!dropsConverged)
                {
                    // The last planning pass used the drop set from before the last update.
                    keptCounts.Clear();
                    var added = DowngradePartitionRewriter.Inspect(partition, sourceTags, sourceWidth, transcoder, chainBuffer,
                        knownDropped, keptCounts);
                    if (added.Count != 0)
                        throw new InvalidDataException("Additional omitted elements were detected after writing the element table.");
                }
                return DowngradePartitionRewriter.Rewrite(partition, destination, chainBuffer, sourceTags, sourceWidth,
                    targetTags, targetWidth, transcoder, knownDropped, keptCounts, tagFixer, edits,
                    releaseSourceBuffer: --remainingPartitions == 0, cache: payloadCache,
                    reusable: reusablePayloads?.GetValueOrDefault(path), recordQueue: recordQueue, verifyOutputOnWrite: false);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("partition-transcode-failed",
                    $"Partition stream '{path}' cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
        }

        string VerifyGeneratedPartition(string path, Stream stream)
        {
            try { return DowngradePartitionRewriter.VerifyOutputAndHash(stream, targetTags, targetWidth); }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                throw new DowngradeRefusedException("partition-transcode-failed",
                    $"Partition stream '{path}' cannot be transcoded to release {planResult.TargetRelease}: {exception.Message}");
            }
        }

        void Subtract(string name, int count)
        {
            if (count == 0 || omittedProjectElements is null) return;
            int remaining = omittedProjectElements.GetValueOrDefault(name) - count;
            if (remaining > 0) omittedProjectElements[name] = remaining;
            else omittedProjectElements.Remove(name);
        }
    }

    private static void Verify(string outputPath, int release, byte[] expectedSchema)
    {
        using var root = RootStorage.OpenRead(outputPath);
        byte[] outputBytes = PagedGzipStream.Read(root, "Formats", "Latest")
            ?? throw new InvalidDataException("The written file has no readable class table.");
        var outputSchema = TfSchemaReader.TryParse(outputBytes)
            ?? throw new InvalidDataException("The written class table does not parse.");
        var layoutSchema = new FormatsSchema(outputSchema);
        int? savedRelease = SchemaRelease.Saved(BasicFileInfoReader.Read(root).GetValueOrDefault("RevitVersion"));
        if (savedRelease != release || SchemaRelease.FromSchema(layoutSchema) != release
            || !outputBytes.AsSpan().SequenceEqual(expectedSchema))
            throw new InvalidDataException("The written file does not carry the expected target release and class table.");

        if (!root.TryOpenStorage("Global", out var global)) return;
        foreach (var entry in global.EnumerateEntries())
        {
            if (entry.Type != EntryType.Stream) continue;
            if (string.Equals(entry.Name, "ElemTable", StringComparison.OrdinalIgnoreCase))
            {
                byte[] elemTable = PagedGzipStream.Read(root, "Global", entry.Name)
                    ?? throw new InvalidDataException("The written element table cannot be decompressed.");
                if (ElemTableLayout.TryParse(elemTable, layoutSchema) is null)
                    throw new InvalidDataException("The written element table does not decode by its class schema.");
            }
            else if (string.Equals(entry.Name, "History", StringComparison.OrdinalIgnoreCase))
            {
                byte[] history = PagedGzipStream.Read(root, "Global", entry.Name)
                    ?? throw new InvalidDataException("The written episode table cannot be decompressed.");
                int? historyTag = layoutSchema.IdOf("DocumentHistory");
                if (historyTag is not null && (history.Length < 2
                    || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(history) != historyTag.Value))
                    throw new InvalidDataException("The written episode table does not open with the DocumentHistory class tag of its class schema.");
            }
        }
    }

    private static byte[] ReadRawStream(RootStorage root, string streamName)
    {
        using var stream = root.OpenStream(streamName);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static byte[]? TryReadOptionalStream(RootStorage root, string streamName)
    {
        if (!root.TryOpenStream(streamName, out var stream)) return null;
        using (stream)
        {
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }
}
