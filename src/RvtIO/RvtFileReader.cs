using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using OpenMcdf;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

/// <summary>Main public API for reading Revit (.rvt) files.</summary>
public partial class RvtFileReader
{
    private readonly RvtReaderOptions _options;

    /// <summary>Inflates independent partition gzip members in browser workers. An empty result requests the normal reader.</summary>
    public static Func<byte[], byte[]>? BrowserInflatePartitionMembers { get; set; }

    // The browser imports copy both spans synchronously. Keep the buffers local to one read.
    internal static PartitionFraming.InflateInto? BrowserInflatePartitionMembersInto { get; set; }

    static partial void ReadCompactLookupText(RevitFileInfo info);
    static partial void ReadCompactFormatSettings(RevitFileInfo info, ParsingState state);
    static partial void EvaluateBuiltInScheduleRows(RevitFileInfo info);

    /// <summary>Creates a reader with the given options; null uses the defaults.</summary>
    public RvtFileReader(RvtReaderOptions? options = null)
    {
        _options = options ?? new RvtReaderOptions();
    }

    /// <summary>Diagnostic-only: the full <see cref="ParsingState"/> from the most recent
    /// <see cref="Read"/> call (unlike <see cref="ReadWithState"/>, which is a shortened path that skips the string scanner).
    /// Lets batch diagnostic tools read native-provenance maps that <see cref="RevitFileInfo"/> does not expose.
    /// Never read by production export code.</summary>
    internal ParsingState? LastParsingState { get; private set; }

    // Export consumers keep the decoded legacy model and named maps. Diagnostic
    // readers and the second wide-layout read can still need the original partitions.
    internal bool ReleaseExportPartitions { get; init; }

    // Extract the export facts while scratch is still open, without retaining the parsing state.
    internal Action<ParsingState>? CaptureScratchExportFacts { get; init; }
    /// <summary>Called once every element is built, before the finalization, while the tables of the record walk are kept.</summary>
    internal Action<ParsingState>? CaptureRecordWalk { get; init; }

    // The public option asks for the release that the Compact JSON export turns on for itself.
    private bool ReleasesPartitions => ReleaseExportPartitions || _options.ReleasePartitions;

    // A file read by its own class schema is released only for the public option and only when it is read by that layout: the
    // values read from wide frames need the streams when it is not.
    private bool ReleasesPartitionsOf(FileSchema? wideSchema, bool r22View) =>
        wideSchema == null ? ReleasesPartitions : r22View && _options.ReleasePartitions;

    /// <summary>Read and parse a Revit file, returning structured element data.</summary>
    /// <exception cref="RvtInputException">The file cannot be read: missing, empty, not a compound file, cut or damaged.</exception>
    /// <exception cref="RvtLimitException">A stream is longer than one array can hold, or a file with no project
    /// partitions contains a source element ID above the range of document-local keys.</exception>
    public RevitFileInfo Read(string rvtPath)
    {
        if (_options.CreatePartitionScratch != null)
        {
            using var input = RvtContainerCheck.OpenInputFile(rvtPath, out string name, FileShare.Read);
            return ReadVerifiedStream(input, name, surfaceStreamFailures: false);
        }
        RvtContainerCheck.Verify(rvtPath);
        using var root = RootStorage.OpenRead(rvtPath);
        return ReadCore(root);
    }

    /// <summary>Reads a Revit compound file from the beginning of a readable, seekable stream, whatever its position.
    /// The stream is only read: it is never written to, shortened or closed, also when it is writable, and its position may change.</summary>
    /// <remarks>A failure of the stream itself, such as an <see cref="IOException"/>, a cancellation or a stream closed while it is read,
    /// is thrown as the stream threw it; it is not reported as a file that is cut or damaged. A stream that ends early is.
    /// The result carries no file path: a document made from it with <see cref="RvtDocument.FromInfo"/> has no
    /// <see cref="RvtDocument.SourcePath"/>, so <see cref="RvtDocument.SaveAs"/> throws <see cref="InvalidOperationException"/> for it
    /// and printing cannot read the images it takes from the file.</remarks>
    /// <param name="stream">The Revit file, which the caller keeps.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable or not seekable, or is closed.</exception>
    /// <exception cref="RvtInputException">The stream is empty, is not a compound file, or is cut or damaged.</exception>
    /// <exception cref="RvtLimitException">A stream that requires an array is longer than one array can hold, or a file
    /// with no project partitions contains a source element ID above the range of document-local keys.</exception>
    public RevitFileInfo ReadStream(Stream stream)
        => ReadVerifiedStream(stream, "Revit input stream", surfaceStreamFailures: true);

    private RevitFileInfo ReadVerifiedStream(Stream stream, string name, bool surfaceStreamFailures)
    {
        bool streamPartitions = _options.CreatePartitionScratch != null;
        Dictionary<string, (long Raw, long Payload)>? partitionPageLengths =
            streamPartitions ? new(StringComparer.Ordinal) : null;
        // Path reads keep the partition size limit used by Verify(path).
        using var root = RvtContainerCheck.OpenVerified(stream, name, out var view, surfaceStreamFailures,
            streamPartitions: surfaceStreamFailures && streamPartitions, partitionPageLengths: partitionPageLengths);
        var info = ReadCore(root, stream, partitionPageLengths);
        // The decoders absorb a read that fails and go on with less data; such a result is not returned.
        if (surfaceStreamFailures) view.ThrowStreamFailure();
        return info;
    }

    private RevitFileInfo ReadCore(RootStorage root, Stream? input = null,
        IReadOnlyDictionary<string, (long Raw, long Payload)>? partitionPageLengths = null)
    {
        var createScratch = _options.CreatePartitionScratch;
        var scratchStream = createScratch?.Invoke();
        if (scratchStream != null && ReferenceEquals(scratchStream, input))
            throw new ArgumentException("Partition scratch storage must be separate from the input stream.");
        using var scratch = scratchStream;
        if (createScratch != null && (scratch == null || !scratch.CanRead || !scratch.CanWrite || !scratch.CanSeek || scratch.Length != 0))
            throw new ArgumentException("Partition scratch storage must be a readable, writable, seekable, empty stream.");
        var backing = scratch == null ? null : new PartitionChunks.Backing(scratch);
        var progress = _options.Progress;
        progress?.Report(new("metadata"));
        var diag = _options.DiagnosticOutput;
        using var diagnosticScope = DiagnosticSink.Use(diag);
        using var gzipCache = PagedGzipStream.ReadCache.Use(root);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        void LogPhase(string name) { diag?.WriteLine($"[{sw.Elapsed.TotalSeconds:F1}s] {name}"); }

        bool isStandaloneFamily = root.TryOpenStream("PartAtom", out var partAtom);
        partAtom?.Dispose();
        var elemTable = ElemTableReader.Read(root, out var elemWorksets, out _, out bool elemTableIsExact, out var tableIds,
            allowWideIds: root.TryOpenStorage("Partitions", out _),
            ElemTableRecover.Limits(_options.RaiseLimits), _options.Diagnostics, mapNarrowWideLayout: isStandaloneFamily);
        // A family without mappings needs no map.
        var ids = isStandaloneFamily && tableIds is { HasMappings: false } ? null : tableIds;
        diag?.WriteLine($"ElemTable: {elemTable.Count} elements");
        progress?.Report(new("metadata") { Elements = elemTable.Count });

        var fileMetadata = BasicFileInfoReader.Read(root);
        diag?.WriteLine($"BasicFileInfo: {fileMetadata.Count} fields");

        var projectInfo = ProjectInfoReader.Read(root);
        diag?.WriteLine($"ProjectInfo: {projectInfo.Count} fields");
        // Only a file with the family catalogue entry is asked for its owner: the question decompresses the document stream.
        long? owner = isStandaloneFamily ? FamilyDocument.OwnerId(root) : null;
        int? familyOwnerId = owner is not long id ? null : ids != null ? ids.Key(id) : id <= int.MaxValue ? (int)id : null;
        // The content of a family document is its elements: nothing of it is left out as a loaded family's content.
        bool projectElementsOnly = _options.ProjectElementsOnly && familyOwnerId == null;

        var transmissionData = TransmissionDataReader.Read(root);
        diag?.WriteLine($"TransmissionData: {transmissionData?.ExternalReferences.Count ?? 0} external refs");

        var (previewBase64, previewMime) = PreviewImageReader.Read(root);
        if (previewBase64 != null)
            diag?.WriteLine($"Preview image: {previewMime} ({previewBase64.Length} base64 chars)");

        LogPhase("Decompressing partitions...");
        var chunks = DecompressPartitions(root, diag, out var ownPartitionWallParts, out var partitionStreams, out var framedStreams, out bool staleCopiesRemoved, out var routing, collectFamilyStorage: true, progress, backing, partitionPageLengths,
            collectWallParts: _options.ArchiveSceneGeometry == null);
        var tfSchemas = AppendFormatsAndGlobal(root, chunks, diag);

        progress?.Report(new("class-schema"));
        // Episode GUID table: nested stream Global/History (there is no top-level "History" storage).
        var (elemRecHistories, elemRecOwners, wideSchema, release) = ReadElemRecs(root, ids);
        LogRelease(root, fileMetadata, wideSchema, diag);
        var episodeTable = ReadEpisodeTable(root, diag, wideSchema);
        bool r22View = false;
        List<PartitionFraming.Framed?> readFrames = framedStreams;
        PartitionChunks? chunksOfTheFile = null;
        int partitionChunkCount = partitionStreams.Sum(s => s.Count);
        // The scene read takes the elements and their geometry from the partitions of the file alone and needs no view of its blocks.
        var nativeLayout = wideSchema != null && !_options.ReadSourceSceneGeometry ? NativeLayoutOf(root, wideSchema) : null;
        if (nativeLayout is { IdWidth: 8 })
        {
            chunksOfTheFile = chunks;
            // A family keys the owners it narrows even where it needs no map so far: an owner beyond 32 bits, cut down to
            // 32, would be built as another element.
            var narrowIds = tableIds ?? (isStandaloneFamily ? new ElementIdMap([], elemTable.Keys) : null);
            (chunks, partitionChunkCount, var narrowFrames) = NarrowWideHeaders(nativeLayout.IdWidth, chunks, partitionStreams, framedStreams, narrowIds);
            readFrames = narrowFrames;
            // Such an id is no longer the listed key: keep the map, and the family builds its table only.
            if (narrowIds is { HasMappings: true }) ids = narrowIds;
        }
        else if (_options.ReadSourceSceneGeometry && _options.Diagnostics != null
            && wideSchema != null && WideElementRecords.IdWidth(wideSchema) == 8)
        {
            var narrower = new WideHeaderNarrower(8, null);
            for (int i = 0; i < partitionStreams.Count; i++)
            {
                // The source scene walk already has checked boundaries for framed streams.
                if (framedStreams[i] is { IdWidth: 8 }) continue;
                var stream = partitionStreams[i];
                if (narrower.CheckSections(stream) is { } stop)
                    RecordStop((stream as PartitionChunks)?.StreamName ?? "Partitions", stop);
            }
        }
        using var nativeScope = nativeLayout == null ? null : TfBlockDeserializer.UseFile(nativeLayout, ids, elemTable);
        // A file read by its own layout is read as one in the 2022 view: the consumers ask for the canonical form of what they find.
        if (nativeLayout != null) r22View = true;
        diag?.WriteLine($"ElemRec histories: {(elemRecHistories != null ? $"{elemRecHistories.Count} (exact)" : "unavailable")}");

        LogPhase("Decompression done");
        bool releasePartitions = ReleasesPartitionsOf(wideSchema, r22View);
        // The streams of the file are read by their own lists. Emptied, not just dropped: see ReleaseStreams.
        if (releasePartitions) chunksOfTheFile?.Clear();
        var storage = releasePartitions ? ExtensibleStorageReader.Read(root, elemTableIsExact, framedStreams) : null;
        var (rvtInfo, state) = ParseModel(root, chunks, readFrames, partitionChunkCount,
            r22View, partitionStreams, framedStreams, wideSchema, elemTable, elemWorksets, fileMetadata,
            projectInfo, transmissionData, episodeTable, elemRecHistories, elemRecOwners, tfSchemas, ownPartitionWallParts,
            staleCopiesRemoved, routing, elemTableIsExact, previewBase64, previewMime, diag, LogPhase, ids, projectElementsOnly,
            familyDocument: familyOwnerId != null, progress);
        rvtInfo.IsStandaloneFamily = isStandaloneFamily;
        rvtInfo.FamilyOwnerId = familyOwnerId;
        rvtInfo.MaterialAssetsComplete = wideSchema == null && release == 2022;
        // The image blocks are found later in the streams of the file, by the class tags and the identifier width the file stores.
        if (nativeLayout != null && nativeLayout.FileClassOf(2007) is > 0 and var placementsTag
            && nativeLayout.FileClassOf(2192) is > 0 and var holderTag)
            rvtInfo.ImageBlocks = new ImageBlockLayout(nativeLayout.IdWidth, placementsTag, holderTag,
                TfBlockDeserializer.CaptureView());
        rvtInfo.FineCircularEdges = state.FineCircularEdges;
        if (!releasePartitions) storage = ExtensibleStorageReader.Read(root, elemTableIsExact, framedStreams);
        storage?.Apply(rvtInfo);
        if (owner is long familyId)
        {
            rvtInfo.Family = FamilyRecordReader.Read(root, rvtInfo, ids, familyId, routing.Current);
            if (_options.FamilyTypeCatalog is { } catalog)
                rvtInfo.FamilyCatalog = FamilyTypeCatalog.Read(root, rvtInfo, ids, familyId, routing.Current, catalog);
        }
        ElementBuilder.ReportUndrawnFacesBuiltAgain(state, diag);
        CaptureScratchExportFacts?.Invoke(state);
        LastParsingState = backing == null ? state : null;
        progress?.Report(new("complete", 1, 1));
        return rvtInfo;
    }

    /// <summary>Waits for the background tasks of a read. A single failure keeps its type; two surface together instead of one
    /// hiding the other.</summary>
    /// <remarks>A method of its own, called from a finally block: the browser runtime compiles ahead of time no method that
    /// catches inside a finally block, and runs the whole of it in its interpreter.</remarks>
    private static void JoinBackgroundTasks(Task? blockGeometry, Task? stringScan)
    {
        try { Task.WaitAll(new Task?[] { blockGeometry, stringScan }.OfType<Task>().ToArray()); }
        catch (AggregateException failure) when (failure.InnerExceptions.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>Lets the chunks of partition streams go: empties the list of chunks of every stream and of every frame, and
    /// the lists of streams and frames themselves.</summary>
    /// <remarks>Emptying the outer lists alone is enough where the collector knows exactly what is still referred to. The
    /// browser runtime scans the stack conservatively: a list of chunks that an abandoned slot of the stack still points at
    /// would keep every chunk of its stream, hundreds of megabytes, until the read is over.</remarks>
    private static void ReleaseStreams(List<IReadOnlyList<byte[]>>? streams, List<PartitionFraming.Framed?> frames)
    {
        if (streams != null)
        {
            foreach (var stream in streams) Empty(stream);
            streams.Clear();
        }
        foreach (var frame in frames)
        {
            if (frame == null) continue;
            Empty(frame.Segments);
            frame.Items.Clear();
        }
        frames.Clear();

        static void Empty(IReadOnlyList<byte[]> chunks)
        {
            (chunks as List<byte[]>)?.Clear();
            if (chunks is PartitionChunks { Store: null } resident) resident.Clear();
        }
    }

    // The rows of the element table in id order, without those of a family document. A loop and an id sort: LINQ over the
    // table's pairs runs interpreted in the browser build.
    private static KeyValuePair<uint, uint>[] TableEntriesInIdOrder(FastMap<uint, uint> table, FastMap<uint, int>? familyContent)
    {
        var ids = new List<uint>(table.Count);
        foreach (uint id in table.Keys)
            if (familyContent?.ContainsKey(id) != true) ids.Add(id);
        IntegerSort.Sort(ids);
        var entries = new KeyValuePair<uint, uint>[ids.Count];
        for (int index = 0; index < entries.Length; index++) entries[index] = new(ids[index], table[ids[index]]);
        return entries;
    }

    private (RevitFileInfo Info, ParsingState State) ParseModel(
        RootStorage root,
        PartitionChunks chunks,
        List<PartitionFraming.Framed?> readFrames,
        int partitionChunkCount,
        bool r22View,
        List<IReadOnlyList<byte[]>> partitionStreams,
        List<PartitionFraming.Framed?> framedStreams,
        FileSchema? wideSchema,
        Dictionary<uint, uint> elemTable,
        Dictionary<uint, uint> elemWorksets,
        Dictionary<string, string> fileMetadata,
        Dictionary<string, string> projectInfo,
        TransmissionInfo? transmissionData,
        EpisodeTableParseResult episodeTable,
        Dictionary<uint, ElemRecHistory>? elemRecHistories,
        Dictionary<uint, int>? elemRecOwners,
        Dictionary<string, TfClassRegistry.TfClassDef>? tfSchemas,
        Dictionary<uint, OwnPartitionParts.WallParts>? ownPartitionWallParts,
        bool staleCopiesRemoved,
        (IReadOnlyDictionary<ulong, int>? Current, IReadOnlyDictionary<ulong, int>? UnroutedTypePartitions,
            IReadOnlyDictionary<ulong, int>? Table) routing,
        bool elemTableIsExact,
        string? previewBase64,
        string? previewMime,
        TextWriter? diag,
        Action<string> LogPhase,
        ElementIdMap? ids,
        bool projectElementsOnly,
        bool familyDocument,
        IProgress<RvtReadProgress>? progress = null)
    {
        if (ids != null && !r22View)
        {
            // The native index reads these partitions. A legacy scan could attach a wide owner's low bits to another element.
            chunks = chunks.Select(Enumerable.Range(partitionChunkCount, chunks.Count - partitionChunkCount));
            partitionChunkCount = 0;
        }
        // The source archive already restores these blocks on demand. The placed-face cache would
        // read them again and retain them alongside the archived scene.
        bool archiveSourceGeometry = chunks.Store != null && wideSchema != null && _options.ReadSourceSceneGeometry && !r22View;
        bool keepBlockSources = !archiveSourceGeometry && _options.UndrawnFacesOnDemand;
        var state = new ParsingState
        {
            SeparateFacesWithDistinctOpenings = _options.SeparateFacesWithDistinctOpenings,
            PlacedFaces = !archiveSourceGeometry && _options.PlacedFacesOnDemand ? new() : null,
            ShareEqualVertices = _options.ShareEqualVertices,
            FineCircularEdges = _options.FineCircularEdges,
            KeepSurfaces = familyDocument,
            RewrittenFamily = familyDocument && r22View && ids == null,
            KeepBlockSources = keepBlockSources,
            // Without the measures at the other detail levels nothing but the placements reads a block again.
            UndrawnFaces = keepBlockSources ? new() { LeaveBlocks = !_options.DetailLevelQuantities } : null,
            CollectBlockClassInventory = false,
            ElemTable = new(elemTable),
            ElementIds = ids,
            ElemWorksets = elemWorksets,
            AllKnownIds = new HashSet<uint>(elemTable.Keys),
            Chunks = chunks,
            NativeParams = new(chunks.Store),
            KeepExportProvenance = _options.ArchiveSceneGeometry == null,
            SceneOnly = _options.SceneOnly,
            ReadSceneTables = _options.ReadSceneHostQuantities,
            ArchiveSceneParameters = _options.ArchiveSceneParameters,
            OwnPartitionWallParts = ownPartitionWallParts,
            TfClassSchemas = tfSchemas ?? new(),
            LocalUsername = fileMetadata.GetValueOrDefault("Username"),
            EpisodeGuids = episodeTable.Guids,
            EpisodeTableX = episodeTable.X,
            HistoryEpisodeGuids = episodeTable.Guids,
            DocumentDetachGuid = episodeTable.DetachGuid,
            ElemRecHistories = elemRecHistories,
            ElemRecOwningElementIds = elemRecOwners,
            R22View = r22View,
            ReadSourceSceneGeometry = _options.ReadSourceSceneGeometry && !r22View,
            // The scratch IFC export needs every geometry detail level and export provenance,
            // but no drawing views. This lets the record scan collect block data in the same pass.
            CollectPrintGraphics = !_options.SceneOnly && _options.ArchiveExportGeometry == null,
            SceneDimensions = _options.SceneOnly ? new DimensionData?[BlockParser.MaxDimensionPoints + 1] : null,
            StaleCopiesRemoved = staleCopiesRemoved,
            FramedPartitions = readFrames,
            IncrementRoutedPartitions = LocalPartitionRoutes(routing.Current, ids),
            TableRoutedPartitions = LocalPartitionRoutes(routing.Table, ids),
            PartitionChunkCount = partitionChunkCount,
        };
        if (chunks.Store is { } geometryBacking)
        {
            bool archive = state.ReadSourceSceneGeometry || Environment.GetEnvironmentVariable("RVTIO_GEOMETRY_REPLAY_ARCHIVE") == "1";
            if (archive || state.FineCircularEdges || state.KeepSurfaces)
                state.GrepBlocks = new(archive ? new GeometryReplayArchive(_options.SceneStorage ?? geometryBacking,
                    largeSourceRecords: state.ReadSourceSceneGeometry,
                    sceneMeshFactsOnly: _options.SceneOnly && _options.ArchiveSceneGeometry != null,
                    outlivesRead: _options.SceneStorage != null) : null,
                    state.FineCircularEdges, state.KeepSurfaces);
        }
        state.GrepBlocks.RecordProjectReferences = projectElementsOnly && elemTableIsExact && wideSchema is null;
        ReadProjectNamesAndBipStrings(state, partitionStreams, framedStreams);
        progress?.Report(new("element-records"));
        var sourceRecordTimer = state.ReadSourceSceneGeometry && progress != null ? Stopwatch.StartNew() : null;
        long sourceRecordBytes = sourceRecordTimer == null ? 0 : GC.GetTotalAllocatedBytes(precise: false);
        void TraceSourceRecords(string phase)
        {
            if (sourceRecordTimer == null) return;
            long allocated = GC.GetTotalAllocatedBytes(precise: false);
            Console.WriteLine($"IOExtend source records: {phase} {sourceRecordTimer.ElapsedMilliseconds} ms, {allocated - sourceRecordBytes} allocated bytes");
            sourceRecordBytes = allocated;
            sourceRecordTimer.Restart();
        }
        if (wideSchema == null && state.ReadSourceSceneGeometry && _options.PreviewOwnGeometry is { } preview
            && FileSchema.Read(root) is { Release: 2022 } savedSchema)
            ShowIndexedPreview(partitionStreams, framedStreams, savedSchema, state,
                id => id is >= 0 and <= int.MaxValue && state.ElemTable.ContainsKey((uint)id),
                includeDetailLevels: !_options.SceneOnly, preview);
        // The GUIDs depend only on the original bytes. Collect them in chunk order so the name
        // workers can resolve them while those chunks are already in their input slots.
        var earlyCaptions = chunks.Store != null && BrowserNameScan.IndexedQueueFactory != null
            && Environment.GetEnvironmentVariable("RVTIO_COMBINED_PROPERTY_SCAN") != "0"
            ? new EarlyCaptions(chunks.Count) : null;
        RecordScan? earlyRecords = null;
        bool AdvanceRecords() => (earlyRecords ??= new RecordScan(chunks, state, progress, earlyCaptions)).Advance();
        ReadWideElementIndex(root, state, partitionStreams, framedStreams, wideSchema, diag,
            advanceRecords: archiveSourceGeometry ? AdvanceRecords : null,
            readSceneGeometry: state.ReadSourceSceneGeometry, sceneOnly: _options.SceneOnly,
            captureCurveLengths: _options.ReadSourceCurveLengths && !r22View,
            trace: sourceRecordTimer == null ? null : TraceSourceRecords, previewOwnGeometry: _options.PreviewOwnGeometry);
        ReadRebarBars(root, state, partitionStreams, framedStreams, wideSchema, elemTableIsExact,
            SchemaRelease.Saved(fileMetadata.GetValueOrDefault("RevitVersion")));
        // A file read by its own layout: its streams are read once more, for the type references of their records. With
        // those prepared now the streams go before the blocks are decoded, instead of being held until the model is built.
        FramedElementTypes? typesOfTheFileStreams = null;
        bool fileStreamsReleased = false;
        // A file of 32-bit identifiers keeps them: its blocks are decoded from the same streams.
        if (chunks.Store == null && wideSchema != null && r22View && !ReferenceEquals(readFrames, framedStreams)
            && ReleasesPartitionsOf(wideSchema, r22View)
            && (wideSchema.Document ?? TfSchemaReader.Read(root)) is { } schemaOfTheFile
            && FramedElementTypes.TryPrepareBeforeTheWalk(schemaOfTheFile, EntitySchemaReader.Read(root, schemaOfTheFile), framedStreams,
                state, routing.UnroutedTypePartitions, !_options.ResolveCurrentCopies, out typesOfTheFileStreams))
        {
            fileStreamsReleased = state.FileStreamsReleasedBeforeBlocks = true;
            ReleaseStreams(partitionStreams, framedStreams);
        }
        var (nonRecordChunks, isNonRecordChunk, scannedBlocks) =
            (earlyRecords ?? new RecordScan(chunks, state, progress, earlyCaptions)).Finish(diag, BrowserRecordScan.QueueFactory);
        earlyRecords = null;
        TraceSourceRecords("record classification and rebar");
        LogPhase("Records parsed");

        // With the option, the geometry of a record outside an exact element table waits until something kept refers to it.
        if (projectElementsOnly && elemTableIsExact && state.WideSchema == null)
        {
            var notReferred = new HashSet<uint>();
            foreach (uint id in state.Records.Keys)
                if (!state.ElemTable.ContainsKey(id)) notReferred.Add(id);
            state.RecordsNotReferredTo = notReferred;
        }
        var unreadableGReps = GRepParserV2.IsDecodeTracingEnabled() ? null : new HashSet<BlockParser.GRepRange>();
        var blockGeometry = ParseBlocks(state, diag, progress, unreadableGReps,
            overlapGeometry: state.PartitionScratch == null && progress == null && unreadableGReps != null
                && !OperatingSystem.IsBrowser() && !TfBlockDeserializer.RequiresOrderedIdReads
                && (state.WideSchema == null || state.R22View),
            scannedBlocks: scannedBlocks);
        if (state.PartitionScratch != null) ElementBuilder.CompactBlockStrings(state);
        // ParseBlocks has finished adding record/block-only IDs. The scalar walk and
        // geometry recovery only read that set; neither consumes the scanned strings.
        // Snapshot the ID set: the background geometry decode still runs while the scan reads it.
        bool releasePartitions = ReleasesPartitionsOf(wideSchema, r22View);
        var scanIndex = new StringScanner.ElementIdIndex(state.AllKnownIds);
        PartitionChunks.ChunkScan? scanAlongsideNames = null;
        byte[] forgeMarker = System.Text.Encoding.Unicode.GetBytes("autodesk.parameter.aec.revit.");
        var forgeHitsByChunk = new List<(int chunkIdx, int offset, string forgeId, uint parsedElemId)>?[state.Chunks.Count];
        var rawCaptionsByChunk = new Dictionary<Guid, string>?[state.Chunks.Count];
        var ownedCaptionsByChunk = new Dictionary<uint, (Guid Guid, string Caption)>?[state.Chunks.Count];
        var blockDefinitions = new List<(uint Id, Guid Guid, string Name)>?[state.Chunks.Count];
        var wallFunctionsByChunk = new List<(uint Id, int Function)>?[state.Chunks.Count];
        var familyForgeIdsByChunk = new Dictionary<uint, List<string>>?[state.Chunks.Count];
        var nonRecordReferences = new HashSet<PartitionChunks.Chunk>(nonRecordChunks.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < nonRecordChunks.Count; i++) nonRecordReferences.Add(nonRecordChunks.Reference(i));
        // Take the other byte-only findings while the same bounded chunk is in memory.
        // The findings are still applied after the name and GUID definitions, in the original order.
        if (blockGeometry == null && chunks.Store != null
            && ReferenceEquals(chunks, state.Chunks)
            && Environment.GetEnvironmentVariable("RVTIO_COMBINED_PROPERTY_SCAN") != "0")
            scanAlongsideNames = ScanChunkProperties;

        // Scratch IFC retains export provenance but only uses the first scanned name and caption candidates.
        bool namesAndCaptionsOnly = releasePartitions || !state.KeepExportProvenance
            || (_options.ArchiveExportGeometry != null && state.PartitionScratch != null);
        var captionKeys = earlyCaptions?.Captions is { Count: > 0 and <= BrowserNameScan.MaxCaptionGuids } known
            ? known : null;
        var captionMatches = captionKeys == null ? null
            : new BrowserNameScan.CaptionMatches(captionKeys, scanIndex, isNonRecordChunk);
        BrowserNameScan.OrderedScan? names = null;
        var keyedNames = UnsignedKeyedChunks(chunks, state.FramedPartitions);
        BrowserNameScan.OrderedScan NameScan() => names ??= new(chunks, scanIndex, state.ElemScanStrings,
            namesAndCaptionsOnly, state.PartitionScratch != null,
            scanAlongsideNames, captionMatches, keyedNames);
        bool AdvanceNames() => NameScan().Advance();
        var stringScan = blockGeometry != null ? Task.Run(ScanElementStrings) : null;
        // The anchored walk reaches blocks spanning chunks and decodes the native parameter stores.
        try
        {
            LogPhase("Blocks parsed");
            progress?.Report(new("parameter-stream"));
            RunTfStreamWalk(state, progress, unreadableGReps, blockGeometry,
                advanceNames: wideSchema == null && scanAlongsideNames != null && earlyCaptions != null ? AdvanceNames : null);
        }
        finally
        {
            JoinBackgroundTasks(blockGeometry, stringScan);
        }
        unreadableGReps = null;
        blockGeometry = null;
        if (state.WideSchema == null) ReadOwnDocumentUnits(root, state, diag);
        if (wideSchema == null && state.ElemClassIdx.Values.Any(id => id is 2108 or 2111))
            ReadNarrowGridAxes(root, state, diag);
        LogPhase("Tf stream walked");
        diag?.WriteLine($"Grid datums: {state.GridDatums.Count}");

        progress?.Report(new("element-properties"));
        bool tracePropertyTiming = progress != null && (OperatingSystem.IsBrowser() || state.ReadSourceSceneGeometry);
        long propertyStepStarted = tracePropertyTiming ? Environment.TickCount64 : 0;
        void LogPropertyStep(string name)
        {
            if (!tracePropertyTiming) return;
            long stop = Environment.TickCount64;
            Console.WriteLine($"IOExtend property pass: {name} {stop - propertyStepStarted} ms");
            propertyStepStarted = stop;
        }
        // Keep the archive walk in batches so name scans don't hold every partition in memory.
        // A file read by its own schema takes the captions, the units and the stored values of its parameters from the catalog too.
        bool needsUserParameters = state.KeepExportProvenance || state.ReadsOwnLayout;
        UserParameterCatalog? userParameters = null;
        if (stringScan != null)
        {
            BuildUserParameters();
        }
        else
        {
            ScanElementStrings();
            BuildUserParameters();
        }

        void BuildUserParameters() => state.UserParameters = userParameters =
            needsUserParameters ? UserParameterCatalog.Build(state) : UserParameterCatalog.BuildDefinitions(state);

        void ScanElementStrings()
        {
            if (chunks.Count == 0) return;
            long scanStarted = OperatingSystem.IsBrowser() ? Environment.TickCount64 : 0;
            BrowserNameScan.IQueue? OpenNameQueue()
            {
                if (chunks.Store == null || state.PartitionScratch == null) return null;
                if (BrowserNameScan.IndexedQueueFactory is not { } open)
                    return BrowserNameScan.QueueFactory?.Invoke(state.AllKnownIds, namesAndCaptionsOnly);
                return open(BrowserNameScan.PackIndex(state.AllKnownIds, captionKeys), namesAndCaptionsOnly);
            }
            var scan = NameScan();
            int advanced = scan.Completed;
            scan.Finish(OpenNameQueue(), progress);
            names = null;
            captionKeys = null;
            if (OperatingSystem.IsBrowser())
            {
                Console.WriteLine($"IOExtend string scan: {chunks.Count} chunks in {Environment.TickCount64 - scanStarted} ms; {scanIndex.Count} IDs, {scanIndex.PackedCount} packed IDs in {scanIndex.PackedBytes} bytes; {advanced} chunks during geometry recovery");
                if (earlyCaptions != null)
                    Console.WriteLine($"IOExtend string scan: {earlyCaptions.Captions.Count} caption GUIDs, "
                        + (captionMatches == null ? "separate lookup" : $"{captionMatches.ByChunk.Count(matches => matches != null)} matching chunks in name pass"));
            }
        }
        LogPhase("Strings scanned");
        LogPropertyStep(scanAlongsideNames == null ? "names and catalog" : "names, raw properties and catalog");
        diag?.WriteLine($"Elements with BIP doubles: {state.ElemBipDoubles.Count}");

        WallWidthExtractor.Extract(state);
        LogPropertyStep("wall widths");

        // Optional text dump of the model
        if (_options.ExternalDumpPath != null)
            ExternalDumpParser.Parse(_options.ExternalDumpPath, state, diag, _options.ExternalDumpClassPrefix);

        ExtractForgeParamDefs(state);
        diag?.WriteLine($"Forge param defs: {state.ForgeParamDefs.Count}");

        int paramDefsWithName = state.ForgeParamDefs.Values.Count(d => d.DisplayName != null);

        if (scanAlongsideNames == null)
            PartitionChunks.ScanReadOnly(state.Chunks, 0, state.Chunks.Count, ScanChunkProperties);

        int binaryParameterGuids = ApplyBlockParameterGuids(state, blockDefinitions);
        LogPropertyStep("parameter definitions and GUIDs");
        diag?.WriteLine($"  Param defs with name: {paramDefsWithName}/{state.ForgeParamDefs.Count}");

        // Extract param captions from binary data (no dump needed)
        int rawCaptionApplied = 0;

        var forgeIdHits = new List<(int chunkIdx, int offset, string forgeId, uint parsedElemId)>();

        void ScanChunkProperties(int ci, ReadOnlySpan<byte> chunk)
        {
            // Reuse this chunk for the search passes that only need its own bytes.
            var ownerLookup = nonRecordReferences.Contains(chunks.Reference(ci)) ? state : null;
            if (earlyCaptions == null)
                rawCaptionsByChunk[ci] = ScanRawParameterCaptions(chunk, ownerLookup, out ownedCaptionsByChunk[ci]);
            else if (ownerLookup != null && earlyCaptions.HasLayout[ci])
                ScanRawParameterCaptions(chunk, ownerLookup, out ownedCaptionsByChunk[ci]);
            // After a failed worker reply, this chunk may already have been scanned on submission.
            forgeHitsByChunk[ci] = null;
            wallFunctionsByChunk[ci] = ScanWallFunctions(chunk);
            if (isNonRecordChunk[ci])
            {
                blockDefinitions[ci] = ScanBlockParameterGuids(chunk, state.AllKnownIds);
                if (state.Records.Count != 0)
                    familyForgeIdsByChunk[ci] = ScanFamilyForgeIds(chunk, state.AllKnownIds);
            }
            for (int j = 5; j + forgeMarker.Length <= chunk.Length; j++)
            {
                int next = chunk[j..].IndexOf(forgeMarker);
                if (next < 0) break;
                j += next;

                var sb = new System.Text.StringBuilder();
                for (int k = 0; j + k * 2 + 1 < chunk.Length; k++)
                {
                    byte lo = chunk[j + k * 2], hi = chunk[j + k * 2 + 1];
                    // Allow Deflate64 artifact bytes (0x1B, 0xF7) in high byte
                    if (hi != 0 && hi != 0x1B && hi != 0xF7) break;
                    char c = Parsing.StringScanner.DecodeUtf16Char(lo, hi);
                    if (c < 0x20 || c > 0x7E) break;
                    sb.Append(c);
                    if (sb.Length > 200) break;
                }
                string fid = sb.ToString();
                if (fid.Length < 30 || !fid.StartsWith("autodesk.parameter.aec.revit.")) continue;
                int sLenOff = j;
                for (int tryOff = -3; tryOff >= -6; tryOff--)
                {
                    if (j + tryOff < 0) continue;
                    uint tryLen = BitConverter.ToUInt32(chunk[(j + tryOff)..]);
                    if (tryLen == (uint)fid.Length) { sLenOff = j + tryOff; break; }
                }

                uint parsedId = 0;
                if (fid.Contains("revit.family:"))
                {
                    var part = fid.Split("family:").LastOrDefault()?.Split('-').FirstOrDefault();
                    if (part != null) uint.TryParse(part, out parsedId);
                }
                (forgeHitsByChunk[ci] ??= new()).Add((ci, sLenOff, fid, parsedId));
                j += fid.Length * 2;
            }
        }
        // Classification preserves the partition order. Apply raw owner matches before ForgeId resolution.
        foreach (var matches in ownedCaptionsByChunk)
        {
            if (matches == null) continue;
            foreach (var (id, (guid, caption)) in matches)
            {
                if (state.ParamDefGuids.TryAdd(id, guid)) binaryParameterGuids++;
                if (!state.ForgeParamDefs.TryGetValue(id, out var existing) || existing.DisplayName == null)
                    state.ForgeParamDefs[id] = (existing.ForgeId ?? "", caption);
            }
        }
        diag?.WriteLine($"  Binary param GUIDs: {binaryParameterGuids} ({state.ParamDefGuids.Count} total)");
        foreach (var hits in forgeHitsByChunk)
            if (hits != null) forgeIdHits.AddRange(hits);
        int familyHits = forgeIdHits.Count(h => h.forgeId.Contains("family:"));
        int externalHits = forgeIdHits.Count(h => h.forgeId.Contains("external."));
        diag?.WriteLine($"  ForgeId scan: {forgeIdHits.Count} ({familyHits} family, {externalHits} external)");
        LogPropertyStep(scanAlongsideNames == null
            ? $"ForgeId and raw caption scan ({forgeIdHits.Count} ForgeIds)"
            : $"ForgeId and raw caption merge ({forgeIdHits.Count} ForgeIds)");

        // Layout: [CaptionLen:4][Caption][ParamElemId:i64][bools:3][ForgeIdLen:4][ForgeId]
        // So ForgeId len is at offset (forgeStart), and ParamElemId is at (forgeStart - 11)
        int captionsFound = 0;
        int captionChunkIndex = -1;
        byte[] captionChunk = [];
        byte[] ReadCaptionChunk(int index)
        {
            if (index != captionChunkIndex)
            {
                captionChunk = state.Chunks[index];
                captionChunkIndex = index;
            }
            return captionChunk;
        }
        foreach (var (ci, offset, forgeId, parsedElemId) in forgeIdHits)
        {
            var chunk = ReadCaptionChunk(ci);
            int forgeStart = offset; // ForgeId length field offset (lenOff stored in offset field)

            // Layout before ForgeId: [ParamElemId:8][IsReadOnly:1][IsUserVisible:1][IsAllowVary:1]
            // = 11 bytes before ForgeId length field
            uint resolvedElemId = parsedElemId; // from ForgeId text (family params)
            if (resolvedElemId == 0)
            {
                // For external params the elemId is AFTER the ForgeId string: scan both forward and backward from it
                int forgeEnd = forgeStart + 4 + forgeId.Length * 2;
                for (int tryOff = forgeEnd; tryOff < Math.Min(forgeEnd + 2000, chunk.Length - 4); tryOff++)
                {
                    uint candidate = LittleEndianBytes.U32(chunk, tryOff);
                    if (candidate > 100 && state.AllKnownIds.Contains(candidate)
                        && state.IsParameterElement(candidate))
                    { resolvedElemId = candidate; break; }
                }
                // Backward scan: collect ALL ParamElem IDs within 500 bytes, pick the unnamed one
                if (resolvedElemId == 0)
                {
                    var candidates = new List<(uint eid, int dist)>();
                    for (int tryOff = forgeStart - 4; tryOff >= Math.Max(0, forgeStart - 500); tryOff--)
                    {
                        uint c = LittleEndianBytes.U32(chunk, tryOff);
                        if (c > 100 && state.AllKnownIds.Contains(c)
                            && state.IsParameterElement(c)
                            && !candidates.Any(x => x.eid == c))
                            candidates.Add((c, forgeStart - tryOff));
                    }
                    // Prefer: unnamed param closest to ForgeId
                    var unnamed = candidates.FirstOrDefault(x =>
                        !state.ForgeParamDefs.TryGetValue(x.eid, out var ex7) || ex7.DisplayName == null);
                    if (unnamed.eid > 0) resolvedElemId = unnamed.eid;
                    else if (candidates.Count > 0) resolvedElemId = candidates[0].eid;
                }
            }
            if (resolvedElemId == 0) continue;
            if (state.ForgeParamDefs.TryGetValue(resolvedElemId, out var ex) && ex.DisplayName != null) continue;

            // Find Caption before ForgeId: scan for U+2026 (bytes 26 20) or & (26 00) or a Cyrillic letter start
            // within 500 bytes before forgeStart, then read until non-printable
            for (int back = forgeStart - 10; back >= Math.Max(0, forgeStart - 500); back -= 2)
            {
                byte clo = chunk[back], chi = chunk[back + 1];
                // Caption start: U+2026 (bytes 26 20) for external, or ASCII/Cyrillic letter for family
                bool isEllipsis = (clo == 0x26 && chi == 0x20);
                bool isAmpersand = (clo == 0x26 && chi == 0x00);
                // For non-prefixed captions: require that char BEFORE is non-printable (end of previous field)
                bool isCyrStart = chi == 0x04 && back >= 2 && chunk[back - 1] == 0x00 && chunk[back - 2] == 0x00;
                bool isAsciiStart = chi == 0x00 && clo >= 'A' && clo <= 'z' && back >= 2 && chunk[back - 1] == 0x00 && chunk[back - 2] == 0x00;
                if (!isEllipsis && !isAmpersand && !isCyrStart && !isAsciiStart) continue;
                int capLen = 0;
                for (int k = 0; back + k * 2 + 1 < chunk.Length && back + k * 2 < forgeStart; k++)
                {
                    byte lo2 = chunk[back + k * 2], hi2 = chunk[back + k * 2 + 1];
                    if (hi2 == 0x04 || hi2 == 0x20 || (hi2 == 0 && lo2 >= 0x20 && lo2 < 0x7F) || hi2 == 0x1B || hi2 == 0xF7)
                        capLen = k + 1;
                    else break;
                }
                if (capLen < 3) continue;

                var cSb = new System.Text.StringBuilder();
                for (int k = 0; k < capLen; k++)
                {
                    byte lo = chunk[back + k * 2], hi = chunk[back + k * 2 + 1];
                    cSb.Append(Parsing.StringScanner.DecodeUtf16Char(lo, hi));
                }
                string caption = cSb.ToString().Trim();
                if (caption.Length > 0 && (caption[0] == '\u2026' || caption[0] == '&')) caption = caption[1..];
                if (caption.Length < 3 || caption.StartsWith("autodesk.")) continue;

                state.ForgeParamDefs[resolvedElemId] = (forgeId, caption);
                rawCaptionApplied++;
                captionsFound++;
                break;
            }
        }
        captionChunk = [];
        captionChunkIndex = -1;
        diag?.WriteLine($"  ForgeId to Caption: {captionsFound} new ({forgeIdHits.Count} ForgeIds found)");

        // Cross-reference: family ForgeIds may use internal IDs (e.g. family:558399) that differ from
        // document ParamElem IDs. Build a ForgeId-to-Caption lookup, then match document elements
        // that have the same ForgeId in their ElemStrings.
        var forgeIdToCaption = new Dictionary<string, string>();
        foreach (var (eid, def) in state.ForgeParamDefs)
        {
            if (!string.IsNullOrEmpty(def.ForgeId) && !string.IsNullOrEmpty(def.DisplayName))
                forgeIdToCaption.TryAdd(def.ForgeId, def.DisplayName);
        }
        int crossRefApplied = 0;
        foreach (var (eid, strs) in state.ElemStrings)
        {
            if (state.ForgeParamDefs.TryGetValue(eid, out var existing) && existing.DisplayName != null) continue;
            foreach (var s in strs)
            {
                if (s.StartsWith("autodesk.parameter.") && forgeIdToCaption.TryGetValue(s, out var caption))
                {
                    state.ForgeParamDefs[eid] = (s, caption);
                    crossRefApplied++;
                    break;
                }
            }
        }
        foreach (var (eid, strs) in state.ElemScanStrings)
        {
            if (state.ForgeParamDefs.TryGetValue(eid, out var existing) && existing.DisplayName != null) continue;
            foreach (var s in strs)
            {
                if (s.StartsWith("autodesk.parameter.") && forgeIdToCaption.TryGetValue(s, out var caption))
                {
                    state.ForgeParamDefs[eid] = (s, caption);
                    crossRefApplied++;
                    break;
                }
            }
        }
        if (crossRefApplied > 0) diag?.WriteLine($"  ForgeId cross-ref: {crossRefApplied} additional names");

        var guidToCaption = earlyCaptions?.Captions ?? new Dictionary<Guid, string>();
        if (earlyCaptions == null)
            foreach (var captions in rawCaptionsByChunk)
                if (captions != null)
                    foreach (var (guid, caption) in captions) guidToCaption.TryAdd(guid, caption);
        ApplyRawParameterCaptions(state, guidToCaption, scanIndex, captionMatches?.ByChunk, ref rawCaptionApplied, diag);
        earlyCaptions = null;
        captionMatches = null;
        LogPropertyStep("local and shared parameter captions");

        // Method 3: Tf ParamDef structure parsing - find m_paramElemId after ForgeId+GroupTypeId
        // Layout: [Caption][FFFFFFFF+hdr+GUID][ForgeId][GroupTypeId?][m_paramElemId:int64/int32]
        // After ForgeId string end (+Deflate artifacts): scan for known ParamElem elemId within 20 bytes
        int tfParsed = 0;
        foreach (var (ci4, off4, fid4, pid4) in forgeIdHits)
        {
            if (pid4 > 0) continue; // family params resolved by ForgeId text
            var ch4 = ReadCaptionChunk(ci4);
            // Find actual ForgeId end (with Deflate64 artifact tolerance)
            int fStart = -1;
            for (int t = off4; t <= off4 + 8 && t + 4 < ch4.Length; t++)
                if (ch4[t] == 0x61 && ch4[t+1] == 0x00 && ch4[t+2] == 0x75 && ch4[t+3] == 0x00)
                { fStart = t; break; }
            if (fStart < 0) continue;
            int fEnd = fStart;
            for (int k = 0; fStart + k * 2 + 1 < ch4.Length; k++)
            {
                byte lo = ch4[fStart + k * 2], hi = ch4[fStart + k * 2 + 1];
                if (hi != 0 && hi != 0x1B && hi != 0xF7) break;
                char c = Parsing.StringScanner.DecodeUtf16Char(lo, hi);
                if (c < 0x20 || c > 0x7E) break;
                fEnd = fStart + (k + 1) * 2;
            }
            uint resolved = 0;
            for (int tryOff = fEnd; tryOff < Math.Min(fEnd + 200, ch4.Length - 4); tryOff++)
            {
                uint c5 = LittleEndianBytes.U32(ch4, tryOff);
                if (c5 > 100 && state.AllKnownIds.Contains(c5)
                    && state.IsParameterElement(c5))
                { resolved = c5; break; }
            }
            if (resolved == 0) continue;
            if (state.ForgeParamDefs.TryGetValue(resolved, out var ex8) && ex8.DisplayName != null)
            { continue; }

            // Read Caption before ForgeId (before FFFFFFFF+GUID+0001+captionLen)
            // The ForgeId len field is at fStart - 3..6 bytes. Caption is before that.
            // Caption is before ForgeId in CDR stream. Try multiple len-field offsets.
            for (int lenTry = -3; lenTry >= -8; lenTry--)
            {
                int back = fStart + lenTry;
                for (; back >= Math.Max(0, fStart - 500); back--)
                {
                    if (back + 4 > ch4.Length) continue;
                    uint capLen = LittleEndianBytes.U32(ch4, back);
                    if (capLen < 3 || capLen > 100) continue;
                    if (back + 4 + (int)capLen * 2 > ch4.Length) continue;
                    int capEnd = back + 4 + (int)capLen * 2;
                    int gap = fStart - capEnd;
                    if (gap < -2 || gap > 40) continue;
                var cSb = new System.Text.StringBuilder();
                bool cValid = true, hasPrint = false;
                for (int k = 0; k < (int)capLen && cValid; k++)
                {
                    byte lo = ch4[back + 4 + k * 2], hi = ch4[back + 4 + k * 2 + 1];
                    char c = Parsing.StringScanner.DecodeUtf16Char(lo, hi);
                    if (hi == 0x04 || hi == 0x20 || hi == 0x1B || hi == 0xF7) hasPrint = true;
                    else if (hi == 0x00 && lo >= 0x20 && lo < 0x7F) { if (char.IsLetterOrDigit((char)lo)) hasPrint = true; }
                    else { cValid = false; }
                    cSb.Append(c);
                }
                if (!cValid || !hasPrint) continue;
                string raw = cSb.ToString().Trim();
                if (raw.Length > 0 && (raw[0] == '\u2026' || raw[0] == '&')) raw = raw[1..];
                if (raw.Length < 1 || raw.StartsWith("autodesk.")) continue;
                state.ForgeParamDefs[resolved] = (fid4, raw);
                tfParsed++;
                goto nextTfHit;
            }
            }
            nextTfHit:;
        }
        captionChunk = [];
        diag?.WriteLine($"  Tf m_paramElemId: {tfParsed} names (from {forgeIdHits.Count(h => h.parsedElemId == 0)} external hits)");
        int fpdNamed = state.ForgeParamDefs.Values.Count(d => d.DisplayName != null);
        diag?.WriteLine($"  Param defs with name: {fpdNamed}/{state.ForgeParamDefs.Count}");

        // Method 4: Parse Caption from ParamElem record bodies (for bodies > 87 bytes)
        int bodyCaption = 0;
        foreach (var eid in state.ElemTable.Keys)
        {
            if (!state.IsParameterElement(eid)) continue;
            if (state.ForgeParamDefs.TryGetValue(eid, out var ex4) && ex4.DisplayName != null) continue;
            if (!state.Records.TryGetValue(eid, out var rec)) continue;
            var body = rec.Body.Span;
            if (body.Length <= 87) continue; // minimal body has no strings

            for (int j = 10; j + 40 <= body.Length; j++)
            {
                if (body[j] != 0x61 || body[j + 1] != 0x00) continue; // 'a\0'
                if (j + 4 >= body.Length || body[j + 2] != 0x75 || body[j + 3] != 0x00) continue;
                var fsb = new System.Text.StringBuilder();
                for (int k = 0; j + k * 2 + 1 < body.Length; k++)
                {
                    byte lo = body[j + k * 2], hi = body[j + k * 2 + 1];
                    if (hi != 0 || lo < 0x20 || lo > 0x7E) break;
                    fsb.Append((char)lo);
                    if (fsb.Length > 200) break;
                }
                string fid = fsb.ToString();
                if (!fid.StartsWith("autodesk.parameter.")) continue;

                int forgeOff = j;
                for (int back = forgeOff - 2; back >= Math.Max(0, forgeOff - 500); back--)
                {
                    if (back + 4 > body.Length) continue;
                    uint capLen = BitConverter.ToUInt32(body[back..]);
                    if (capLen < 1 || capLen > 200) continue;
                    int capEnd = back + 4 + (int)capLen * 2;
                    int gap = forgeOff - capEnd;
                    if (gap < -6 || gap > 10) continue; // allow slight overlap for len field
                    // Try len field at different offsets
                    for (int lenTry = -3; lenTry <= 0; lenTry++)
                    {
                        int tryBack = back + lenTry;
                        if (tryBack < 0 || tryBack + 4 > body.Length) continue;
                        uint tryLen = BitConverter.ToUInt32(body[tryBack..]);
                        if (tryLen < 1 || tryLen > 200) continue;
                        int tryEnd = tryBack + 4 + (int)tryLen * 2;
                        int tryGap = forgeOff - tryEnd;
                        if (tryGap < 0 || tryGap > 10) continue;
                        capLen = tryLen;
                        back = tryBack;
                        break;
                    }
                    capEnd = back + 4 + (int)capLen * 2;
                    if (forgeOff - capEnd < 0 || forgeOff - capEnd > 10) continue;

                    var cSb = new System.Text.StringBuilder();
                    bool cValid = true, hasPrint = false;
                    for (int k = 0; k < (int)capLen && cValid; k++)
                    {
                        byte lo = body[back + 4 + k * 2], hi = body[back + 4 + k * 2 + 1];
                        if (hi == 0x04) { cSb.Append((char)(0x0400 | lo)); hasPrint = true; }
                        else if (hi == 0x20) { cSb.Append((char)(0x2000 | lo)); hasPrint = true; }
                        else if (hi == 0x00 && lo >= 0x20 && lo < 0x7F) { cSb.Append((char)lo); if (char.IsLetterOrDigit((char)lo)) hasPrint = true; }
                        else { cValid = false; }
                    }
                    if (!cValid || !hasPrint) continue;
                    string caption = cSb.ToString().Trim();
                    if (caption.Length > 0 && (caption[0] == '\u2026' || caption[0] == '&')) caption = caption[1..];
                    if (caption.Length < 1 || caption.StartsWith("autodesk.")) continue;

                    state.ForgeParamDefs[eid] = (fid, caption);
                    bodyCaption++;
                    break;
                }
                break;
            }
        }
        diag?.WriteLine($"  Body caption scan: {bodyCaption} names from record bodies");

        // ForgeIds in 0x0725 blocks belong to specific families: each 0x0725 block lists the ForgeIds of its family's parameters.
        // Match the block's elemId to its family, then to the document ParamElem elements with the same FamId, and pair
        // ForgeIds with ParamElems by their order within the family.
        if (state.Records.Count > 0 && forgeIdToCaption.Count > 0)
        {
            // Non-record chunks were scanned in partition order. Later blocks for an owner still win.
            var familyForgeIds = new Dictionary<uint, List<string>>();
            foreach (var matches in familyForgeIdsByChunk)
            {
                if (matches == null) continue;
                foreach (var (owner, forgeIds) in matches) familyForgeIds[owner] = forgeIds;
            }

            // For each family (0x0725 block owner), find the document ParamElems with the same owner/family ref:
            // the block's References should include the ParamElem IDs.
            int cdrMapped = 0;
            foreach (var (famBlockEid, forgeList) in familyForgeIds)
            {
                if (!state.Records.TryGetValue(famBlockEid, out var famRec)) continue;
                // Collect references with one validated own ParamElem root.
                var paramElemRefs = new List<uint>();
                foreach (var refId in famRec.References)
                {
                    if (state.IsParameterElement(refId))
                        paramElemRefs.Add(refId);
                }
                if (paramElemRefs.Count == 0) continue;

                // Pair forgeList[i] with paramElemRefs[i] by order. ForgeIds contain family-internal IDs, ParamElems are document IDs.
                // If the counts match this is a direct mapping; otherwise family ForgeIds are sorted by internal ID, so extract the
                // internal ID from each ForgeId, sort, and pair with the sorted paramElemRefs.
                var familyPairs = new List<(uint internalId, string forgeId)>();
                foreach (var fid in forgeList)
                {
                    var idPart = fid.Split("family:").LastOrDefault()?.Split('-').FirstOrDefault();
                    if (idPart != null && uint.TryParse(idPart, out uint intId))
                        familyPairs.Add((intId, fid));
                }
                familyPairs.Sort((a, b) => a.internalId.CompareTo(b.internalId));
                var sortedParamElems = paramElemRefs.OrderBy(id => id).ToList();

                if (familyPairs.Count > 0 && sortedParamElems.Count > 0)
                    diag?.WriteLine($"    famBlock={famBlockEid}: {familyPairs.Count} ForgeIds, {sortedParamElems.Count} ParamElem refs");
                if (familyPairs.Count == sortedParamElems.Count && familyPairs.Count > 0)
                {
                    // Perfect match: pair by sorted order
                    for (int k = 0; k < familyPairs.Count; k++)
                    {
                        uint docEid = sortedParamElems[k];
                        string fid = familyPairs[k].forgeId;
                        if (state.ForgeParamDefs.TryGetValue(docEid, out var ex5) && ex5.DisplayName != null) continue;
                        if (forgeIdToCaption.TryGetValue(fid, out var cap))
                        {
                            state.ForgeParamDefs[docEid] = (fid, cap);
                            cdrMapped++;
                        }
                    }
                }
            }
            if (cdrMapped > 0) diag?.WriteLine($"  0x0725 family to ParamElem pairing: {cdrMapped} names");
        }
        Array.Clear(familyForgeIdsByChunk);

        void ApplyWallFunctions()
        {
            // Keep the original non-record-before-record priority, regardless of scan scheduling.
            Apply(nonRecord: true);
            Apply(nonRecord: false);
            Array.Clear(wallFunctionsByChunk);

            void Apply(bool nonRecord)
            {
                for (int i = 0; i < wallFunctionsByChunk.Length; i++)
                {
                    if (wallFunctionsByChunk[i] is not { } matches || isNonRecordChunk[i] != nonRecord) continue;
                    foreach (var (id, function) in matches)
                        if (state.AllKnownIds.Contains(id)) state.WallTypeFunctions.TryAdd(id, function);
                }
            }
        }

        // A file with its own schema stores the caption of every parameter definition: it names the parameter, where the
        // scans above can take another string stored beside it (the type id) for the name.
        // It stores the GUID of a shared parameter too; the scans find it after a sentinel that 64-bit ids move.
        if (state.ReadsOwnLayout && userParameters != null)
        {
            state.ParamDefGuids.Clear();
            foreach (var (definitionId, definition) in userParameters.Definitions)
            {
                if (definitionId <= 0) continue;
                if (definition.SharedGuid is { } sharedGuid)
                    state.ParamDefGuids[(uint)definitionId] = sharedGuid;
                if (!string.IsNullOrWhiteSpace(definition.Caption))
                    state.ForgeParamDefs[(uint)definitionId] = (state.ForgeParamDefs.GetValueOrDefault((uint)definitionId).ForgeId ?? "",
                        StringScanner.NormalizeParamName(definition.Caption));
            }
        }

        FramedElementTypes? retainedTypes = null;
        using var locationLog = releasePartitions && diag != null ? new StringWriter(diag.FormatProvider) : null;
        (ActiveProjectLocation? Location, double[]? Transform) ReadLocation(TextWriter? writer)
        {
            var location = ResolveActiveProjectLocation(state, writer);
            return (location, location?.SharedTransform ?? FindSharedTransform(
                state.Chunks, state.BasePointCoordinates, state.Records, writer));
        }
        var earlyLocation = releasePartitions ? ReadLocation(locationLog) : default;
        if (diag != null)
        {
            int withFields = 0, compact = 0;
            long fields = 0;
            foreach (var native in state.NativeParams.Values)
            {
                if (native.Fields.Count == 0) continue;
                withFields++;
                fields += native.Fields.Count;
                if (native.Fields.IsCompact) compact++;
            }
            diag.WriteLine($"Named fields of the stored records: {withFields} records, {fields} fields; "
                + $"{compact} records share {state.NativeFieldLayouts.Count} key layouts, {withFields - compact} keep a dictionary");
        }
        // The blocks are all decoded and the streams their bytes lie in are still held.
        if (state.UndrawnFaces != null) ElementBuilder.ChooseUndrawnFaces(state, elemTableIsExact);
        bool hasTypeSchema = false;
        if (releasePartitions)
        {
            ApplyWallFunctions();
            // The schema the type references are read by without the release: the file's own one when it has one.
            if (fileStreamsReleased)
            {
                hasTypeSchema = true;
                retainedTypes = typesOfTheFileStreams;
            }
            else if ((wideSchema?.Document ?? TfSchemaReader.Read(root)) is { } schema)
            {
                hasTypeSchema = true;
                retainedTypes = FramedElementTypes.Prepare(schema, EntitySchemaReader.Read(root, schema), framedStreams,
                    state, routing.UnroutedTypePartitions, !_options.ResolveCurrentCopies);
            }

            foreach (var record in state.Records.Values) record.Body = default;
            state.RecordChunks = [];
            state.NonRecordChunks = [];
            state.LegacyRecordRanges = null;
            chunks.Clear();
            ReleaseStreams(partitionStreams, framedStreams);
            // After a rewrite these are the frames of the rewritten streams, a list of their own.
            ReleaseStreams(null, readFrames);
            state.FramedPartitions = null;
            state.PartitionChunkCount = 0;
        }

        progress?.Report(new("build-model"));
        bool traceBuild = OperatingSystem.IsBrowser() || Environment.GetEnvironmentVariable("RVTIO_TRACE_MODEL_BUILD") == "1";
        long buildStart = traceBuild ? Stopwatch.GetTimestamp() : 0;
        LogPhase("Building output");
        LogPropertyStep("parameter bodies, families and output preparation");
        var rvtInfo = new RevitFileInfo
        {
            ElemTableIsExact = elemTableIsExact,
            GeometryUndecoded = state.WideSchema != null,
            ExportGeometryArchive = _options.ArchiveExportGeometry,
            WideLayoutNotRewritten = state.WideSchema != null && !state.R22View,
            SourceSchemaSceneGeometry = state.ReadSourceSceneGeometry && state.GrepBlocks.Count != 0,
            Metadata = new FileMetadata
            {
                StreamVersion = fileMetadata.GetValueOrDefault("StreamVersion"),
                RevitVersion = fileMetadata.GetValueOrDefault("RevitVersion"),
                Build = fileMetadata.GetValueOrDefault("Build"),
                LastSavePath = fileMetadata.GetValueOrDefault("LastSavePath"),
                SavedLocale = fileMetadata.GetValueOrDefault("Locale when saved"),
                PreviewImage = previewBase64,
                PreviewImageMimeType = previewMime,
            },
            ProjectInfo = new ProjectInfo
            {
                Name = projectInfo.GetValueOrDefault("Name"),
                Number = projectInfo.GetValueOrDefault("Number"),
                Client = projectInfo.GetValueOrDefault("Client"),
                Address = projectInfo.GetValueOrDefault("Address"),
                Status = projectInfo.GetValueOrDefault("Status"),
                IssueDate = projectInfo.GetValueOrDefault("IssueDate"),
                Title = projectInfo.GetValueOrDefault("Title"),
                RevitVersion = projectInfo.GetValueOrDefault("RevitVersion"),
                Author = projectInfo.GetValueOrDefault("Author"),
                BuildingName = projectInfo.GetValueOrDefault("BuildingName"),
                OrganizationName = projectInfo.GetValueOrDefault("OrganizationName"),
            },
            TransmissionData = transmissionData,
        };

        diag?.WriteLine($"Family symbol type-level extraction: {state.FamilySymbolBlockDoubles.Count} symbols with doubles, {state.FamilySymbolBlockStrings.Count} with strings");
        diag?.WriteLine($"Family complex cutters: {state.FamilyCutGreps.Count} symbols, " +
            $"{state.FamilyCutGreps.Values.Sum(cut => cut.Faces.Count)} faces, " +
            $"{state.FamilyCutGreps.Values.Sum(cut => cut.Solids.Count(solid => solid.IsClosed))} closed solids");
        // Remap instance ElemParamStrings keys via the family symbol's 0x725 mapping table.
        // Binary 0x702 blocks store values keyed by family-local "bin paramKeys"; the actual
        // project param def IDs come from the family symbol's parameter linked-list.
        RemapInstanceParamKeys(state, diag);

        PropagateWallWidths(state, diag);
        ApplyExactInstancePlacements(state);
        ElementBuilder.DropCurvesOfOtherClasses(state);
        state.ArchiveElementValues();
        ElementBuilder.CompactSceneNameCandidates(state);

        LogPhase("Parameter keys remapped");
        if (!releasePartitions) ApplyWallFunctions();
        state.KeepKnownScheduleRefs();

        // of the releases other than 2022 a file lists the elements of its element table only (the record and stream heuristics
        // also find ids of the loaded families' own documents); a family in the 2022 layout, none of whose ids needs more than 32 bits, builds the others apart
        var extraRecordIds = new List<uint>();
        if (state.BuildsRecordsOutsideTheTable)
            foreach (uint id in state.Records.Keys)
                if (!state.ElemTable.ContainsKey(id)) extraRecordIds.Add(id);

        // GRep blocks discovered by the stream walk / targeted scan that no index knows:
        // real geometry whose Record/ElemTable entries sit in unrecoverable stream members
        // (e.g. heavy slabs with thousands of reference triangles were entirely absent).
        // Referenced family symbols are retained as block-only definition elements. They
        // are not exported as standalone IFC products, but callers need their geometry to
        // resolve GeometryData.Instances without reaching into parser internals.
        if (state.WideSchema == null || state.R22View || state.ReadSourceSceneGeometry)
        {
            var referencedSyms = state.GrepBlocks.ReferencedSymbols().ToHashSet();
            foreach (uint id in state.GrepBlocks.BlockOnlyCandidates(referencedSyms))
                if (!state.ElemTable.ContainsKey(id) && !state.Records.ContainsKey(id))
                    state.BlockOnlyIds.Add(id);
        }
        // FamilySymbol.m_complexCutGeoms can be the only decoded block for a definition.
        // Keep that definition in the model so an instance's exact serialized SymbolId can
        // resolve the cutter without relying on category/name/reference inference.
        foreach (uint familySymbolId in state.FamilyCutGreps.Keys)
            if (!state.ElemTable.ContainsKey(familySymbolId)
                && !state.Records.ContainsKey(familySymbolId))
                state.BlockOnlyIds.Add(familySymbolId);
        foreach (uint familySymbolId in state.FamilyCutLoops.Keys)
            if (!state.ElemTable.ContainsKey(familySymbolId)
                && !state.Records.ContainsKey(familySymbolId))
                state.BlockOnlyIds.Add(familySymbolId);

        if (releasePartitions && state.PartitionScratch != null)
        {
            state.ReleaseUnusedWalkRows();
            FramedElementTypes.KeepRootAnswers(retainedTypes, state);
        }

        long elementJobs = (long)state.ElemTable.Count + extraRecordIds.Count + state.BlockOnlyIds.Count;
        long elementsBuilt = 0;
        int archivedElements = 0;
        var archiveGeometry = _options.ArchiveSceneGeometry ?? _options.ArchiveExportGeometry;
        bool measureHostSolids = _options.ReadSceneHostQuantities;
        var archiveParameters = _options.ArchiveSceneParameters;
        long geometryArchiveTicks = 0;
        long parameterArchiveTicks = 0;
        var familyContent = state.FamilyDocumentElements;
        bool buildProjectDependencies = projectElementsOnly && elemTableIsExact
            && (extraRecordIds.Count > 0 || familyContent is { Count: > 0 });
        HashSet<int>? archivedParameterReferences = buildProjectDependencies && archiveParameters != null ? [] : null;
        var buildClock = progress == null ? null : System.Diagnostics.Stopwatch.StartNew();
        if (elementJobs > 0) progress?.Report(new("build-model", 0, elementJobs));

        // Nothing but the walk over the references of the elements and the repair of the wall functions asks for the record of a
        // built element of the table: with both noted here it goes at once, and the elements take the place of the records.
        var wallFunctionFallbacks = archivedParameterReferences != null && releasePartitions && state.PartitionScratch != null
            && ElementBuilder.SymbolDiagPath == null && CaptureRecordWalk == null ? new HashSet<uint>() : null;
        uint recordOwner = 0;
        bool keepRecord = false;
        Action<long> noteReference = id =>
        {
            if (id > int.MaxValue) keepRecord = true;
            else if (id > 0 && NeedsProjectReference(state, (uint)id, recordOwner)) archivedParameterReferences!.Add((int)id);
        };

        void ReleaseRecord(Element element)
        {
            uint id = (uint)element.Id;
            if (element.Id <= 0 || !state.ElemTable.ContainsKey(id) || familyContent?.ContainsKey(id) == true
                || !state.Records.TryGetValue(id, out var record)
                // The slabs built after it ask for its elevation (ParsingState.ProjectBasePointElevation).
                || record.CategoryId == (int)BuiltIns.BuiltInCategory.OST_ProjectBasePoint) return;
            recordOwner = id;
            keepRecord = false;
            record.VisitProjectReferences(noteReference);
            if (keepRecord) return;
            if (ElementBuilder.HasWallFunctionBodyFallback(record)) wallFunctionFallbacks!.Add(id);
            state.Records.Remove(id);
        }

        void ArchiveBuiltElement(Element element)
        {
            long geometryStart = traceBuild ? Stopwatch.GetTimestamp() : 0;
            // The scene's quantities come from the faces, which are at hand until the element is archived.
            if (measureHostSolids && archiveGeometry != null)
            {
                ElementBuilder.ReadMediumVolume(element, state);
                ElementBuilder.MeasureHostSolids(element, state);
            }
            archiveGeometry?.Invoke(element);
            long parameterStart = traceBuild ? Stopwatch.GetTimestamp() : 0;
            if (archivedParameterReferences != null)
            {
                CollectParameterReferences(state, element, archivedParameterReferences);
                if (wallFunctionFallbacks != null) ReleaseRecord(element);
            }
            archiveParameters?.Invoke(element);
            if (traceBuild)
            {
                geometryArchiveTicks += parameterStart - geometryStart;
                parameterArchiveTicks += Stopwatch.GetTimestamp() - parameterStart;
            }
        }

        void ArchiveBuiltElements(List<Element> elements, ref int archived)
        {
            if (archiveGeometry != null || archiveParameters != null)
                while (archived < elements.Count)
                    ArchiveBuiltElement(elements[archived++]);
        }

        void ReportElementBuilt()
        {
            if (buildClock == null) return;
            if (++elementsBuilt == elementJobs || buildClock.ElapsedMilliseconds >= 500)
            {
                progress!.Report(new("build-model", elementsBuilt, elementJobs));
                buildClock.Restart();
            }
        }

        void ElementBuilt()
        {
            ArchiveBuiltElements(rvtInfo.Elements, ref archivedElements);
            ReportElementBuilt();
        }

        if (state.PartitionScratch == null) state.SymbolPlacementGeometry = new(ReferenceEqualityComparer.Instance);
        else state.ScratchSymbolPlacementGeometry = ElementBuilder.CacheScratchSymbolGeometry(state.SeparateFacesWithDistinctOpenings);
        if (archiveGeometry != null && state.ScratchSymbolPlacementGeometry is { } scratchPlacement)
        {
            state.GrepBlocks.BeginFinePlacementCache(scratchPlacement);
            if (state.ShareEqualVertices) state.ScratchPlacementCorners = new();
        }
        state.ReaderParameterDefinitions = ElementBuilder.ReaderParameterDefinitions(state);
        Action? onElementBuilt = archiveGeometry != null || archiveParameters != null || progress != null ? ElementBuilt : null;
        var tableTiming = traceBuild && onElementBuilt != null ? new ElementBuilder.TableElementTiming() : null;
        long tableStart = traceBuild ? Stopwatch.GetTimestamp() : 0;
        var tableEntries = TableEntriesInIdOrder(state.ElemTable, familyContent);
        if (state.ReadSourceSceneGeometry && (state.GrepBlocks.SceneMeshFactsOnly
            || (state.WideSchema != null && _options.ArchiveExportGeometry != null && state.PartitionScratch != null)))
        {
            var elements = BuildSourceSceneTable(tableEntries, state, tableTiming, element =>
            {
                ArchiveBuiltElement(element);
                ReportElementBuilt();
            });
            rvtInfo.Elements.AddRange(elements);
            archivedElements = rvtInfo.Elements.Count;
        }
        else
            BuildOrderedElements(tableEntries.Length, rvtInfo.Elements, (index, parameterIds) =>
            {
                var entry = tableEntries[index];
                return ElementBuilder.CreateElemTableElement(entry.Key, entry.Value, state, parameterIds, tableTiming);
            }, onElementBuilt);
        LogPhase("Elements built");
        long discoveredStart = traceBuild ? Stopwatch.GetTimestamp() : 0;
        if (tableTiming is { Count: > 0 } timing)
            Console.WriteLine($"IOExtend element table: {timing.Count} records, geometry on {timing.GeometryCount}, "
                + $"identity {ElapsedMilliseconds(0, timing.Identity)} ms, record parameters {ElapsedMilliseconds(0, timing.RecordParameters)} ms, "
                + $"geometry reads {ElapsedMilliseconds(0, timing.GeometryRead)} ms, geometry placement {ElapsedMilliseconds(0, timing.GeometryPlacement)} ms, "
                + $"values and computed fields {ElapsedMilliseconds(0, timing.ValueParameters)} ms, transforms and attachments {ElapsedMilliseconds(0, timing.TransformsAndAttachments)} ms");
        HashSet<uint>? leftOut = null;
        if (buildProjectDependencies)
        {
            // Only the dependency waves are built, each in ID order. The remaining
            // records are a membership set and need neither a sort nor a second list.
            if (familyContent != null) extraRecordIds.AddRange(familyContent.Keys);
            leftOut = BuildReferredToOutsideTheTable(state, rvtInfo.Elements, extraRecordIds, ids =>
            {
                var built = new List<Element>();
                int archived = 0;
                void DiscoveredElementBuilt()
                {
                    ArchiveBuiltElements(built, ref archived);
                    ReportElementBuilt();
                }
                BuildOrderedElements(ids.Count, built, (index, parameterIds) =>
                {
                    uint id = ids[index];
                    return state.ElemTable.TryGetValue(id, out uint row)
                        ? ElementBuilder.CreateElemTableElement(id, row, state, parameterIds)
                        : ElementBuilder.CreateDiscoveredElement(id, state, parameterIds);
                }, onElementBuilt is null ? null : DiscoveredElementBuilt);
                return built;
            }, archivedParameterReferences);
            if (state.RecordsNotReferredTo is { } undecoded)
                state.BuiltWithoutDecodedGeometry = undecoded.Count(id => !leftOut.Contains(id));
            archivedParameterReferences = null;
            archivedElements = rvtInfo.Elements.Count;
            elementJobs -= leftOut.Count;
            progress?.Report(new("build-model", elementsBuilt, elementJobs));
        }
        else
        {
            IntegerSort.Sort(extraRecordIds);
            // The elements of a family rewritten into the 2022 layout stay apart from the listed ones; their archive follows their own list.
            var discovered = state.RewrittenFamily ? rvtInfo.LoadedFamilyElements = [] : rvtInfo.Elements;
            int archivedDiscovered = 0;
            void DiscoveredBuilt()
            {
                ArchiveBuiltElements(discovered, ref archivedDiscovered);
                ReportElementBuilt();
            }
            BuildOrderedElements(extraRecordIds.Count, discovered,
                (index, parameterIds) => ElementBuilder.CreateDiscoveredElement(extraRecordIds[index], state, parameterIds),
                onElementBuilt is null ? null : ReferenceEquals(discovered, rvtInfo.Elements) ? onElementBuilt : DiscoveredBuilt);
        }
        LogPhase("Discovered elements built");

        long blockOnlyStart = traceBuild ? Stopwatch.GetTimestamp() : 0;
        var parameterIds = new HashSet<int>();
        foreach (var bid in state.BlockOnlyIds)
        {
            ElementBuilder.BuildBlockOnlyElement(bid, state, rvtInfo, parameterIds);
            ElementBuilt();
        }
        state.GrepBlocks.EndFinePlacementCache(report: progress != null);
        // A read that archives no geometry measures after finalization, when the decoded blocks may be gone.
        if (measureHostSolids && archiveGeometry == null)
            foreach (var element in rvtInfo.Elements) ElementBuilder.ReadMediumVolume(element, state);
        // A caller of the public option keeps only the model, so the state of the read goes at its last reader. The Compact JSON
        // export and the command line tool read the state after the read and keep all of it.
        bool releaseReaderState = _options.ReleasePartitions && !ReleaseExportPartitions;
        if (leftOut != null)
        {
            // Nothing reads the decoded geometry of an element that was not built.
            foreach (uint id in leftOut) state.GrepBlocks.Remove(id);
            if (releaseReaderState)
            {
                int dropped = ReleaseRecordsLeftOut(state, leftOut, rvtInfo.Elements);
                diag?.WriteLine($"Records not built: {leftOut.Count}, parsed parameters dropped for {dropped}");
            }
        }
        if (releasePartitions) state.ElemScanStrings = [];
        // The faces left to demand are built again from their own blocks alone: the state of the read is not held for them.
        state.PlacedFaces?.Detach(state);
        if (state.UndrawnFaces is { } undrawn)
        {
            // Each element holds the bytes of its own block; those copied for an element that was not built go here.
            undrawn.Blocks.Clear();
            undrawn.NeverDrawn = null;
            diag?.WriteLine($"Faces of elements that are never drawn left to demand: {undrawn.Left.Value} elements, {undrawn.LeftFaces.Value} faces; "
                + $"blocks left to demand: {undrawn.BlocksLeft.Value}, of them as soon as decoded: {undrawn.BlocksLeftAtDecode.Value}; "
                + $"geometries made for them and not taken: {undrawn.Prebuilt.Count}");
            undrawn.Prebuilt.Clear();
        }
        if (releaseReaderState)
        {
            // Only the construction of the elements above reads these maps of one entry per element.
            state.ElemBipDoubles.Clear();
            state.ElemBipDoubles.TrimExcess();
            state.ElemBipInts.Clear();
            state.ElemBipInts.TrimExcess();
            state.ElemParamStrings.Clear();
            state.ElemParamStrings.TrimExcess();
            state.ElemBaseFields.Clear();
            state.ElemBaseFields.TrimExcess();
            // The final quantity pass uses decoded blocks for a full model.
            if (!_options.DetailLevelQuantities && !state.ReadSourceSceneGeometry)
            {
                state.SymbolPlacementGeometry = null;
                state.ReleaseDecodedGeometry();
            }
        }

        diag?.WriteLine($"Wall type functions: {state.WallTypeFunctions.Count} entries");

        LogPhase("Block-only elements built");
        if (traceBuild)
        {
            Console.WriteLine($"IOExtend model build: preparation {ElapsedMilliseconds(buildStart, tableStart)} ms, "
                + $"table {ElapsedMilliseconds(tableStart, discoveredStart)} ms, discovered {ElapsedMilliseconds(discoveredStart, blockOnlyStart)} ms, "
                + $"block-only {ElapsedMilliseconds(blockOnlyStart, Stopwatch.GetTimestamp())} ms, "
                + $"geometry archive {ElapsedMilliseconds(0, geometryArchiveTicks)} ms, parameter archive {ElapsedMilliseconds(0, parameterArchiveTicks)} ms");
        }

        static long ElapsedMilliseconds(long start, long end) => (long)Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
        // BasicFileInfo "Worksharing: Not enabled | Local | Central"; any other text is not decided.
        rvtInfo.SerializedIsWorkshared = fileMetadata.GetValueOrDefault("Worksharing") switch
        {
            "Not enabled" => false,
            "Local" or "Central" => true,
            _ => null,
        };
        // The elements of a loaded family are post-processed after the listed ones and still read the header categories of the
        // record walk, so these inputs go after them.
        bool releaseBuildInputs = archiveGeometry != null;
        if (releaseBuildInputs && rvtInfo.LoadedFamilyElements == null)
        {
            state.ReleaseElementBuildInputs();
            releaseBuildInputs = false;
        }
        // Every element is built. A read in scratch keeps no state after it returns, so the tables of the record walk go now,
        // instead of living through the finalization: the project location, the one later reader of the records, is read first.
        bool releaseRecordWalkTables = state.PartitionScratch != null && rvtInfo.LoadedFamilyElements == null
            && ElementBuilder.SymbolDiagPath == null;
        using var recordLocationLog = releaseRecordWalkTables && !releasePartitions && diag != null
            ? new StringWriter(diag.FormatProvider) : null;
        CaptureRecordWalk?.Invoke(state);
        if (releaseRecordWalkTables)
        {
            if (!releasePartitions) earlyLocation = ReadLocation(recordLocationLog);
            state.ReleaseRecordWalkTables(wallFunctionFallbacks);
        }
        const int finalizationPasses = 7;
        int completedFinalizationPasses = 0;
        progress?.Report(new("finalize-model", completedFinalizationPasses, finalizationPasses));
        Action? finalizationProgress = progress == null ? null : () =>
            progress.Report(new("finalize-model", ++completedFinalizationPasses, finalizationPasses));
        var elementsById = ElementBuilder.PostProcess(rvtInfo, state, diag,
            releaseExportData: releasePartitions, releaseDecodedGeometry: releaseReaderState,
            detailLevelQuantities: _options.DetailLevelQuantities, passCompleted: finalizationProgress,
            sceneOnly: _options.SceneOnly);
        if (measureHostSolids && archiveGeometry == null)
            foreach (var element in rvtInfo.Elements) ElementBuilder.MeasureHostSolids(element, state);
        // The elements of the loaded families are processed among themselves, after the listed ones: they get what the family
        // types are computed from (whether a form is visible, say), and the rules over all elements do not see them with the rest.
        if (rvtInfo.LoadedFamilyElements is { } loaded)
            ElementBuilder.PostProcess(new RevitFileInfo { Metadata = rvtInfo.Metadata, Elements = [.. loaded] }, state,
                detailLevelQuantities: false);
        if (releaseBuildInputs)
            state.ReleaseElementBuildInputs();
        // These records only print output reads (the plan symbols of a device, an annotation or a spot coordinate).
        if (state.CollectPrintGraphics)
        {
            ReadFamilyAnnotations(rvtInfo, state, readFrames);
            ReadSpanDirectionLegends(rvtInfo, state, readFrames, root);
            ReadCircularAnnotations(rvtInfo, state, readFrames);
            ReadDraftingAnnotationSymbols(rvtInfo, state);
            ReadDeviceSymbols(rvtInfo, state);
            ReadSpotCoordinates(rvtInfo, state);
        }
        state.ReaderParameterDefinitions = null;
        state.SymbolPlacementGeometry = null;
        state.ScratchSymbolPlacementGeometry = null;
        state.ScratchPlacementCorners = null;
        finalizationProgress?.Invoke();
        if (state.PartitionScratch != null)
        {
            // Geometry and its cutters have been resolved into the elements. A scratch-backed
            // read does not retain ParsingState for diagnostics after it returns.
            state.GrepBlocks.ReportArchive();
            state.GrepBlocks.Clear();
            state.FamilyCutGreps.Clear();
        }
        if (state.GridAxes is { } axes)
        {
            rvtInfo.CurvedGridAxes = axes.Paths;
            rvtInfo.GridChainMemberIds = axes.Members;
        }
        LogPhase("Post-processed");
        ElementBuilder.ApplyValidatedStairComponentTypeNames(rvtInfo.Elements, state, elementsById);
        ElementBuilder.ApplyValidatedCorniceTypeNames(rvtInfo.Elements, state, elementsById);
        ElementBuilder.ApplyValidatedDuctTypeNames(rvtInfo.Elements, state, elementsById);
        ElementBuilder.ApplyValidatedMepTypeNames(rvtInfo.Elements, state, elementsById);
        ElementBuilder.ApplyMepCurveTypeLinks(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"MEP curve types: occurrences with an exact type link={rvtInfo.Elements.Count(e => e.SerializedMepCurveTypeId != null)}, "
            + $"link differs from the general type={rvtInfo.Elements.Count(e => e.SerializedMepCurveTypeId != null && e.SerializedMepCurveTypeId != e.FamilyTypeId)}, "
            + $"types with an own name={rvtInfo.Elements.Count(e => e.ValidatedMepTypeName != null)}");
        string? systemFamilyLocale = _options.SystemFamilyNameLocale ?? rvtInfo.Metadata.SavedLocale;
        var systemFamilyNames = Lookup.RevitSystemFamilyNames.Load(rvtInfo.Metadata.RevitVersion, systemFamilyLocale);
        // an earlier release has no embedded names: its table holds the English names of the system families the reader names itself (curtain
        // wall, walls, roofs, ceilings, railings, slabs, stairs and their runs, stringers and carriages, MEP curves), and only the type roots
        // of those families read them; the MEP curve names follow the locale in effect, the others only a locale a profile requests, so a
        // reader without a requested locale (the legacy profile) is unchanged
        var familyNames = systemFamilyNames
            ?? Lookup.RevitSystemFamilyNames.LoadPreviousReleaseFamilies(rvtInfo.Metadata.RevitVersion, systemFamilyLocale, _options.SystemFamilyNameLocale);
        int systemFamilyTypes = ElementBuilder.ApplyValidatedSystemFamilyNames(rvtInfo.Elements, state, familyNames, elementsById);
        ReadCompactLookupText(rvtInfo);
        ElementBuilder.ApplyValidatedStairOccurrenceNames(rvtInfo.Elements, familyNames, elementsById);
        ElementBuilder.ApplyHostLabels(rvtInfo, systemFamilyNames, state.ElemClassIdx, elementsById, archiveParameters,
            useStoredLevelHosts: _options.SceneOnly && state.ReadSourceSceneGeometry && state.WideSchema != null);
        ElementBuilder.ApplyWorkPlaneLabels(rvtInfo, systemFamilyNames, elementsById, archiveParameters);
        ElementBuilder.ApplyColumnLocationMarks(rvtInfo, state.OwnDocumentUnitOptions?.Value, state.ElemClassIdx, state.SourceGridLines);
        ElementBuilder.ApplyMepSystemParams(rvtInfo, state, systemFamilyNames);
        if (!_options.SceneOnly)
        {
            ElementBuilder.ApplyConnectorGraph(rvtInfo, state);
            ElementBuilder.ApplyMechanicalDuctTaps(rvtInfo.Elements, state, elementsById);
        }
        ElementBuilder.ApplyStairNameParameterScopes(rvtInfo.Elements, state, elementsById);
        finalizationProgress?.Invoke();
        diag?.WriteLine($"System family names: locale={rvtInfo.Metadata.SavedLocale ?? "?"}, " +
            $"resources={(systemFamilyNames != null ? "loaded" : "unavailable")}, types={systemFamilyTypes}");
        LogPhase("Names and parameters applied");
        int wallTopAttachments = ElementBuilder.ApplyWallJoinedToTop(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"Wall top attachment: roots={state.WallJoinedToTop.Count}, "
            + $"duplicate={state.WallJoinedToTop.Values.Count(v => v.BlockCount != 1)}, "
            + $"unread={state.WallJoinedToTop.Values.Count(v => v.BlockCount == 1 && v.JoinedToTop == null)}, "
            + $"top={state.WallJoinedToTop.Values.Count(v => v.BlockCount == 1 && v.JoinedToTop == true)}, "
            + $"walls={wallTopAttachments}");
        int wallEndJoins = ElementBuilder.ApplyWallEndJoins(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"Wall end joins: roots={state.WallEndJoins.Count}, "
            + $"duplicate={state.WallEndJoins.Values.Count(v => v.BlockCount != 1)}, "
            + $"unread={state.WallEndJoins.Values.Count(v => v.BlockCount == 1 && v.Joins == null)}, walls={wallEndJoins}"
            + (state.WallEndJoinFailures.Count > 0
                ? "; unread by reason: " + string.Join(", ", state.WallEndJoinFailures
                    .OrderByDescending(entry => entry.Value).Take(8).Select(entry => $"{entry.Key}={entry.Value}"))
                : ""));
        var (namedMaterials, ceilingTypes) = ElementBuilder.ApplyCeilingFinishSource(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"Ceiling finish source: materials={namedMaterials}/{state.MaterialNames.Count}, "
            + $"ceiling types={ceilingTypes}/{state.CeilingCompoundStructureLayerSource.Count}");
        int hostLayerTypes = ElementBuilder.ApplyHostTypeCompoundStructures(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"Host type compound structures: types={hostLayerTypes}/{state.HostTypeCompoundStructures.Count}");
        int ceilingThicknessTypes = ElementBuilder.ApplyCompoundCeilingTypeThickness(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"Own computed ceiling thickness: types={ceilingThicknessTypes}/{state.CompoundCeilingTypeThicknessFeet.Count}");
        int wallThicknessOccurrences = ElementBuilder.ApplyBasicWallTypeThickness(rvtInfo.Elements, state, elementsById);
        diag?.WriteLine($"Own computed wall thickness: occurrences={wallThicknessOccurrences}/{state.BasicWallTypeThicknessFeet.Count}");
        rvtInfo.SerializedDocumentGuid = state.DocumentDetachGuid;
        ReadCompactFormatSettings(rvtInfo, state);
        var lengthOptions = state.OwnDocumentLengthUnitOptions(out string? lengthUnitIssue);
        rvtInfo.SerializedLengthUnit = state.WideLengthUnit
            ?? (lengthOptions == null ? null : ProjectLengthUnits.StoredLengthUnit(lengthOptions.Value, out lengthUnitIssue));
        if (rvtInfo.SerializedLengthUnit == null)
            rvtInfo.SerializedLengthUnitIssue = state.WideLengthUnitIssue ?? lengthUnitIssue;
        if (releasePartitions)
        {
            int typeLinks = retainedTypes?.Apply(state, rvtInfo.Elements, routing.UnroutedTypePartitions, !_options.ResolveCurrentCopies) ?? 0;
            if (hasTypeSchema) diag?.WriteLine($"Framed type references: {typeLinks} corrected");
        }
        else if ((wideSchema?.Release != 2027 || r22View)
            && (wideSchema?.Document ?? TfSchemaReader.Read(root)) is { } typeSchema)
        {
            int typeLinks = FramedElementTypes.Apply(typeSchema, EntitySchemaReader.Read(root, typeSchema),
                framedStreams, state, rvtInfo.Elements, routing.UnroutedTypePartitions,
                recoverUnanchoredTypes: !_options.ResolveCurrentCopies);
            diag?.WriteLine($"Framed type references: {typeLinks} corrected");
        }
        rvtInfo.ElementIds = ids;
        rvtInfo.AttachSourceElementIds(archiveParameters);
        if (state.WideSchema != null && state.ReadSourceSceneGeometry && state.KeepExportProvenance)
        {
            int namesApplied = ElementBuilder.ApplySourceIfcOccurrenceNames(rvtInfo.Elements, state, elementsById);
            diag?.WriteLine($"Source IFC occurrence names: {namesApplied} through an own type");
        }
        // Itemized schedules can use the final family/type names and built-in parameters.
        if (state.CollectPrintGraphics)
            rvtInfo.EvaluatedScheduleRows = ElementBuilder.EvaluateScheduleRows(rvtInfo, state);
        var (exportIds, replacedUniqueIds) = ElementBuilder.ApplyExportIds(rvtInfo.Elements, state);
        diag?.WriteLine($"Element export ids: episodes={state.HistoryEpisodeGuids.Count}/{state.EpisodeTableX?.ToString() ?? "?"}, "
            + $"records={state.ElemRecHistories?.Count.ToString() ?? "unavailable"}, elements={exportIds}, "
            + $"replaced UniqueIds={replacedUniqueIds}, document GUID={state.DocumentDetachGuid?.ToString() ?? "unavailable"}");
        diag?.WriteLine($"Wall height overrides: {ElementBuilder.WallHeightOverrides}, skipped-no-elev: {ElementBuilder.WallHeightSkippedNoElev}; level-elev candidates: {state.LevelElevCandidates.Count}");

        LogPhase("Export ids applied");
        finalizationProgress?.Invoke();
        FinalizeParameterValues(rvtInfo, state, userParameters);
        if (state.CollectPrintGraphics) EvaluateBuiltInScheduleRows(rvtInfo);

        // Shared-coordinates / true-north placement: the project may be modelled
        // axis-aligned but exported (by Revit) rotated+offset into shared coords. The exact
        // source is the active project location; the survey-point / rotation-vote search
        // stays only as the fallback for files whose active location cannot be read.
        foreach (var log in new[] { locationLog, recordLocationLog })
        {
            if (log == null) continue;
            using var lines = new StringReader(log.ToString());
            while (lines.ReadLine() is { } line) diag!.WriteLine(line);
        }
        var (projectLocation, sharedTransform) = releasePartitions || releaseRecordWalkTables ? earlyLocation : ReadLocation(diag);
        rvtInfo.SharedTransform = sharedTransform;
        if (projectLocation != null)
        {
            rvtInfo.SharedTransformIsActiveLocation = true;
            rvtInfo.SiteLatitudeRadians = projectLocation.Latitude;
            rvtInfo.SiteLongitudeRadians = projectLocation.Longitude;
            rvtInfo.SiteTimeZoneHours = projectLocation.TimeZoneHours;
            rvtInfo.SiteElevationFeet = projectLocation.ElevationFeet;
            rvtInfo.SitePlaceName = projectLocation.PlaceName;
        }
        if (rvtInfo.SharedTransform is { } stf)
            diag?.WriteLine($"Shared transform:angle={Math.Atan2(stf[1], stf[0]) * 180 / Math.PI:F4}deg origin=({stf[9]:F2},{stf[10]:F2},{stf[11]:F2})");

        LogPhase("Done");
        diag?.WriteLine($"Output: {rvtInfo.Elements.Count} elements, " +
            $"{rvtInfo.Elements.Count(e => e.ReadParameters.Count > 0)} with params, " +
            $"{rvtInfo.Elements.Count(e => e.Geometry != null)} with geometry");
        int sketchOwners = rvtInfo.Elements.Count(e => e.SketchLoops != null);
        if (sketchOwners > 0)
            diag?.WriteLine($"Sketch topology: {sketchOwners} owners, " +
                $"{rvtInfo.Elements.Where(e => e.SketchLoops != null).Sum(e => e.SketchLoops!.Count)} loops");

        // The values are with the elements now; only an export looks them up again.
        rvtInfo.UserParameters = state.UserParameters = state.KeepExportProvenance ? userParameters : userParameters?.DefinitionsOnly();
        rvtInfo.RebarStoredValues = state.RebarStoredValues;
        rvtInfo.LeftOutByView.Clear();
        rvtInfo.PhaseGroups = null;
        finalizationProgress?.Invoke();
        return (rvtInfo, state);
    }

    // Indexes keep the hot loop non-generic for browser AOT.
    // A source block can be too large for the replay archive. Build direct placements
    // while the symbol's local faces are still available, then release those faces
    // before starting another symbol. The document keeps its original table order.
    internal static Element[] BuildSourceSceneTable(KeyValuePair<uint, uint>[] entries, ParsingState state,
        ElementBuilder.TableElementTiming? timing, Action<Element> archive)
    {
        var placements = new Dictionary<uint, List<int>>();
        for (int index = 0; index < entries.Length; index++)
        {
            if (state.GrepBlocks.PlacementOf(entries[index].Key) is not { FaceCount: 0, Instances.Count: 1 } block)
                continue;
            var instance = block.Instances[0];
            if (instance.SymbolElemId <= 0 || instance.Transform.Length < 12 || ElementBuilder.IsRescaledPlacement(instance.Transform))
                continue;
            uint id = (uint)instance.SymbolElemId;
            if (state.GrepBlocks.PlacementOf(id) is not { FaceCount: > 0, Instances.Count: 0 }) continue;
            if (!placements.TryGetValue(id, out var group)) placements.Add(id, group = []);
            group.Add(index);
        }

        var result = new Element[entries.Length];
        var parameterIds = new HashSet<int>();
        Element Build(int index, ElementBuilder.DirectSymbol? local = null)
        {
            var entry = entries[index];
            return result[index] = ElementBuilder.CreateElemTableElement(entry.Key, entry.Value, state, parameterIds, timing, local);
        }

        for (int index = 0; index < entries.Length; index++)
        {
            if (!placements.TryGetValue(entries[index].Key, out var group)) continue;
            var symbol = Build(index);
            // Keep the local lists for this group before archiving replaces them. A narrow
            // symbol can itself have gained a transform-only placement during construction.
            // Such a symbol no longer represents just the faces of its block.
            bool wide = state.WideSchema != null && !state.R22View;
            var local = wide || state.GrepBlocks.SceneMeshFactsOnly && symbol.Geometry is { FacesOnDemand: null, Instances: null }
                ? symbol.Geometry?.ShallowCopy() : null;
            archive(symbol);
            // Narrow records leave whole placements to demand from the original blocks.
            var source = local == null ? null : new ElementBuilder.DirectSymbol(local, wide ? symbol.Geometry!.ReadFaces : null);
            foreach (int placement in group) archive(Build(placement, source));
        }
        // Includes placements whose symbols were not in this table.
        for (int index = 0; index < entries.Length; index++)
            if (result[index] == null) archive(Build(index));
        return result;
    }

    private static void BuildOrderedElements(int count, List<Element> output,
        Func<int, HashSet<int>, Element> build, Action? onElementBuilt = null)
    {
        if (count == 0) return;
        if (onElementBuilt != null || TfBlockDeserializer.RequiresOrderedIdReads)
        {
            var parameterIds = new HashSet<int>();
            for (int index = 0; index < count; index++)
            {
                output.Add(build(index, parameterIds));
                onElementBuilt?.Invoke();
            }
            return;
        }
        var elements = new Element[count];
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count), range =>
        {
            var parameterIds = new HashSet<int>();
            for (int index = range.Item1; index < range.Item2; index++)
                elements[index] = build(index, parameterIds);
        });
        output.AddRange(elements);
    }

    internal static void MergeElemScanStringsInChunkOrder(
        Dictionary<uint, List<string>>?[] partialResults,
        Dictionary<uint, List<string>> elemScanStrings, bool namesAndCaptionsOnly = false, Dictionary<uint, HashSet<string>>? mergeSeen = null,
        Dictionary<string, string>? sharedStrings = null)
    {
        // HashSet-backed dedupe: rebar-heavy models attribute thousands of strings per
        // element, and List.Contains per insert made this merge quadratic.
        mergeSeen ??= new();
        sharedStrings ??= new(StringComparer.Ordinal);
        for (int chunkIndex = 0; chunkIndex < partialResults.Length; chunkIndex++)
        {
            var partial = partialResults[chunkIndex];
            partialResults[chunkIndex] = null;
            if (partial == null) continue;

            foreach (var (eid, strings) in partial)
                MergeOwnerStrings(eid, strings, elemScanStrings, namesAndCaptionsOnly, mergeSeen, sharedStrings);
        }
    }

    internal static void MergeElemScanStringsInChunkOrder(
        FastMap<uint, List<string>>?[] partialResults,
        Dictionary<uint, List<string>> elemScanStrings, bool namesAndCaptionsOnly = false)
    {
        var mergeSeen = new Dictionary<uint, HashSet<string>>();
        var sharedStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int chunkIndex = 0; chunkIndex < partialResults.Length; chunkIndex++)
        {
            var partial = partialResults[chunkIndex];
            partialResults[chunkIndex] = null;
            if (partial == null) continue;

            foreach (var (eid, strings) in partial)
                MergeOwnerStrings(eid, strings, elemScanStrings, namesAndCaptionsOnly, mergeSeen, sharedStrings);
        }
    }

    private static void MergeOwnerStrings(uint eid, List<string> strings, Dictionary<uint, List<string>> elemScanStrings,
        bool namesAndCaptionsOnly, Dictionary<uint, HashSet<string>> mergeSeen, Dictionary<string, string> sharedStrings)
    {
        // ScanChunk has already deduplicated each local list. Transfer the first
        // one; only owners seen in another chunk need a cross-chunk membership set.
        if (elemScanStrings.TryAdd(eid, strings))
        {
            // Every record of a large model has a list here, most hold one name, and the records of a type share it: keep one
            // copy of each name, and no spare slots, for the rest of the read.
            for (int i = 0; i < strings.Count; i++) strings[i] = SharedString(strings[i], sharedStrings);
            strings.TrimExcess();
            return;
        }
        var list = elemScanStrings[eid];
        mergeSeen.TryGetValue(eid, out var seen);
        foreach (var s in strings)
        {
            if (namesAndCaptionsOnly && list.Count > 0 && !StringScanner.UsedForParameterCaption(s)) continue;
            if (seen == null) mergeSeen[eid] = seen = new HashSet<string>(list);
            if (seen.Add(s)) list.Add(SharedString(s, sharedStrings));
        }
    }

    private static string SharedString(string value, Dictionary<string, string> sharedStrings)
    {
        ref string? shared = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(sharedStrings, value, out bool known);
        if (!known) shared = value;
        return shared!;
    }

    /// <summary>Read and parse a Revit file, returning both the structured data and internal parsing state.</summary>
    internal (RevitFileInfo Info, ParsingState State) ReadWithState(string rvtPath)
    {
        var diag = _options.DiagnosticOutput;
        using var diagnosticScope = DiagnosticSink.Use(diag);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        void LogPhase(string name) { diag?.WriteLine($"[{sw.Elapsed.TotalSeconds:F1}s] {name}"); }

        using var root = RootStorage.OpenRead(rvtPath);
        using var gzipCache = PagedGzipStream.ReadCache.Use(root);

        var elemTable = ElemTableReader.Read(root, out var elemWorksets, out _, out bool elemTableIsExact, out var ids,
            allowWideIds: root.TryOpenStorage("Partitions", out _),
            ElemTableRecover.Limits(_options.RaiseLimits), _options.Diagnostics);
        var fileMetadata = BasicFileInfoReader.Read(root);
        var projectInfo = ProjectInfoReader.Read(root);
        var transmissionData = TransmissionDataReader.Read(root);
        var (previewBase64, previewMime) = PreviewImageReader.Read(root);

        LogPhase("Decompressing partitions...");
        var chunks = DecompressPartitions(root, diag, out var ownPartitionWallParts, out var partitionStreams, out var framedStreams, out bool staleCopiesRemoved, out var routing);

        // Episode GUID table: nested stream Global/History (see Read() above).
        var (elemRecHistories, elemRecOwners, wideSchema, release) = ReadElemRecs(root, ids);
        var episodeTable = ReadEpisodeTable(root, diag, wideSchema);
        bool r22View = false;
        IReadOnlyList<PartitionFraming.Framed?> readFrames = framedStreams;
        int partitionChunkCount = partitionStreams.Sum(s => s.Count);
        var nativeLayout = wideSchema != null ? NativeLayoutOf(root, wideSchema) : null;
        if (nativeLayout is { IdWidth: 8 })
        {
            (chunks, partitionChunkCount, var narrowFrames) = NarrowWideHeaders(nativeLayout.IdWidth, chunks, partitionStreams, framedStreams, ids);
            readFrames = narrowFrames;
        }
        using var nativeScope = nativeLayout == null ? null : TfBlockDeserializer.UseFile(nativeLayout, ids, elemTable);
        if (nativeLayout != null) r22View = true;
        if (ids != null && !r22View)
        {
            chunks = chunks.Select(Enumerable.Range(partitionChunkCount, chunks.Count - partitionChunkCount));
            partitionChunkCount = 0;
        }

        var state = new ParsingState
        {
            SeparateFacesWithDistinctOpenings = _options.SeparateFacesWithDistinctOpenings,
            ElemTable = new(elemTable),
            ElementIds = ids,
            ElemWorksets = elemWorksets,
            AllKnownIds = new HashSet<uint>(elemTable.Keys),
            Chunks = chunks,
            OwnPartitionWallParts = ownPartitionWallParts,
            LocalUsername = fileMetadata.GetValueOrDefault("Username"),
            EpisodeGuids = episodeTable.Guids,
            EpisodeTableX = episodeTable.X,
            HistoryEpisodeGuids = episodeTable.Guids,
            ElemRecHistories = elemRecHistories,
            ElemRecOwningElementIds = elemRecOwners,
            R22View = r22View,
            StaleCopiesRemoved = staleCopiesRemoved,
            FramedPartitions = readFrames,
            IncrementRoutedPartitions = LocalPartitionRoutes(routing.Current, ids),
            TableRoutedPartitions = LocalPartitionRoutes(routing.Table, ids),
            PartitionChunkCount = partitionChunkCount,
        };
        ReadProjectNamesAndBipStrings(state, partitionStreams, framedStreams);
        ReadWideElementIndex(root, state, partitionStreams, framedStreams, wideSchema, diag);
        ReadRebarBars(root, state, partitionStreams, framedStreams, wideSchema, elemTableIsExact,
            SchemaRelease.Saved(fileMetadata.GetValueOrDefault("RevitVersion")));
        ClassifyAndParseRecords(chunks, state, diag);
        var unreadableGReps = GRepParserV2.IsDecodeTracingEnabled() ? null : new HashSet<BlockParser.GRepRange>();
        ParseBlocks(state, diag, unreadable: unreadableGReps);
        RunTfStreamWalk(state, unreadable: unreadableGReps);
        if (state.WideSchema == null) ReadOwnDocumentUnits(root, state, diag);
        diag?.WriteLine($"Grid datums: {state.GridDatums.Count}");

        var rvtInfo = new RevitFileInfo
        {
            ElemTableIsExact = elemTableIsExact,
            GeometryUndecoded = state.WideSchema != null,
            WideLayoutNotRewritten = state.WideSchema != null && !state.R22View,
            MaterialAssetsComplete = wideSchema == null && release == 2022,
            Metadata = new FileMetadata
            {
                StreamVersion = fileMetadata.GetValueOrDefault("StreamVersion"),
                RevitVersion = fileMetadata.GetValueOrDefault("RevitVersion"),
                Build = fileMetadata.GetValueOrDefault("Build"),
                LastSavePath = fileMetadata.GetValueOrDefault("LastSavePath"),
                SavedLocale = fileMetadata.GetValueOrDefault("Locale when saved"),
                PreviewImage = previewBase64,
                PreviewImageMimeType = previewMime,
            },
            ProjectInfo = new ProjectInfo
            {
                Name = projectInfo.GetValueOrDefault("Name"),
                Number = projectInfo.GetValueOrDefault("Number"),
                Client = projectInfo.GetValueOrDefault("Client"),
                Address = projectInfo.GetValueOrDefault("Address"),
                Status = projectInfo.GetValueOrDefault("Status"),
                IssueDate = projectInfo.GetValueOrDefault("IssueDate"),
                Title = projectInfo.GetValueOrDefault("Title"),
                RevitVersion = projectInfo.GetValueOrDefault("RevitVersion"),
                Author = projectInfo.GetValueOrDefault("Author"),
                BuildingName = projectInfo.GetValueOrDefault("BuildingName"),
                OrganizationName = projectInfo.GetValueOrDefault("OrganizationName"),
            },
            TransmissionData = transmissionData,
        };

        return (rvtInfo, state);
    }

    /// <summary>Diagnostics: the release saved in BasicFileInfo, the release of the file's own schema and the one that decides the layout.</summary>
    private static void LogRelease(RootStorage root, Dictionary<string, string> fileMetadata, FileSchema? wideSchema, TextWriter? diag)
    {
        if (diag == null) return;
        int? schemaRelease = wideSchema != null ? SchemaRelease.FromSchema(wideSchema)
            : FormatsSchema.TryRead(root) is { } schema ? SchemaRelease.FromSchema(schema) : null;
        diag.WriteLine(SchemaRelease.Describe(SchemaRelease.Saved(fileMetadata.GetValueOrDefault("RevitVersion")), schemaRelease));
    }

    /// <summary>Element table records of the file: the Revit 2022 layout (shipped schema tables) or, when that does not
    /// apply, the 64-bit layout declared by the file's own schema, in which case the schema is returned too. The release in force
    /// (<see cref="SchemaRelease.Of"/>) is determined even when no element table can be read.</summary>
    private static (Dictionary<uint, ElemRecHistory>? Histories, Dictionary<uint, int>? Owners, FileSchema? WideSchema, int? Release)
        ReadElemRecs(RootStorage root, ElementIdMap? ids)
    {
        var schema = FileSchema.Read(root);
        int? release = schema?.Release ?? SchemaRelease.Of(root, null);
        if (PagedGzipStream.Read(root, "Global", "ElemTable") is not { } bytes) return (null, null, null, release);
        // the layout shipped for Revit 2022 applies to a file whose release in force (SchemaRelease.Of) is 2022 or unknown
        if (SchemaRelease.AllowsShipped(release, 2022)
            && ElementExportIds.ParseElemTable(bytes, out var owners) is { } histories) return (histories, owners, null, release);
        if (schema != null && WideElementRecords.ParseElemTable(bytes, schema) is { } rows)
        {
            var wideHistories = new Dictionary<uint, ElemRecHistory>(rows.Count);
            var wideOwners = new Dictionary<uint, int>(rows.Count);
            foreach (var row in rows)
            {
                if (ids == null && row.Id > int.MaxValue) continue;
                uint id = ids == null ? (uint)row.Id : (uint)ids.Key(row.Id);
                wideHistories[id] = new ElemRecHistory(row.OriginalId, row.CreationDate);
                if (ids != null)
                    wideOwners[id] = ids.Key(row.OwningId);
                else if (row.OwningId is >= int.MinValue and <= int.MaxValue)
                    wideOwners[id] = (int)row.OwningId;
            }
            return (wideHistories, wideOwners, schema, release);
        }
        return (null, null, null, release);
    }

    private static IReadOnlyDictionary<ulong, int>? LocalPartitionRoutes(IReadOnlyDictionary<ulong, int>? routes, ElementIdMap? ids)
        => routes == null || ids == null ? routes
            : routes.Where(route => route.Key <= long.MaxValue)
                .ToDictionary(route => (ulong)ids.Key((long)route.Key), route => route.Value);

    /// <summary>The bars of the reinforcement elements and the beam systems (<see cref="RebarReader"/>), by the file's own class schema in every layout.</summary>
    private static void ReadRebarBars(RootStorage root, ParsingState state,
        IReadOnlyList<IReadOnlyList<byte[]>> partitionStreams, IReadOnlyList<PartitionFraming.Framed?> framedStreams, FileSchema? wideSchema,
        bool elemTableIsExact, int? savedRelease)
    {
        if ((wideSchema ?? FileSchema.Read(root)) is not { } schema) return;
        var reinforcement = RebarReader.Read(partitionStreams, schema, state.AllKnownIds, EntitySchemaReader.Read(root, schema.Document), passUnknownEntities: true,
            framed: framedStreams, ids: state.ElementIds, collectPrintGraphics: state.CollectPrintGraphics,
            readSceneTables: state.ReadSceneTables,
            // the bars of cut layers and of varying sets were compared with Revit's in this release only
            readSceneBars: state.ReadSceneTables && savedRelease == 2022,
            // A document may be handed to the scene adapter after an ordinary read.
            readConnections: elemTableIsExact && savedRelease is 2022 or 2027);
        foreach (var (id, bars) in reinforcement.Bars) state.RebarBars[id] = bars;
        state.SceneReinforcement = reinforcement.Scene;
        state.ConnectedMembers = reinforcement.ConnectedMembers;
        foreach (var (id, plane) in reinforcement.AreaPlanes) state.AreaReinforcementPlanes[id] = plane;
        foreach (var (id, showPatterns) in reinforcement.WireframePlans) state.WireframePlans[id] = showPatterns;
        foreach (var (id, display) in reinforcement.ThreeDimensionalDisplay) state.ThreeDimensionalDisplay[id] = display;
        state.SectionDisplays = reinforcement.SectionDisplays;
        state.ViewsWithoutAnalyticalModels = reinforcement.ViewsWithoutAnalyticalModels;
        state.PlanWires = reinforcement.PlanWires;
        state.ElectricalCircuits = reinforcement.Circuits;
        state.HomeRunArrows = reinforcement.HomeRunArrows;
        state.AssemblyDescriptions = reinforcement.AssemblyDescriptions;
        state.FillPatternCaptions = reinforcement.FillPatternCaptions;
        state.KeyNames = reinforcement.KeyNames;
        state.MitredMullionAxes = reinforcement.MitredMullionAxes;
        state.RebarStoredValues = reinforcement.StoredValues;
        state.PipeFittingAnnotationSize = reinforcement.PipeFittingAnnotationSize;
        state.DuctFittingAnnotationSize = reinforcement.DuctFittingAnnotationSize;
        state.ConduitRiseDropSymbol = reinforcement.ConduitRiseDropSymbol;
        state.CableTrayRiseDropSymbol = reinforcement.CableTrayRiseDropSymbol;
        state.Matchlines = reinforcement.Matchlines;
        state.GraphicalColumnSchedules = reinforcement.ColumnSchedules;
        state.GraphicalColumnPlacements = reinforcement.ColumnPlacements;
        // a file read by its own schema has no class word the plane scan knows; the Revit 2022 layout keeps the scan
        if (state.ReadsOwnLayout)
            foreach (var (id, plane) in reinforcement.ViewPlanes) state.SchemaViewPlanes[id] = plane;
        foreach (var (id, joist) in reinforcement.Joists) state.JoistSystems[id] = joist;
    }

    /// <summary>Header category and root class of every ElemTable element of a 64-bit-id file (no-op for the other layouts).</summary>
    private sealed record WideRootRead(int Class, int? Partition, int[]? PhaseOrder = null)
    {
        // Only repeated owners need a per-partition history, and only for phase routing.
        public List<(int Class, int? Partition, int[]? PhaseOrder)>? Copies { get; private set; }
        public void AddCopy(int cls, int? partition, int[]? phaseOrder = null) =>
            (Copies ??= [(Class, Partition, PhaseOrder)]).Add((cls, partition, phaseOrder));

        public bool HasParameters { get; init; }
        public bool OwnRoot { get; init; }
        public bool ForeignDocument { get; init; }
        public bool Exact { get; init; }
        public string? Error { get; init; }
        public string? Name { get; init; }
        public string? IfcSymbolName { get; init; }
        public int? RoomPhase { get; init; }
        public double? SketchPlaneElevation { get; init; }
        public WideNativeParams.HostStructure? HostStructure { get; init; }
        public TfBlockDeserializer.RoomPlanTopology? RoomPlan { get; init; }
        public int? SystemDiscriminator { get; init; }
        public int? SystemOccurrenceType { get; init; }
        public List<CompoundLayer>? Layers { get; init; }
        public HostTypeFields? TypeFields { get; init; }
        public double? SceneCeilingThickness { get; init; }
        public WideNativeParams.SceneMetadata SceneMetadata { get; init; }
        public TfBlockDeserializer.StairComponentIds? StairComponents { get; init; }
        public WideNativeParams.HostCuts? HostCuts { get; init; }
        public WideNativeParams.SymbolCuts? SymbolCuts { get; init; }
        public FamilyInstanceData? IfcInstancePlacement { get; init; }
        public TfBlockDeserializer.ComputedFamilySymbol? IfcComputedSymbol { get; init; }
        public int? IfcMasterSymbol { get; init; }
        public TfBlockDeserializer.OwnFamilyCutSymbol? IfcFamilyCutSymbol { get; init; }
        public bool? IfcFamilyInPlace { get; init; }
        public int? WallFunction { get; init; }
        public CurveDriverData? WallLine { get; init; }
        public int? WallCrossSection { get; init; }
        public double? BasicWallWidth { get; init; }
        public bool BasicWallSwept { get; init; }
        public double? CurveLength { get; init; }
        public List<(string Class, Dictionary<string, object?> Values)>? UnitsRecords { get; init; }
    }

    internal static void ReadWideElementIndex(RootStorage root, ParsingState state,
        IReadOnlyList<IReadOnlyList<byte[]>> partitionStreams, IReadOnlyList<PartitionFraming.Framed?> framedStreams,
        FileSchema? schema, TextWriter? diag, bool readSceneGeometry = false, bool sceneOnly = false,
        bool captureCurveLengths = false,
        Action<string>? trace = null, Func<int, int, GRepData, bool>? previewOwnGeometry = null,
        Func<bool>? advanceRecords = null)
    {
        if (schema == null) return;
        state.WideSchema = schema;
        if (ReadWideHeaders(root, state, partitionStreams, framedStreams, schema, diag,
                readSceneGeometry, sceneOnly, captureCurveLengths, trace, previewOwnGeometry)
            is not { } summary) return;
        trace?.Invoke("element headers and fields");
        if (readSceneGeometry)
        {
            // Scene consumers use the visible body. Detached detail levels supply IFC quantities.
            ReadSourceSceneGeometry(state, schema.Document, framedStreams, diag, includeDetailLevels: !sceneOnly,
                summary.PreviewShown ? null : previewOwnGeometry, advanceRecords);
            trace?.Invoke("geometry from source schema");
        }
        if (summary.Grids != null) state.GridAxes = summary.Grids.Build();
        state.SourceGridLines = summary.Grids?.StraightLines;
        diag?.WriteLine($"Wide element records: {summary.Records} headers, {summary.Blocks} blocks, "
            + $"categories={summary.Categories}, root classes={summary.RootClasses} of {state.AllKnownIds.Count} elements");
    }

    // Drop the source index, field walker and per-owner facts before starting the geometry pass.
    private static (int Records, int Blocks, int Categories, int RootClasses, GridAxisReader? Grids, bool PreviewShown)?
        ReadWideHeaders(RootStorage root, ParsingState state, IReadOnlyList<IReadOnlyList<byte[]>> partitionStreams,
            IReadOnlyList<PartitionFraming.Framed?> framedStreams, FileSchema schema, TextWriter? diag,
            bool readSceneGeometry, bool sceneOnly, bool captureCurveLengths, Action<string>? trace,
            Func<int, int, GRepData, bool>? previewOwnGeometry)
    {
        var ids = state.ElementIds;
        // Use the same validated document that describes the record headers and classes.
        var schemaDocument = schema.Document;
        bool captureIfcHosts = readSceneGeometry && state.KeepExportProvenance;
        var fields = new WideNativeParams(schemaDocument, ids, captureSceneMetadata: readSceneGeometry,
            captureIfcHostMetadata: captureIfcHosts, captureCurveLengths: captureCurveLengths);
        GridAxisReader? gridReader = null;
        try
        {
            // The values of an extensible storage entity are read by its schema, so the objects behind them are read in place.
            var publicEntityNames = new Dictionary<Guid, string>();
            var entitySchemas = EntitySchemaReader.Read(root, schemaDocument, publicEntityNames);
            fields.Walker.UseEntitySchemas(entitySchemas, passUnknown: true, publicEntityNames: publicEntityNames);
            gridReader = new GridAxisReader(schemaDocument, entitySchemas, ids);
        }
        catch (FormatException) { diag?.WriteLine("Wide element records: could not read entity schemas for the field walk"); }
        trace?.Invoke("reader setup");
        var roots = new Dictionary<uint, WideRootRead>();
        var gridBlocks = new Dictionary<uint, byte[]>();
        var drivers = new Dictionary<uint, List<CurveDriverData>>();
        var wallShim = new FastMap<uint, ElementRecord>();
        uint Key(long sourceId) => ids == null ? (uint)sourceId : (uint)ids.Key(sourceId);
        long SourceId(uint key) => ids == null ? key : ids.SourceId((int)key);
        bool Wanted(long id) => ids == null ? id is >= 0 and <= uint.MaxValue && state.AllKnownIds.Contains((uint)id)
            : ids.TryGetKey(id, out int key) && state.AllKnownIds.Contains((uint)key);
        bool previewShown = false;
        void Preview(WideElementRecords.Index prepared)
        {
            if (previewOwnGeometry != null
                && ShowIndexedPreview(partitionStreams, framedStreams, schema, state, Wanted, !sceneOnly, previewOwnGeometry, prepared))
                previewShown = true;
        }
        var index = WideElementRecords.BuildIndexWithPartitions(partitionStreams, schema, Wanted,
            (sourceId, data, offset, size, cls, partition) =>
            {
                uint id = Key(sourceId);
                roots.TryGetValue(id, out var prior);
                // Grid decoding waits for copy resolution. No other root keeps the borrowed bytes.
                if (prior == null && gridReader?.IsGrid(cls) == true)
                    gridBlocks.Add(id, data.AsSpan(offset, size).ToArray());
                // the roots of a straight or an arc wall: the block of the drive curve (the classes the Revit 2022 reader names)
                if (state.StaleCopiesRemoved && fields.R22Id(cls) is 3524 or 361)
                {
                    wallShim[id] = new ElementRecord { ElemId = id, CategoryId = -2000011 };
                    if (!drivers.TryGetValue(id, out var found)) drivers[id] = found = [];
                    BlockParser.ExtractCurveDriverFromBlock(data, offset, offset + size, id, drivers, wallShim);
                }
                if (prior != null && !fields.Walker.IsA(cls, "AllProjectPhases"))
                {
                    prior.AddCopy(cls, partition);
                    return;
                }
                bool curveElement = captureCurveLengths && schema.Get(cls)?.Name == "CurveElem";
                bool keepUnits = fields.Walker.Class(cls)?.Name == "UnitsElem";
                using var rental = fields.Walker.RentWalk(recycleRecordValues: !keepUnits);
                // A scene measures the perimeter of a slab only where the history says that nothing cuts it.
                bool sceneSlab = readSceneGeometry && fields.Walker.Class(cls)?.Name is "Floor" or "Ceiling" or "RoofSoffit" or "BuildingPad";
                var walk = fields.Walker.Run(data, offset, size, cls,
                    // A scene reads the history of a wall too, for its attachments.
                    // A scene follows the driver pointers of a model line to its curve.
                    trackQueueLinks: curveElement || sceneSlab || readSceneGeometry && fields.Walker.IsA(cls, "VWall")
                        || readSceneGeometry && fields.Walker.Class(cls)?.Name == "CurveElem" || captureIfcHosts && (fields.Walker.IsA(cls, "HostObj")
                        || fields.Walker.IsA(cls, "FamilySymbol") || fields.Walker.Class(cls)?.Name == "FamilyInstance")
                        || readSceneGeometry && fields.Walker.Class(cls)?.Name is "SysMullionFamSym" or "FamilyInstance",
                    reusable: rental.Value);
                var phaseOrder = fields.ProjectPhaseOrder(walk, cls);
                if (prior != null)
                {
                    prior.AddCopy(cls, partition, phaseOrder);
                    return;
                }
                var roomPlan = !readSceneGeometry && fields.R22Id(cls) == 2306 ? fields.RoomPlan(walk, cls, (int)id) : null;
                if (fields.Build(walk, cls) is not { } np)
                {
                    roots.Add(id, new(cls, partition, phaseOrder) { RoomPlan = roomPlan });
                    return;
                }

                // The scratch store can take decoded parameters immediately. Only retain facts the
                // caller will need once it can resolve copies across all partitions.
                bool own = np.Fields.TryGetValue("m_id", out int owner) && owner == (int)id;
                bool foreign = np.Fields.TryGetValue("m_docAccess", out int document) && document != 1;
                if (own) np.ExtensibleStorage = walk.OwnPublicEntities();
                if (captureIfcHosts && own && fields.IfcStairTypeId(walk, cls) is int stairType && stairType != owner)
                    np.Fields["m_typeId"] = stairType;
                if (fields.LevelElevation(walk, cls) is double elevation)
                {
                    np.Fields["__isLevel"] = 1;
                    np.DoubleFields["__levelElevation"] = elevation;
                }
                if (state.CollectPrintGraphics) np.PhaseStatusPresentation = fields.PhaseStatusPresentation(walk, cls);
                state.NativeParams[id] = np.Stored(state.NativeFieldLayouts);
                int ruleClass = fields.R22Id(cls);
                int? systemOccurrenceType = ruleClass is > 0 and <= ushort.MaxValue
                    && TfBlockDeserializer.SystemOccurrenceTypeField((ushort)ruleClass) is var (declaring, typeField)
                    && np.Fields.TryGetValue(declaring == 602 ? "602:m_idType" : typeField, out int occurrenceType)
                    && occurrenceType > 0 && occurrenceType != (int)id ? occurrenceType : null;
                int? systemDiscriminator = null;
                if (ruleClass is > 0 and <= ushort.MaxValue && TfBlockDeserializer.IsSubclassOf(ruleClass, 106))
                    systemDiscriminator = ruleClass is 110 or 114
                        ? np.Fields.TryGetValue("104:m_Profile", out int profile) && profile > 0 ? profile : null
                        : fields.SystemDiscriminator(walk, cls);
                var placement = captureIfcHosts && own ? fields.IfcInstancePlacement(walk, cls) : null;
                var layers = own ? fields.HostTypeLayers(walk, cls) : null;
                var typeFields = layers != null ? fields.HostTypeFields(walk, layers) : null;
                roots.Add(id, new(cls, partition, phaseOrder)
                {
                    HasParameters = true,
                    OwnRoot = own,
                    ForeignDocument = foreign,
                    Exact = walk.Exact,
                    Error = walk.Error,
                    Name = fields.OwnName(walk, cls),
                    IfcSymbolName = captureIfcHosts && own ? fields.IfcOwnSymbolName(walk, cls) : null,
                    RoomPhase = fields.RoomPhase(walk, cls),
                    RoomPlan = roomPlan,
                    SketchPlaneElevation = readSceneGeometry ? null : fields.SketchPlaneElevation(walk, cls),
                    HostStructure = !readSceneGeometry && own ? fields.HostTypeStructure(walk, cls) : null,
                    SystemOccurrenceType = systemOccurrenceType,
                    SystemDiscriminator = systemDiscriminator,
                    Layers = layers,
                    TypeFields = typeFields,
                    SceneCeilingThickness = own && !foreign && ruleClass == 646 ? fields.SceneCeilingThickness(walk) : null,
                    SceneMetadata = readSceneGeometry && own ? fields.ReadSceneMetadata(walk, cls) : default,
                    // Only a scene draws the repeated storeys from here: the IFC export of this layout has its own stair sources.
                    StairComponents = readSceneGeometry && sceneOnly && own && !foreign ? fields.ReadStairComponents(walk, cls, owner) : null,
                    HostCuts = own && (captureIfcHosts || sceneSlab || readSceneGeometry && fields.Walker.IsA(cls, "VWall"))
                        ? fields.IfcHostCuts(walk, cls) : null,
                    SymbolCuts = captureIfcHosts && own ? fields.IfcSymbolCuts(walk, cls) : null,
                    IfcInstancePlacement = placement,
                    IfcComputedSymbol = placement != null ? fields.IfcComputedSymbol(walk, placement, offset) : null,
                    IfcMasterSymbol = placement != null && np.Fields.TryGetValue("m_masterSymbolId", out int master)
                        && master > 0 ? master : null,
                    IfcFamilyCutSymbol = captureIfcHosts && own ? fields.IfcFamilyCutSymbol(walk, cls) : null,
                    IfcFamilyInPlace = captureIfcHosts && own ? fields.IfcFamilyInPlace(walk, cls) : null,
                    WallFunction = captureIfcHosts && own ? fields.IfcWallFunction(walk, cls) : null,
                    WallLine = captureIfcHosts && own ? fields.IfcWallLine(walk, np, cls) : null,
                    WallCrossSection = captureIfcHosts && own ? fields.IfcWallCrossSection(walk, cls) : null,
                    BasicWallWidth = readSceneGeometry && own ? fields.IfcBasicWallWidth(walk, cls, layers) : null,
                    BasicWallSwept = readSceneGeometry && layers != null && WideNativeParams.HasWallSweeps(walk),
                    CurveLength = curveElement && own ? fields.CurveElementLength(walk) : null,
                    UnitsRecords = keepUnits
                        ? walk.Records.Select(record => (fields.Walker.Class(record.ClassId)!.Name, record.Values)).ToList() : null,
                });
            }, framedStreams, beforeFramedRoots:
                readSceneGeometry && previewOwnGeometry != null && schema.ByName("Symbol") != null ? Preview : null,
                borrowRootBuffer: true);
        if (index == null)
        {
            foreach (uint id in roots.Keys) state.NativeParams.Remove(id);
            diag?.WriteLine("Wide element records: the file's schema does not declare the expected ElementHeader");
            return null;
        }
        foreach (var (id, category) in index.HeaderCategories) state.HeaderCategories[Key(id)] = category;
        foreach (var (id, option) in index.HeaderDesignOptions)
            state.SetHeaderDesignOption(Key(id), option is long value && ids != null ? ids.Key(value)
                : option is >= int.MinValue and <= int.MaxValue ? (int)option : null);
        foreach (var (id, box) in index.HeaderBoundingBoxes)
            state.HeaderBoundingBoxes[Key(id)] = box?.RegenOnly is { } parents && ids != null
                ? box with { RegenOnly = Array.ConvertAll(parents, parent => (long)ids.Key(parent)) } : box;
        foreach (var (id, classId) in index.RootClasses) state.NativeRootClassNames[Key(id)] = schema.Get(classId)!.Name;
        int walked = 0, exact = 0;
        var walkFailures = new Dictionary<string, int>();
        if (fields != null)
            foreach (var (id, source) in roots)
            {
                if (source.Copies is { } copies
                    && index.RootClasses.TryGetValue(SourceId(id), out int multiRootClass)
                    && state.IncrementRoutedPartitions != null
                    && state.IncrementRoutedPartitions.TryGetValue(id, out int routedPartition)
                    && copies.Where(w => w.Partition == routedPartition).ToList() is [var routed]
                    && routed.Class == multiRootClass
                    && routed.PhaseOrder is { } routedPhaseOrder)
                {
                    var priorOrder = state.ProjectPhaseOrderSource;
                    state.ProjectPhaseOrderSource = (priorOrder.BlockCount + 1, priorOrder.BlockCount == 0 ? routedPhaseOrder : null);
                    state.NativeParams.Remove(id);
                    continue;
                }
                // the room topology of a level, counted as the Revit 2022 reader counts the blocks of its class
                if (source.Copies == null && source.RoomPlan is { } roomPlan) state.RoomPlanSource[id] = (1, roomPlan);
                // a copy of the element in two streams is decoded only when it is one record
                if (source.Copies != null || !index.RootClasses.TryGetValue(SourceId(id), out int rootClass) || source.Class != rootClass)
                {
                    state.NativeParams.Remove(id);
                    continue;
                }
                if (gridBlocks.TryGetValue(id, out var grid))
                    gridReader!.Read(id, grid, 0, grid.Length, rootClass);
                if (drivers.TryGetValue(id, out var exactDrivers) && exactDrivers.Count > 0) state.ExactCurveDrivers[id] = exactDrivers;
                if (!source.HasParameters) continue;
                if (source.CurveLength is double length) (state.SourceCurveLengths ??= new())[id] = length;
                if (source.SketchPlaneElevation is double planeElevation)
                {
                    if (!state.ElemBipDoubles.TryGetValue(id, out var planeValues))
                        state.ElemBipDoubles[id] = planeValues = new Dictionary<int, double>();
                    planeValues[-1007102] = planeElevation; // LEVEL_ELEV
                }
                if (source.Name is { } ownName) state.WideNames[id] = ownName;
                if (source.IfcSymbolName is { } symbolName)
                {
                    state.OwnSourceIfcSymbolNames[id] = symbolName;
                    int symbolClass = fields.R22Id(rootClass);
                    if (symbolClass is 3718 or 3697 or 3736)
                        state.StairComponentTypeNames[id] = (1, (ushort)symbolClass, symbolName);
                    if (symbolClass is 908 or 3452 or 3705)
                        state.RoofOrRailingTypeNames[id] = (1, (ushort)symbolClass, symbolName);
                }
                if (source.Layers is { } layers) state.CompoundLayers[id] = layers;
                if (source.TypeFields is { } typeFields) state.HostTypeFields[id] = typeFields;
                if (source.SceneMetadata.Style is { } style) state.GraphicsStyles[id] = (1, style.Material, style.Category);
                if (source.SceneMetadata.Material is { } material)
                {
                    state.MaterialAppearances[id] = material;
                    state.MaterialNames[id] = (1, material.Name);
                }
                // The internal Z of the project base point of a source read, where no table of the points is filled.
                if (!source.ForeignDocument && source.SceneMetadata.BasePointElevation is double baseElevation
                    && state.HeaderCategories.GetValueOrDefault(id) == (int)BuiltIns.BuiltInCategory.OST_ProjectBasePoint)
                    state.SourceProjectBasePointElevation = baseElevation;
                if (source.StairComponents is { } stair)
                {
                    state.StairMembershipRoots[id] = new(1, stair);
                    state.SourceSchemaStairMembershipOwners.Add(id);
                }
                if (source.HostCuts is { } cuts)
                {
                    if (captureIfcHosts)
                    {
                        state.HostCuttingElementIds[id] = cuts.Cutters;
                        state.HostCutOutSteps[id] = cuts.Steps;
                    }
                    else if (schema.Get(rootClass)?.Name is "Floor" or "Ceiling" or "RoofSoffit" or "BuildingPad")
                        state.HostCutOutSteps[id] = cuts.Steps;
                    if (cuts.JoinedToTop is bool top) state.WallJoinedToTop[id] = (1, top, cuts.TopAttachmentTargets, cuts.JoinedToBase);
                }
                if (source.SymbolCuts is { } symbolCuts)
                {
                    state.FamilySymbolCutLoopCounts[id] = symbolCuts.Count;
                    if (symbolCuts.Loops is { } loops) state.FamilyCutLoops[id] = loops;
                }
                if (source.WallFunction is int wallFunction)
                {
                    if (schema.Get(rootClass)?.Name == "NewCurtainWallType")
                    {
                        state.NewCurtainWallTypeFunctions[id] = (1, wallFunction);
                        if (source.IfcSymbolName is { } name) state.NewCurtainWallTypeNames[id] = name;
                    }
                    else
                        state.BasicWallTypeFunctions[id] = (1, wallFunction);
                }
                if (source.WallLine is { } wallLine) state.OwnWallLocationLines[id] = wallLine;
                if (source.WallLine is { } axis && source.WallCrossSection is int section
                    && source.HostCuts is { OwnPrimaryCutters.Length: > 0 } primaryCuts
                    && schema.Get(rootClass)?.Name is "SWall" or "VWall")
                    state.OwnSourceWallPrimaryCuts[id] = (primaryCuts.OwnPrimaryCutters, axis, section);
                if (source.BasicWallWidth is double width)
                {
                    state.OwnSourceBasicWallWidths[id] = width;
                    if (source.BasicWallSwept) state.OwnSourceSweptBasicWallTypes.Add(id);
                    else state.OwnSourceSweptBasicWallTypes.Remove(id);
                }
                if (source.IfcInstancePlacement is { } placement) state.FamilyInstanceTransforms[id] = placement;
                if (source.IfcComputedSymbol is { } computed)
                    state.ComputedFamilySymbols[id] = (1, computed);
                if (source.IfcMasterSymbol is int master)
                    state.FamilyInstanceSymbolIds[id] = (1, master);
                if (source.IfcFamilyCutSymbol is { } familySymbol)
                    state.OwnFamilyCutSymbols[id] = (1, familySymbol, source.SymbolCuts?.Loops);
                if (source.IfcFamilyInPlace is bool inPlace)
                    state.OwnFamilyInPlace[id] = (1, inPlace);
                if (source.PhaseOrder is { } phaseOrder)
                {
                    var priorOrder = state.ProjectPhaseOrderSource;
                    state.ProjectPhaseOrderSource = (priorOrder.BlockCount + 1, priorOrder.BlockCount == 0 ? phaseOrder : null);
                }
                if (source.RoomPhase is int roomPhase) state.ExactRoomPhaseIds[id] = roomPhase;
                walked++;
                if (source.Exact) exact++;
                else if (diag != null)
                {
                    var key = schema.Get(rootClass)!.Name + ": " + (source.Error ?? "no error, short of the payload end");
                    walkFailures[key] = walkFailures.GetValueOrDefault(key) + 1;
                }
                state.NativeParamsFromRootClass.Add(id);
                if (fields.R22Id(rootClass) is > 0 and <= ushort.MaxValue and int r22)
                {
                    state.ElemClassIdx[id] = (ushort)r22;
                    if (r22 == 646) state.SceneCeilingTypeThicknessFeet[id] = source.SceneCeilingThickness;
                    if (source.HostStructure is { } structure && r22 is 512 or 1915 or 646 or 3452 or 571)
                        RecordWideHostTypeStructure(state, id, (ushort)r22, structure, state.WideNames.GetValueOrDefault(id));
                    // the element's own root (its m_id is the id): the class number of the Revit 2022 table, by class name
                    if (source.OwnRoot)
                    {
                        // A foreign root still counts, but its matching m_id is not proof of project ownership.
                        state.OwnedElementClassRoots[id] = new(1, source.ForeignDocument ? null : (ushort)r22);
                        state.SourceSchemaClassRootPartitions[id] = source.Partition;
                    }
                    if (captureIfcHosts && source.OwnRoot && source.Exact && r22 is 1772 or 1794 or 1829)
                        state.ComputedSymbolTargetClasses[id] = (1, (ushort)r22);
                    if (captureIfcHosts && source.OwnRoot && source.Exact && r22 is 3681 or 3742
                        && state.NativeParams.TryGetValue(id, out var stairRoot))
                    {
                        var stairRoots = r22 == 3681 ? state.StairElementRootSource : state.StairTypeRootSource;
                        stairRoots[id] = new(1, stairRoot);
                    }
                    if (captureIfcHosts && source.OwnRoot && source.Exact && r22 is 485 or 3451 or 3054)
                    {
                        int? typeId = source.SystemOccurrenceType;
                        if (r22 == 485 && state.NativeParams.TryGetValue(id, out var railing)
                            && railing.Fields.TryGetValue("m_stairsRailingAttrId", out int railingType))
                            typeId = railingType;
                        if (typeId is > 0 && typeId != (int)id)
                            state.RoofOrRailingTypeIds[id] = (1, (ushort)r22, typeId);
                    }
                    // the source the Revit 2022 reader records for the system families: the symbol roots (with their discriminator)
                    // and the field of an occurrence that names its type
                    if (TfBlockDeserializer.IsSubclassOf(r22, 106))
                        // a duct type is told apart by the class of its profile (AbsCurveType.m_Profile), as the Revit 2022 reader does
                        state.SystemTypeRoots[id] = (1, (ushort)r22, source.SystemDiscriminator);
                    if (source.SystemOccurrenceType is int occurrenceType)
                    {
                        state.SystemOccurrenceTypeIds[id] = (1, (ushort)r22, occurrenceType);
                        state.SchemaSystemOccurrenceOwners.Add(id);
                    }
                }
            }
        diag?.WriteLine($"Wide element records: field walk of {walked} root blocks, {exact} consumed exactly");
        foreach (var (reason, count) in walkFailures.OrderByDescending(f => f.Value).Take(15))
            diag?.WriteLine($"  walk stopped x{count}: {reason}");
        ReadWideDocumentUnits(root, state, schemaDocument, roots, diag);
        return (index.Records, index.Blocks, index.HeaderCategories.Count, index.RootClasses.Count,
            gridBlocks.Count > 0 ? gridReader : null, previewShown);
    }

    internal static void ReadSourceSceneGeometry(ParsingState state, SchemaDocument schema,
        IReadOnlyList<PartitionFraming.Framed?> partitions, TextWriter? diag, bool includeDetailLevels = true,
        Func<int, int, GRepData, bool>? previewOwnGeometry = null, Func<bool>? advanceRecords = null)
    {
        var reader = new NativeGRepReader(schema, captureSceneGraph: true, includeDetailLevels,
            fineCircularEdges: state.FineCircularEdges, keepSurfaces: state.KeepSurfaces);
        var sourceTypes = schema.Classes.Where(type => type.Name is "GElement" or "GRep").Select(type => type.Id).ToHashSet();
        var previewSchema = previewOwnGeometry == null ? null : state.WideSchema;
        var previewSymbol = previewSchema?.ByName("Symbol");
        var ids = state.ElementIds;
        int RuntimeId(long source) => ids?.Key(source) ?? unchecked((int)source);
        Func<long, int> replayId = source => ids == null ? unchecked((int)source)
            : ids.TryGetKey(source, out int key) ? key
            : throw new InvalidOperationException("A decoded geometry record referred to an unregistered element ID.");
        int eligible = 0, built = 0;
        bool useWorkers = !state.FineCircularEdges && !state.KeepSurfaces;
        using var pipeline = useWorkers ? BrowserSourceGeometry.QueueFactory?.Invoke(schema, includeDetailLevels) : null;
        var dispatch = useWorkers && pipeline == null ? BrowserSourceGeometry.WorkerFactory?.Invoke(schema, includeDetailLevels) : null;
        using var batches = dispatch == null && pipeline == null ? null : new BrowserSourceGeometry.Batch(dispatch, ids, Apply,
            archiveGeometry: state.PartitionScratch != null, pipeline: pipeline, advanceRecords: advanceRecords,
            sceneMeshFactsOnly: !includeDetailLevels && state.ShareEqualVertices && state.GrepBlocks.SceneMeshFactsOnly);
        var buffer = pipeline == null ? null : new PartitionFraming.SegmentBuffer();
        foreach (var frame in partitions)
        {
            if (frame == null) continue;
            BrowserSourceGeometry.QueuedSource? queued = null;
            int header = frame.IdWidth + 2 * sizeof(uint);
            foreach (var record in frame.Items)
            {
                int length = record.Length - header - sizeof(uint);
                if (record.Channel != 103 || record.Owner > long.MaxValue || length < sizeof(ushort))
                    continue;
                if (!sourceTypes.Contains(frame.ReadBodyClass(record))) continue;
                eligible++;
                var payload = record with { Offset = record.Offset + header, Length = length };
                if (buffer != null && frame.Segments is PartitionChunks { Store: not null } chunks)
                {
                    queued ??= new BrowserSourceGeometry.QueuedSource(chunks);
                    batches!.Add(queued.Read(payload, buffer));
                    continue;
                }
                var (data, start, _) = frame.Bytes(payload, out var stored, boundUncachedRead: true);
                var job = new BrowserSourceGeometry.Job((long)record.Owner, data, start, length, stored);
                if (batches == null) Apply(job, null);
                else batches.Add(job);
            }
        }
        batches?.Flush();
        if (batches != null)
        {
            Console.WriteLine($"IOExtend source geometry workers: {batches.Accepted} of {eligible} records applied, {batches.Deferred} deferred");
            if (pipeline != null)
                Console.WriteLine($"IOExtend geometry queue: {batches.MaxQueued} queued, {batches.LocalWithPendingPackets} local records with packets pending, {batches.OverlappedChunks} chunks classified while waiting");
        }
        diag?.WriteLine($"Source scene geometry: {built} of {eligible} GRep records produced geometry");

        void Apply(BrowserSourceGeometry.Job job, BrowserSourceGeometry.Result? result)
        {
            int owner = RuntimeId(job.Owner);
            var geometry = result is { } decoded ? decoded.Geometry : ReadLocally();
            if (geometry == null) return;
            built++;
            // A worker's reply for the archive holds the faces encoded and only the head of the geometry beside them.
            var encoded = result?.Encoding ?? default;
            if (previewOwnGeometry != null && previewSymbol != null && geometry.Instances.Count == 0
                && (geometry.Faces.Count > 0 || !encoded.IsEmpty)
                && state.ElemTable.ContainsKey((uint)owner)
                && state.HeaderCategories.TryGetValue((uint)owner, out var category) && category is int categoryId
                && state.HeaderDesignOption((uint)owner) == -1
                && state.NativeRootClassNames.TryGetValue((uint)owner, out string? className)
                && previewSchema!.ByName(className) is { } rootClass && !previewSchema.IsSubclassOf(rootClass.Id, previewSymbol.Id)
                && state.NativeParams.TryGetValue((uint)owner, out var native)
                && HasPreviewPlacement(native.Fields)
                && state.HeaderBoundingBoxes.GetValueOrDefault((uint)owner) is { Present: true, Box: { Length: 6 } headerBox }
                && ContainsGeometryBounds(headerBox, geometry.BoundingBox))
            {
                var body = encoded.IsEmpty ? geometry : new BrowserGRepWire(encoded).ReadRecord(0, encoded.Length);
                if (body.Faces.Count > 0 && !previewOwnGeometry(owner, categoryId, body)) previewOwnGeometry = null;
            }
            var stored = job.Stored;
            if (stored == null && state.PartitionScratch is { } scratch)
                stored = new PartitionChunks.Block(job.Data, job.Start, job.Length, scratch);
            BlockParser.ApplyGRepBlock(state.GrepBlocks, (uint)owner, geometry, stored, (uint)job.Length,
                source: new(reader, replayId, owner), encoded: encoded,
                deferredSceneRank: result?.DeferredSceneRank);

            GRepData? ReadLocally()
            {
                var (data, start) = job.OpenInput();
                return reader.ReadSceneGeometry(data, start, job.Length, owner, RuntimeId);
            }
        }

    }

    private static void ReadNarrowGridAxes(RootStorage root, ParsingState state, TextWriter? diag)
    {
        if (PagedGzipStream.Read(root, "Formats", "Latest") is not { } schemaBytes) return;
        GridAxisReader reader;
        try
        {
            var schema = TfSchemaReader.Parse(schemaBytes);
            reader = new GridAxisReader(schema, EntitySchemaReader.Read(root, schema));
        }
        catch (FormatException)
        {
            diag?.WriteLine("Grid paths: Formats/Latest does not parse for the datum field walk");
            return;
        }
        ReadNarrowGridAxes(state, reader);
    }

    internal static void ReadNarrowGridAxes(ParsingState state, GridAxisReader reader)
    {
        var blocks = new Dictionary<uint, (byte[] Data, int Offset, int Size, ushort Class)?>();
        void Collect(byte[] data, int start, uint size, ushort classId, uint owner)
        {
            if (!blocks.TryAdd(owner, (data, start + 12, (int)size, classId))) blocks[owner] = null;
        }
        if (state.ReadsFramedRecords)
        {
            foreach (var frame in state.FramedPartitions!)
                foreach (var record in frame!.Items)
                {
                    if (record.Channel != 102 || record.Length < 20 || record.Owner > int.MaxValue) continue;
                    uint owner = (uint)record.Owner;
                    if (!state.AllKnownIds.Contains(owner)) continue;
                    ushort classId = frame.ReadBodyClass(record);
                    if (!reader.IsGrid(classId)) continue;
                    var (data, start) = frame.ReadItem(record);
                    Collect(data, start, (uint)(record.Length - 16), classId, owner);
                }
        }
        else
            TfStreamWalker.Walk(state.Chunks, state.AllKnownIds, (data, start, size, cls, owner) =>
            {
                if (size >= 4 && state.AllKnownIds.Contains(owner) && reader.IsGrid(cls))
                    Collect(data, start, (uint)size, cls, owner);
            });
        foreach (var (id, block) in blocks)
            if (block is { } b)
                reader.Read(id, b.Data, b.Offset, b.Size, b.Class);
        state.GridAxes = reader.Build();
    }

    /// <summary>The document units of a file read by the schema walk: the units element named by Global/Latest, its FormatOptions and the
    /// persisted schema maps (see <see cref="WideDocument"/>), recorded where the Revit 2022 reader records the same facts. A file of the
    /// Revit 2020 layout has no schema maps; its Length option is the first display unit of the units element.</summary>
    private static void ReadWideDocumentUnits(RootStorage root, ParsingState state, SchemaDocument schemaDocument,
        Dictionary<uint, WideRootRead> roots, TextWriter? diag)
    {
        void Fail(string reason)
        {
            state.WideLengthUnitIssue = reason;
            diag?.WriteLine($"Wide document units: {reason}");
        }
        string? failure = "Global/Latest is missing or rejected by CRC/length decoding";
        if (PagedGzipStream.Read(root, "Global", "Latest") is not { } latest
            || WideDocument.Read(latest, schemaDocument, out failure) is not { } document)
        {
            Fail($"Global/Latest has no readable units element and schema maps ({failure})");
            return;
        }
        state.OwnDocumentUnitsElemId = document.UnitsElemId;
        if (document.Units != null && document.Parameters != null)
            RecordOwnDocumentSchemas(state, new TfBlockDeserializer.DocumentSchemaPrefix(0, 0, 0, document.Units, document.Parameters, [], [], []), diag);
        if (!roots.TryGetValue(document.UnitsElemId, out var block) || block.Copies != null
            || block.UnitsRecords is not { } records || !state.NativeParams.TryGetValue(document.UnitsElemId, out var np))
        {
            int count = block == null ? 0 : block.Copies?.Count ?? 1;
            Fail($"no unique decoded UnitsElem block for id {document.UnitsElemId} (blocks {count})");
            return;
        }
        if (!np.Fields.TryGetValue("m_id", out int owner) || (uint)owner != document.UnitsElemId
            || !np.Fields.TryGetValue("m_famId", out int family) || !np.Fields.TryGetValue("m_docAccess", out int access))
        {
            Fail($"the UnitsElem block {document.UnitsElemId} has no matching owner fields");
            return;
        }
        if (document.Units == null)
        {
            string? legacyIssue = "the UnitsElem is not document accessible";
            if (access == 1) state.WideLengthUnit = WideDocument.LegacyLengthUnit(records, out legacyIssue);
            if (state.WideLengthUnit == null) Fail(legacyIssue!);
            else diag?.WriteLine($"Wide document units: UnitsElem {document.UnitsElemId}, display unit layout, length {state.WideLengthUnit}");
            return;
        }
        if (WideDocument.UnitOptions(records) is not { } options)
        {
            Fail($"the UnitsElem block {document.UnitsElemId} does not have the format option shape");
            return;
        }
        // kept apart from OwnUnitOptions, which the continuous walk revokes when its reading of the block differs
        string? issue = "the UnitsElem is not document accessible";
        if (access == 1) state.WideLengthUnit = ProjectLengthUnits.StoredLengthUnit(options, out issue);
        if (state.WideLengthUnit == null) state.WideLengthUnitIssue = issue;
        state.OwnUnitOptions[document.UnitsElemId] = (1, new TfBlockDeserializer.UnitsElemOptions(document.UnitsElemId, family, access, 0, 0, options));
        state.WideUnitsElemAwaitingCopy = document.UnitsElemId;
        diag?.WriteLine($"Wide document units: UnitsElem {document.UnitsElemId}, {options.Options.Length} format options, unit schemas {document.Units.Entries.Length}");
    }

    internal PartitionChunks DecompressPartitions(RootStorage root, TextWriter? diag,
        out Dictionary<uint, OwnPartitionParts.WallParts>? ownPartitionWallParts,
        out List<IReadOnlyList<byte[]>> partitionStreams, out List<PartitionFraming.Framed?> framedStreams,
        out bool staleCopiesRemoved,
        out (IReadOnlyDictionary<ulong, int>? Current, IReadOnlyDictionary<ulong, int>? UnroutedTypePartitions,
            IReadOnlyDictionary<ulong, int>? Table) routes,
        bool collectFamilyStorage = false, IProgress<RvtReadProgress>? progress = null, PartitionChunks.Backing? backing = null,
        IReadOnlyDictionary<string, (long Raw, long Payload)>? partitionPageLengths = null, bool collectWallParts = true)
    {
        staleCopiesRemoved = false;
        if (!root.TryOpenStorage("Partitions", out var partStor))
            throw new RvtInputException("truncated-or-damaged", "The file has no Partitions storage.");
        var partEntries = partStor.EnumerateEntries()
            .Where(e => e.Type == EntryType.Stream)
            .OrderByDescending(e => e.Length)
            .ToList();
        if (partEntries.Count == 0) throw new InvalidOperationException("No stream found in Partitions storage");
        progress?.Report(new("partitions", 0, partEntries.Count));

        var decompressor = new ChunkDecompressor();
        var allChunks = new PartitionChunks(backing);
        partitionStreams = new List<IReadOnlyList<byte[]>>();
        framedStreams = [];
        ownPartitionWallParts = null;
        // the exact framing of the partition streams (PartitionFraming), when the class table names its marker classes and the id width is known
        var formats = FormatsSchema.TryRead(root);
        var release = formats == null ? null : SchemaRelease.Effective(
            SchemaRelease.Saved(BasicFileInfoReader.Read(root).GetValueOrDefault("RevitVersion")), SchemaRelease.FromSchema(formats));
        var framingIdWidth = SchemaRelease.IdWidth(release);
        var framingTags = formats == null ? null : PartitionFraming.TagsOf(formats, allowUnsigned: true);
        if (formats != null && framingTags is { Unsigned: true })
        {
            // An older schema without a recognized release still declares the width of its element id.
            if (ElemTableLayout.DisagreesWithRelease(formats)) framingIdWidth = null;
            else if (framingIdWidth is null) framingIdWidth = ElemTableLayout.IdWidth(formats);
        }
        var framing = framingTags is { } tags && framingIdWidth is int width ? (Tags: tags, IdWidth: width)
            : ((PartitionFraming.Tags Tags, int IdWidth)?)null;

        var routingLog = _options.ResolveCurrentCopies ? diag : null;
        var routingInputs = partEntries.Count > 1 ? ReadRoutingInputs(root, formats, routingLog) : null;
        // When the census would walk the streams with the framing the chunks are cut by, it is taken from the cut streams after the
        // loop, and the pruning waits for it: every stream is read and inflated once instead of twice.
        bool reuseFraming = routingInputs is { Census: var census } && framing == (census.Tags, census.IdWidth);
        var routing = routingInputs != null && !reuseFraming
            ? PlanRecordRouting(routingInputs, partStor, partEntries.Select(e => e.Name).ToList(), routingLog,
                recoverTypeIds: collectFamilyStorage, streamInput: backing != null)
            : null;
        var staleByPartition = _options.ResolveCurrentCopies && routing != null
            ? RecordRouting.StaleByPartition(routing.Census, routing.Current) : null;
        var physicalLengths = reuseFraming ? new List<long>(partEntries.Count) : null;
        var framingFailures = reuseFraming ? new List<string?>(partEntries.Count) : null;

        ushort? entityCellTag = collectFamilyStorage && framing != null && formats?.IdOf("ESEntityCell") is > 0 and <= ushort.MaxValue and int cell
            ? (ushort)cell : null;

        var inflate = backing != null && BrowserInflatePartitionMembersInto is { } dispatch
            ? new PartitionFraming.InflateBuffers(dispatch) : null;
        foreach (var partEntry in partEntries)
        {
            diag?.WriteLine($"Partitions stream: '{partEntry.Name}' ({partEntry.Length:N0} bytes)");
            using var partStream = partStor.OpenStream(partEntry.Name);
            var raw = backing == null ? ReadRawPartition(partStream) : null;

            // Saved format 9 with a single partition. Reuse the walk when both readers use the same framing.
            // Only the export keeps the provenance that these digests confirm; a scene read leaves them out.
            bool readWallParts = collectWallParts && partEntries.Count == 1 && partEntry.Name == "0";
            string? wallFailure = null;
            OwnPartitionParts.Collector? wallCollector = null;
            if (readWallParts)
            {
                var wallClasses = formats == null ? null : OwnPartitionParts.ClassesOf(formats);
                if (wallClasses == null || ElemTableLayout.IdWidth(formats!) is not int framingWidth)
                    wallFailure = "the schema lacks the framing or wall classes";
                else if (framing == (wallClasses.Tags, framingWidth))
                    wallCollector = new OwnPartitionParts.Collector(wallClasses, framingWidth);
                else
                    ownPartitionWallParts = raw == null
                        ? OwnPartitionParts.Read(partStream, wallClasses, framingWidth, out wallFailure)
                        : OwnPartitionParts.Read(raw, wallClasses, framingWidth, out wallFailure);
            }

            long? verifiedPayloadLength = partitionPageLengths != null
                && partitionPageLengths.TryGetValue(partEntry.Name, out var pageLength) && pageLength.Raw == partStream.Length
                    ? pageLength.Payload : null;
            var chunks = CutPartitionCore(raw, partStream, framing, decompressor, out var stats, out string? framingFailure,
                out var framed, entityCellTag, backing, partEntry.Name, wallCollector, verifiedPayloadLength,
                trackKeyedRecords: reuseFraming, inflateInto: inflate);
            chunks.StreamName = "Partitions/" + partEntry.Name;
            if (wallCollector != null)
            {
                wallFailure = wallCollector.Failure ?? framingFailure;
                if (framed != null) ownPartitionWallParts = wallCollector.Finish();
            }
            if (readWallParts)
                diag?.WriteLine($"  Own partition wall parts: {ownPartitionWallParts?.Count.ToString() ?? "unavailable"} ({wallFailure ?? "exact"})");
            int? partitionNumber = int.TryParse(partEntry.Name, out int parsedPartition) ? parsedPartition : null;
            if (framed != null && partitionNumber is int partNum)
                framed = framed with { Partition = partNum };
            physicalLengths?.Add(partStream.Length);
            framingFailures?.Add(framingFailure);
            RecordStream("Partitions/" + partEntry.Name, partStream.Length, stats.Members, stats.Decoded, stats.Failed, stats.Recovered, stats.Unverified,
                Enumerable.Range(0, chunks.Count).Sum(index => (long)PartitionChunks.LengthAt(chunks, index)));
            diag?.WriteLine(framingFailure == null ? $"  Chunks: {chunks.Count} segments of the exact framing"
                : $"  Chunks: {chunks.Count} decompressed by a search for gzip members (framing: {framingFailure})");
            if (!reuseFraming)
            {
                chunks = PruneRoutedPartition(chunks, ref framed, partEntry.Name, partitionNumber, routing?.Census,
                    staleByPartition, diag, ref staleCopiesRemoved);
                allChunks.AddRange(chunks);
            }
            partitionStreams.Add(chunks);
            framedStreams.Add(framed);
            progress?.Report(new("partitions", partitionStreams.Count, partEntries.Count));
        }

        if (reuseFraming)
        {
            routing = CensusFromChunks(routingInputs!, partStor, partEntries.Select(e => e.Name).ToList(), framedStreams,
                framingFailures!, physicalLengths!, routingLog, collectFamilyStorage, streamInput: backing != null);
            staleByPartition = _options.ResolveCurrentCopies && routing != null
                ? RecordRouting.StaleByPartition(routing.Census, routing.Current) : null;
            for (int index = 0; index < partEntries.Count; index++)
            {
                var framed = framedStreams[index];
                string name = partEntries[index].Name;
                int? partition = int.TryParse(name, out int number) ? number : null;
                var chunks = PruneRoutedPartition((PartitionChunks)partitionStreams[index], ref framed,
                    name, partition, routing?.Census, staleByPartition, diag, ref staleCopiesRemoved);
                partitionStreams[index] = chunks;
                framedStreams[index] = framed;
                allChunks.AddRange(chunks);
            }
        }
        routes = (routing?.Current, routing?.UnroutedTypePartitions, TableRoutes(routingInputs));
        diag?.WriteLine($"Total chunks: {allChunks.Count} decompressed");
        return allChunks;
    }

    /// <summary>The partition the element table and document increment table name for each row whose last modification routes to one
    /// (<see cref="DocumentIncrementTable.Route"/>), or null when those tables did not decode.</summary>
    private static Dictionary<ulong, int>? TableRoutes(RoutingInputs? inputs)
    {
        if (inputs == null) return null;
        var routes = new Dictionary<ulong, int>();
        foreach (var row in inputs.Rows)
            if (row.LastModificationDate is int episode && DocumentIncrementTable.Route(inputs.Table, episode) is int partition)
                routes[(ulong)row.Id] = partition;
        return routes;
    }

    private static PartitionChunks PruneRoutedPartition(PartitionChunks chunks, ref PartitionFraming.Framed? framed,
        string name, int? partition, RecordRouting.Census? census, Dictionary<int, List<(long Start, int Length)>>? staleByPartition,
        TextWriter? diag, ref bool staleCopiesRemoved)
    {
        if (census == null || staleByPartition == null || partition is not int number
            || !staleByPartition.TryGetValue(number, out var stale)) return chunks;
        if (framed != null) RecordRouting.Drop(framed.Items, stale);
        if (RecordRouting.PrunePartition(chunks, census.SegmentLengths[number], stale) is not { } pruned)
        {
            diag?.WriteLine($"  Record routing: the chunks of {name} are not the framed segments; {stale.Count} stale records kept");
            return chunks;
        }
        if (framed != null && ReferenceEquals(framed.Segments, chunks))
            framed = RecordRouting.OnPruned(framed, pruned, stale);
        staleCopiesRemoved = true;
        diag?.WriteLine($"  Record routing: {stale.Count} records of {name} are not the current copy and were removed");
        return pruned;
    }

    private static byte[] ReadRawPartition(Stream stream)
    {
        stream.Position = 0;
        var raw = new byte[stream.Length];
        stream.ReadExactly(raw);
        return raw;
    }

    /// <summary>The chunks of a partition stream: when its framing holds (<see cref="PartitionFraming"/>), the output of each segment, every one a
    /// gzip member checked by its CRC and length, and <paramref name="framingFailure"/> null; otherwise the members a search for gzip headers
    /// finds, with the recovery of damaged ones (<see cref="ChunkDecompressor"/>), and the reason the framing does not hold.</summary>
    internal static IReadOnlyList<byte[]> CutPartition(byte[] raw, (PartitionFraming.Tags Tags, int IdWidth)? framing, ChunkDecompressor decompressor,
        out (int Members, int Decoded, int Failed, int Recovered, int Unverified) stats, out string? framingFailure, out PartitionFraming.Framed? framed,
        ushort? familyEntityCellTag = null, OwnPartitionParts.Collector? wallCollector = null, bool countKeyedRecords = false)
        => CutPartitionCore(raw, null, framing, decompressor, out stats, out framingFailure, out framed, familyEntityCellTag, null,
            wallCollector: wallCollector, trackKeyedRecords: countKeyedRecords);

    private static PartitionChunks CutPartitionCore(byte[]? raw, Stream? stream, (PartitionFraming.Tags Tags, int IdWidth)? framing,
        ChunkDecompressor decompressor, out (int Members, int Decoded, int Failed, int Recovered, int Unverified) stats,
        out string? framingFailure, out PartitionFraming.Framed? framed, ushort? familyEntityCellTag, PartitionChunks.Backing? backing,
        string? partition = null, OwnPartitionParts.Collector? wallCollector = null, long? verifiedPayloadLength = null,
        bool trackKeyedRecords = false, PartitionFraming.InflateBuffers? inflateInto = null)
    {
        var segments = new PartitionChunks(backing);
        var items = new List<PartitionFraming.ProjectItem>();
        var familyAnnotations = new List<(string Key, PartitionFraming.ProjectItem Item)>();
        var familyItems = new List<PartitionFraming.FamilyItem>();
        int keyedRecords = 0;
        var familyKeys = familyEntityCellTag.HasValue ? new HashSet<string>(StringComparer.Ordinal) : null;
        byte[]? cellTagBytes = familyEntityCellTag is ushort tag ? BitConverter.GetBytes(tag) : null;
        framed = null;
        framingFailure = "the class table names no framing classes or the id width is not known";
        if (framing is var (tags, idWidth))
        {
            void Collect(PartitionFraming.Record r)
            {
                wallCollector?.Observe(r);
                if (trackKeyedRecords && r.Block != 0 && r.Channel == 101
                    && r.Owner != (idWidth == 8 ? ulong.MaxValue : uint.MaxValue)) keyedRecords++;
                if (r.Block == 0 && r.Owner != (idWidth == 8 ? ulong.MaxValue : uint.MaxValue))
                    items.Add(new(r));
                else if (familyKeys != null && r.Key.Length != 0 && r.Channel == 102)
                {
                    familyKeys.Add(r.Key);
                    if (r.Body.Span.IndexOf(cellTagBytes!) >= 0)
                        familyItems.Add(new(r.Key, new(r.Channel, r.Owner, r.Offset, r.Item.Length)));
                }
                if (r.Block != 0 && r.Channel == 102 && idWidth == 4 && r.Body.Length >= 2
                    && BitConverter.ToUInt16(r.Body.Span) is 838 or 1860 or 1862 or 2050 or 3927)
                    familyAnnotations.Add((r.Key, new(r.Channel, r.Owner, r.Offset, r.Item.Length)));
            }
            bool exact;
            if (raw == null)
                exact = PartitionFraming.WalkStream(stream!, tags, idWidth, Collect, out framingFailure, out _,
                    onSegment: segments.AddBorrowed, inflateBatch: BrowserInflatePartitionMembers,
                    verifiedPayloadLength: verifiedPayloadLength, inflateInto: inflateInto);
            else
            {
                var resident = new List<byte[]>();
                exact = PartitionFraming.Walk(raw, tags, idWidth, Collect, out framingFailure, out _, segmentBytes: resident);
                if (exact) foreach (var segment in resident) segments.Add(segment);
            }
            if (exact)
            {
                stats = (segments.Count, segments.Count, 0, 0, 0);
                framed = new PartitionFraming.Framed(segments, items, idWidth)
                {
                    FamilyEntityCandidates = familyItems, FamilyKeys = familyKeys, FamilyAnnotationItems = familyAnnotations,
                    KeyedRecordCount = keyedRecords, Unsigned = tags.Unsigned,
                };
                return segments;
            }
        }
        // The gzip recovery scanner still requires one contiguous compressed partition.
        if (raw == null && stream!.Length > Array.MaxLength)
            throw RvtContainerCheck.ArrayLengthLimit("Partitions/" + partition, stream.Length);
        var chunks = decompressor.DecompressAll(raw ?? ReadRawPartition(stream!));
        stats = decompressor.LastStats;
        var recovered = new PartitionChunks(backing);
        foreach (var chunk in chunks) recovered.Add(chunk);
        return recovered;
    }

    private sealed record RoutingPlan(RecordRouting.Census Census, Dictionary<ulong, int> Current,
        IReadOnlyDictionary<ulong, int>? UnroutedTypePartitions);
    private sealed record RoutingInputs(RecordRouting.Census Census, List<ElemTableLayout.Row> Rows, DocumentIncrementTable.Table Table);

    /// <summary>An empty census with the element table and the increment table it is routed by, or null with the reason in the
    /// diagnostics when the schema, the element table or the increment table does not decode.</summary>
    private static RoutingInputs? ReadRoutingInputs(RootStorage root, FormatsSchema? schema, TextWriter? diag)
    {
        var census = RecordRouting.Begin(schema, out var failure);
        if (census == null) { diag?.WriteLine($"Record routing: not applied ({failure})"); return null; }
        if (PagedGzipStream.Read(root, "Global", "ElemTable") is not { } elemTable || ElemTableLayout.TryParse(elemTable, schema!) is not { } rows)
        { diag?.WriteLine("Record routing: not applied (ElemTable does not decode by the schema)"); return null; }
        if (PagedGzipStream.Read(root, "Global", "DocumentIncrementTable") is not { } incrementBytes
            || DocumentIncrementTable.TryParse(incrementBytes, schema!, out failure) is not { } table)
        { diag?.WriteLine($"Record routing: not applied (DocumentIncrementTable: {failure ?? "missing"})"); return null; }
        return new(census, rows, table);
    }

    /// <summary>The current copy of every element that several partition streams hold (<see cref="RecordRouting"/>), with the census
    /// taken by a walk of its own over every stream; null with the reason in the diagnostics when a stream's framing does not hold.</summary>
    private static RoutingPlan? PlanRecordRouting(RoutingInputs inputs, Storage partStor, IReadOnlyList<string> names, TextWriter? diag,
        bool recoverTypeIds, bool streamInput)
    {
        var census = inputs.Census;
        foreach (string name in names)
        {
            if (!int.TryParse(name, out int partition)) { diag?.WriteLine($"Record routing: not applied (partition stream '{name}')"); return null; }
            using var stream = partStor.OpenStream(name);
            bool collected = streamInput ? RecordRouting.CollectStream(census, partition, stream, out string? failure)
                : RecordRouting.Collect(census, partition, ReadRawPartition(stream), out failure);
            if (!collected)
            { diag?.WriteLine($"Record routing: not applied (framing of partition {name}: {failure})"); return null; }
        }
        return FinishRouting(inputs, diag, recoverTypeIds);
    }

    /// <summary>The routing of <see cref="PlanRecordRouting"/> with the census taken from the streams the reader has already cut by
    /// the same framing (<see cref="RecordRouting.TryCollectFramed"/>). A stream whose framing failed gives the reason the census walk
    /// would give; only a case the cut streams cannot answer (two streams with one partition number) walks the streams again.</summary>
    private static RoutingPlan? CensusFromChunks(RoutingInputs inputs, Storage partStor, IReadOnlyList<string> names,
        IReadOnlyList<PartitionFraming.Framed?> framed, IReadOnlyList<string?> framingFailures, IReadOnlyList<long> streamLengths,
        TextWriter? diag, bool recoverTypeIds, bool streamInput)
    {
        for (int index = 0; index < names.Count; index++)
        {
            if (!int.TryParse(names[index], out _)) { diag?.WriteLine($"Record routing: not applied (partition stream '{names[index]}')"); return null; }
            if (framed[index] == null)
            { diag?.WriteLine($"Record routing: not applied (framing of partition {names[index]}: {framingFailures[index]})"); return null; }
        }
        if (!RecordRouting.TryCollectFramed(inputs.Census, inputs.Rows, framed, streamLengths))
            return PlanRecordRouting(inputs, partStor, names, diag, recoverTypeIds, streamInput);
        diag?.WriteLine("Record routing: census taken from the framed partition streams");
        return FinishRouting(inputs, diag, recoverTypeIds);
    }

    private static RoutingPlan FinishRouting(RoutingInputs inputs, TextWriter? diag, bool recoverTypeIds)
    {
        var (census, rows, table) = inputs;
        var current = RecordRouting.Current(census, rows, table);
        diag?.WriteLine($"Record routing: {current.Count} elements are held by several partitions; {census.KeyedRecords} keyed-block records are not project elements");
        return new RoutingPlan(census, current, recoverTypeIds
            ? FramedElementTypes.TypePartitionsWithoutRoutedCopy(census.Holders, rows, table)
            : null);
    }

    private void RecordStream(string name, long rawBytes, int members, int decoded, int failed, int recovered, int unverified, long unpackedBytes = 0)
    {
        if (_options.Diagnostics == null) return;
        if (_options.Diagnostics.Streams.Any(s => s.Name == name)) return;
        _options.Diagnostics.Streams.Add(new StreamRecord(name, rawBytes, members, decoded, failed, recovered, unverified, unpackedBytes));
    }

    private void RecordStop(string name, string where)
    {
        DiagnosticSink.WriteLine($"{name}: {where}");
        if (_options.Diagnostics?.Streams.FindIndex(s => s.Name == name) is >= 0 and int index)
            _options.Diagnostics.Streams[index] = _options.Diagnostics.Streams[index] with { StoppedEarly = where };
    }

    // Keep the inflated arrays out of the caller's stack during model assembly.
    // The browser scans it conservatively even after scratch has taken its copy.
    internal Dictionary<string, TfClassRegistry.TfClassDef>? AppendFormatsAndGlobal(
        RootStorage root, PartitionChunks chunks, TextWriter? diag)
    {
        Dictionary<string, TfClassRegistry.TfClassDef>? tfSchemas = null;
        var formats = DecompressStorage(root, "Formats", diag);
        if (formats.Count > 0)
        {
            foreach (var chunk in formats) chunks.Add(chunk);
            try
            {
                tfSchemas = TfClassRegistry.Parse(formats[0]);
                diag?.WriteLine($"Tf class schemas: {tfSchemas.Count} classes, {tfSchemas.Values.Sum(c => c.Fields.Count)} fields");
            }
            catch (Exception ex) when (MalformedInput.Is(ex))
            {
                diag?.WriteLine($"Tf class schemas unavailable ({ex.GetType().Name})");
            }
            formats.Clear();
        }
        foreach (var chunk in DecompressStorage(root, "Global", diag)) chunks.Add(chunk);
        return tfSchemas;
    }

    private List<byte[]> DecompressStorage(RootStorage root, string storageName, TextWriter? diag)
    {
        try
        {
            var stor = root.OpenStorage(storageName);
            var decompressor = new ChunkDecompressor();
            var allChunks = new List<byte[]>();
            foreach (var entry in stor.EnumerateEntries().Where(e => e.Type == EntryType.Stream))
            {
                // Skip ElemTable (already parsed separately) and small index streams
                if (entry.Name == "ElemTable" || entry.Length < 100) continue;
                using var stream = stor.OpenStream(entry.Name);
                var raw = new byte[stream.Length];
                stream.ReadExactly(raw);
                try
                {
                    // Global/Formats page framing must be removed before CRC-checked inflation.
                    if (PagedGzipStream.Decompress(raw) is { } exact)
                    {
                        diag?.WriteLine($"{storageName}/{entry.Name}: exact paged decode ({exact.Length:N0} bytes)");
                        RecordStream($"{storageName}/{entry.Name}", raw.Length, 1, 1, 0, 0, 0, exact.Length);
                        allChunks.Add(exact);
                        continue;
                    }
                    var chunks = decompressor.DecompressAll(raw);
                    var (members, decodedMembers, failedMembers, recoveredMembers, unverifiedMembers) = decompressor.LastStats;
                    RecordStream($"{storageName}/{entry.Name}", raw.Length, members, decodedMembers, failedMembers, recoveredMembers, unverifiedMembers,
                        chunks.Sum(chunk => (long)chunk.Length));
                    if (chunks.Count > 0)
                    {
                        diag?.WriteLine($"{storageName}/{entry.Name}: {chunks.Count} chunks ({raw.Length:N0} bytes)");
                        allChunks.AddRange(chunks);
                    }
                }
                catch (Exception ex) when (MalformedInput.Is(ex))
                {
                    diag?.WriteLine($"{storageName}/{entry.Name}: skipped, not decodable ({ex.GetType().Name}: {ex.Message})");
                    RecordStream($"{storageName}/{entry.Name}", raw.Length, 1, 0, 1, 0, 0);
                }
            }
            return allChunks;
        }
        catch (Exception ex) when (MalformedInput.Is(ex))
        {
            diag?.WriteLine($"{storageName}: unreadable ({ex.GetType().Name}: {ex.Message})");
            return [];
        }
    }

    /// <summary>The episode list of Global/History. The exact paged decode
    /// (<see cref="PagedGzipStream"/>) is used when it succeeds; a stream longer than one page
    /// otherwise inflates past a page segment into wrong records. The chunk decoder remains the
    /// fallback for streams the exact decode rejects.</summary>
    private EpisodeTableParseResult ReadEpisodeTable(RootStorage root, TextWriter? diag, FileSchema? wideSchema = null)
    {
        if (PagedGzipStream.Read(root, "Global", "History", out long rawLength) is { } exact)
        {
            diag?.WriteLine($"Global/History: exact paged decode ({exact.Length:N0} bytes)");
            RecordStream("Global/History", rawLength, 1, 1, 0, 0, 0, exact.Length);
            return ParseEpisodeGuids(new List<byte[]> { exact }, diag, wideSchema);
        }
        return ParseEpisodeGuids(DecompressNamedStream(root, "Global", "History", diag), diag, wideSchema);
    }

    /// <summary>Decompress a single named stream nested inside a storage (e.g. the "History"
    /// stream inside the "Global" storage). Unlike <see cref="DecompressStorage"/> this targets
    /// one specific stream rather than enumerating everything a storage holds. Mirrors
    /// <see cref="DecompressStorage"/>'s degrade-to-empty behavior: a missing storage/stream or
    /// a decompression failure never throws, it just yields an empty list.</summary>
    private List<byte[]> DecompressNamedStream(RootStorage root, string storageName, string streamName, TextWriter? diag)
    {
        try
        {
            var stor = root.OpenStorage(storageName);
            using var stream = stor.OpenStream(streamName);
            var raw = new byte[stream.Length];
            stream.ReadExactly(raw);
            var decompressor = new ChunkDecompressor();
            var chunks = decompressor.DecompressAll(raw);
            var (members, decodedMembers, failedMembers, recoveredMembers, unverifiedMembers) = decompressor.LastStats;
            RecordStream($"{storageName}/{streamName}", raw.Length, members, decodedMembers, failedMembers, recoveredMembers, unverifiedMembers,
                chunks.Sum(chunk => (long)chunk.Length));
            diag?.WriteLine($"{storageName}/{streamName}: {chunks.Count} chunks ({raw.Length:N0} bytes)");
            return chunks;
        }
        catch (Exception ex) when (MalformedInput.Is(ex))
        {
            diag?.WriteLine($"{storageName}/{streamName}: unreadable ({ex.GetType().Name}: {ex.Message})");
            RecordStream($"{storageName}/{streamName}", 0, 1, 0, 1, 0, 0);
            return [];
        }
    }

    // Global/History episode GUID table layout. The stream opens with a fixed 102-byte header (8-byte signature + 6 bytes +
    // two u32 fields at offsets 14/18 + five 16-byte GUID slots at 22/38/54/70/86), followed by a variable-length "extra" u32
    // list whose element count sits at offset 102, followed by a single u32 (X) immediately before the record array, then
    // back-to-back fixed-stride records (16-byte GUID + 1-byte tag) with no per-record padding:
    //
    //   base = 110 + 4 * u32@102        (110 = 102-byte header + 4-byte extra-count + 4-byte X)
    //   X    = u32@(base - 4)
    //   records start at base, stride 17
    //
    // GUID byte order is little-endian, i.e. C# new Guid(byte[]) applied directly to the 16 raw bytes.
    /// <summary>Byte offset of the u32 giving the length, in u32 units, of the "extra" list that
    /// follows the fixed 102-byte header. The record-array base is <c>110 + 4 * u32@102</c>.</summary>
    private const int EpisodeTableExtraCountOffset = 102;
    /// <summary>Fixed distance from the stream start to the record array when the "extra" list is
    /// empty: the 102-byte fixed header, plus the 4-byte extra-count field itself, plus the
    /// 4-byte <c>X</c> field that immediately precedes the record array.</summary>
    private const int EpisodeTableBaseFixedLength = 110;

    /// <summary>The five GUID slots of the fixed header at 22/38/54/70/86 hold DocumentHistory's
    /// m_creationGUID, m_detachGUID, m_upgradeGUID, m_previousUpgradeGUID and m_saveAsGUID, in
    /// schema order. The detach GUID is the document GUID of the export ids: on detached models only
    /// m_detachGUID reproduces the project, site, building and storey GlobalIds.</summary>
    internal const int EpisodeTableDetachGuidOffset = 38;
    private const int DocumentHistoryClassId = 1186;

    private static Guid? ReadDetachGuid(byte[] chunk)
    {
        var fields = TfBlockDeserializer.SerializationFields(DocumentHistoryClassId);
        if (fields == null
            || !fields.Select(field => field.Name).Where(name => name.EndsWith("GUID", StringComparison.Ordinal))
                .SequenceEqual(new[] { "m_creationGUID", "m_detachGUID", "m_upgradeGUID", "m_previousUpgradeGUID", "m_saveAsGUID" })
            || chunk.Length < EpisodeTableDetachGuidOffset + 16)
            return null;
        var guid = new Guid(chunk.AsSpan(EpisodeTableDetachGuidOffset, 16));
        return guid == Guid.Empty ? null : guid;
    }
    /// <summary>Record size: 16-byte GUID + 1-byte tag.</summary>
    private const int EpisodeTableStride = 17;
    /// <summary>Literal header signature that opens a genuine episode GUID table. Anything at Global/History that
    /// doesn't start with these exact bytes is not the table (corrupt data, an unrelated stream, or a future format
    /// reusing the same path) and must not be parsed as one.</summary>
    private static readonly byte[] EpisodeTableHeaderSignature = { 0xA2, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00 };

    /// <summary>Result of <see cref="ParseEpisodeGuids"/>: the ordered episode GUID table plus
    /// <c>X</c>, the u32 read from the 4 bytes immediately preceding the record array (null when
    /// no valid table was found). <c>X</c> reads as the document's lifetime episode counter;
    /// callers that need <c>N = X - 1</c> (e.g. <c>index = N - creationDate</c>) read it from here.
    /// This type only carries the value.</summary>
    internal sealed class EpisodeTableParseResult
    {
        public List<string> Guids { get; init; } = new();
        public uint? X { get; init; }
        /// <summary>DocumentHistory.m_detachGUID, the second GUID slot of the fixed header
        /// (<see cref="EpisodeTableDetachGuidOffset"/>); null without a valid table, when the
        /// schema does not declare the slot order, or when the slot is empty.</summary>
        public Guid? DetachGuid { get; init; }
    }

    /// <summary>
    /// Parses the document's episode GUID table from the decompressed Global/History stream:
    /// slot index -&gt; GUID, plus <c>X</c> (see <see cref="EpisodeTableParseResult"/>). A missing stream, a stream whose first
    /// bytes don't match <see cref="EpisodeTableHeaderSignature"/> (this is what confirms the bytes are the table), a stream
    /// too short to hold the u32 extra-count field, a computed record-array base beyond the end of the stream, or a base
    /// that leaves no whole record, all degrade cleanly to an empty table with a null <c>X</c>; this never throws.
    /// The trailing bytes after the last full record are intentionally not validated: the tail size differs between files
    /// whose tables parse cleanly under the same base/stride.
    /// Internal (not private) so unit tests can feed synthetic byte buffers directly.
    /// </summary>
    internal static EpisodeTableParseResult ParseEpisodeGuids(IReadOnlyList<byte[]> historyChunks, TextWriter? diag,
        FileSchema? wideSchema = null)
    {
        // The table opens with the DocumentHistory class id (a number of the file's own schema) and the constant 1.
        byte[] signature = EpisodeTableHeaderSignature;
        if (wideSchema != null)
        {
            if (wideSchema.ByName("DocumentHistory") is not { } documentHistory) return new EpisodeTableParseResult();
            signature = [.. BitConverter.GetBytes((ushort)documentHistory.Id), .. EpisodeTableHeaderSignature[2..]];
        }
        var result = new List<string>();
        uint? x = null;
        Guid? detachGuid = null;
        int usedBase = -1;
        bool sawHeaderMismatch = false;
        bool sawBaseOutOfRange = false;
        var tagCounts = new Dictionary<byte, int>();
        foreach (var chunk in historyChunks)
        {
            if (chunk.Length < signature.Length
                || !chunk.AsSpan(0, signature.Length).SequenceEqual(signature))
            {
                sawHeaderMismatch = true;
                continue;
            }

            // Need the 4 bytes at EpisodeTableExtraCountOffset to compute the record-array base.
            if (chunk.Length < EpisodeTableExtraCountOffset + 4)
            {
                sawBaseOutOfRange = true;
                continue;
            }

            uint extraCount = LittleEndianBytes.U32(chunk, EpisodeTableExtraCountOffset);
            // extraCount comes straight from file bytes (corrupt input is possible); widen to
            // long before multiplying so a huge value can't wrap a 32-bit computation into
            // something that looks in-range.
            long baseLong = EpisodeTableBaseFixedLength + 4L * extraCount;
            if (baseLong > chunk.Length)
            {
                sawBaseOutOfRange = true;
                continue;
            }
            int baseOffset = (int)baseLong;

            var chunkResult = new List<string>();
            var chunkTagCounts = new Dictionary<byte, int>();
            for (int off = baseOffset; off + 16 <= chunk.Length; off += EpisodeTableStride)
            {
                var raw = new byte[16];
                Array.Copy(chunk, off, raw, 0, 16);
                chunkResult.Add(new Guid(raw).ToString("D"));

                // Tag byte, when present: reported as a diagnostic statistic only; it is not constant,
                // so it cannot be used to reject individual records.
                int tagOff = off + 16;
                if (tagOff < chunk.Length)
                {
                    byte tag = chunk[tagOff];
                    chunkTagCounts[tag] = chunkTagCounts.GetValueOrDefault(tag) + 1;
                }
            }
            if (chunkResult.Count > 0)
            {
                // X sits in the 4 bytes immediately before the record array; only trust it once
                // we know the base actually led to real records (chunkResult.Count > 0) rather
                // than landing exactly at the end of the stream.
                result = chunkResult;
                tagCounts = chunkTagCounts;
                x = LittleEndianBytes.U32(chunk, baseOffset - 4);
                detachGuid = wideSchema == null ? ReadDetachGuid(chunk) : null; // the slot order is validated for the 2022 schema only
                usedBase = baseOffset;
                break;
            }
            else
            {
                // Header + extra-count matched but the computed base left no whole record (e.g.
                // it landed exactly at chunk.Length): still degrade cleanly.
                sawBaseOutOfRange = true;
            }
        }

        if (result.Count > 0)
        {
            string tagStats = string.Join(", ", tagCounts.OrderByDescending(kv => kv.Value)
                .Select(kv => $"0x{kv.Key:X2}={kv.Value}"));
            diag?.WriteLine($"Episode GUIDs: {result.Count} (base={usedBase}, X={x}, tags: {tagStats})");
        }
        else if (sawHeaderMismatch)
        {
            diag?.WriteLine("Episode GUIDs: 0 (header signature mismatch, not the episode table)");
        }
        else if (sawBaseOutOfRange)
        {
            diag?.WriteLine("Episode GUIDs: 0 (computed record-array base out of range, not a valid episode table)");
        }
        else
        {
            diag?.WriteLine("Episode GUIDs: 0");
        }
        return new EpisodeTableParseResult { Guids = result, X = x, DetachGuid = detachGuid };
    }

    internal static (PartitionChunks NonRecords, bool[] IsNonRecordChunk, bool ScannedBlocks) ClassifyAndParseRecords(
        PartitionChunks chunks, ParsingState state, TextWriter? diag,
        IProgress<RvtReadProgress>? progress = null) => new RecordScan(chunks, state, progress).Finish(diag);

    internal sealed class EarlyCaptions(int count)
    {
        internal Dictionary<Guid, string> Captions { get; } = [];
        internal bool[] HasLayout { get; } = new bool[count];

        internal void Scan(int index, ReadOnlySpan<byte> bytes)
        {
            // Owner lookup needs the finished element index. A valid layout, even one with an
            // empty caption, may precede a marked layout at the same sentinel.
            var found = ScanRawParameterCaptions(bytes, null, out _, out bool hasLayout);
            Add(index, hasLayout, found);
        }

        internal void Add(int index, bool hasLayout, Dictionary<Guid, string>? found)
        {
            HasLayout[index] = hasLayout;
            if (found != null)
                foreach (var (guid, caption) in found) Captions.TryAdd(guid, caption);
        }
    }

    // The source geometry reader only updates GRep blocks and the runtime ID map.
    // After the wide header walk, record parsing uses a fixed set of known IDs and
    // independent fields. Publish the combined scan results after both reads finish.
    internal sealed class RecordScan
    {
        private readonly PartitionChunks chunks, records, other;
        private readonly ParsingState state;
        private readonly IProgress<RvtReadProgress>? progress;
        private readonly Stopwatch? clock;
        private readonly bool[] isNonRecordChunk;
        private readonly ElementRecordFieldStore? fields;
        private readonly (int Offset, bool IsR25)[]? anchors;
        private readonly int partitionRecordRangeCount;
        private readonly bool reuseReadBuffer, scanBlocks;
        private readonly ParsingState? recordScans, otherScans;
        private readonly PartitionChunks.ChunkMemoryScan scan;
        private int next;

        private readonly EarlyCaptions? captions;

        internal RecordScan(PartitionChunks chunks, ParsingState state, IProgress<RvtReadProgress>? progress,
            EarlyCaptions? captions = null)
        {
            this.captions = captions;
            this.chunks = chunks;
            this.state = state;
            this.progress = progress;
            records = new PartitionChunks(chunks.Store);
            other = new PartitionChunks(chunks.Store);
            isNonRecordChunk = new bool[chunks.Count];
            partitionRecordRangeCount = state.ReadsFramedRecords ? 0 : state.PartitionChunkCount;
            fields = chunks.Store is { } backing ? new ElementRecordFieldStore(backing) : null;
            clock = progress == null ? null : Stopwatch.StartNew();
            if (chunks.Count > 0) progress?.Report(new("element-records", 0, chunks.Count));
            if (chunks.Store == null)
            {
                anchors = new (int Offset, bool IsR25)[chunks.Count];
                Parallel.For(0, chunks.Count, i => anchors[i] = FindAnchor(chunks[i], state.AllKnownIds));
            }
            reuseReadBuffer = fields != null && Environment.GetEnvironmentVariable("RVTIO_REUSE_RECORD_READ_BUFFER") == "1";
            // Preserve non-record chunk priority even when interleaved on disk.
            scanBlocks = fields != null && !reuseReadBuffer && !state.CollectPrintGraphics;
            if (scanBlocks)
            {
                recordScans = new ParsingState { WideSchema = state.WideSchema, R22View = state.R22View };
                otherScans = new ParsingState { WideSchema = state.WideSchema, R22View = state.R22View };
            }
            scan = (index, chunk) => ParseRecordChunk(index, chunk, found: null);
        }

        internal static (int Offset, bool IsR25) FindAnchor(ReadOnlySpan<byte> chunk, HashSet<uint> knownIds)
        {
            int offset = RecordParser.FindAnchoredR22Record(chunk, knownIds);
            if (offset >= 0) return (offset, false);
            // The chunks of a file read by its own layout hold their records in the framing of the 2022 layout alone.
            return TfBlockDeserializer.FileViewActive ? (-1, false) : (RecordParser.FindAnchoredR25Record(chunk, knownIds), true);
        }

        internal bool Advance(BrowserRecordScan.Findings? found = null, ReadOnlyMemory<byte>? workerBytes = null)
        {
            if (next == chunks.Count) return false;
            int i = next++;
            // A chunk without records and tables needs no second read.
            if (found is { Anchor: < 0, Tables: BrowserRecordScan.Tables.None }) ParseRecordChunk(i, default, found);
            // Without an answer of a worker, the bytes read for it are scanned here.
            else if (workerBytes is { } ready) ParseRecordChunk(i, ready, found);
            else if (found != null) chunks.ScanChunk(i, (index, chunk) => ParseRecordChunk(index, chunk, found));
            else if (reuseReadBuffer || scanBlocks) chunks.ScanChunk(i, scan);
            else ParseRecordChunk(i, chunks[i], found: null);
            if (clock != null && (i + 1 == chunks.Count || clock.ElapsedMilliseconds >= 500))
            {
                progress!.Report(new("element-records", i + 1, chunks.Count));
                clock.Restart();
            }
            return true;
        }

        private void ParseRecordChunk(int index, ReadOnlyMemory<byte> chunk, BrowserRecordScan.Findings? found)
        {
            if (found == null) captions?.Scan(index, chunk.Span);
            else captions?.Add(index, found.HasCaptionLayout, found.Captions);
            var (offset, isR25) = found != null ? (found.Anchor, found.IsR25)
                : anchors == null ? FindAnchor(chunk.Span, state.AllKnownIds) : anchors[index];
            if (offset >= 0)
            {
                var reference = chunks.Reference(index);
                records.Add(reference);
                List<(int Start, int End)>? accepted = index < partitionRecordRangeCount ? [] : null;
                if (isR25)
                    RecordParser.ParseChunkR25(chunk, state, chunks, index, fields, offset, accepted);
                else
                    RecordParser.ParseChunk(chunk, state, chunks, index, fields, offset, accepted);
                if (accepted is { Count: > 0 })
                    (state.LegacyRecordRanges ??= new(ReferenceEqualityComparer.Instance))[reference] = accepted;
            }
            else
            {
                other.Add(chunks.Reference(index));
                isNonRecordChunk[index] = true;
            }
            // The record keeps its scratch location. Finish the byte-only scans
            // before the same bounded read buffer is returned to the pool.
            if (scanBlocks)
                ScanScratchChunk(chunk.Span, isNonRecordChunk[index] ? otherScans! : recordScans!, knownIds: null,
                    found?.Tables ?? BrowserRecordScan.Tables.All, namesAndBipStrings: !state.ProjectNamesAndBipStringsRead);
        }

        internal (PartitionChunks NonRecords, bool[] IsNonRecordChunk, bool ScannedBlocks) Finish(TextWriter? diag,
            Func<byte[], BrowserNameScan.IQueue?>? openQueue = null)
        {
            // The known ids stay the same until every record is read, so the workers answer as the reader would. They know the class numbers
            // of Revit 2022 alone, so the chunks of a file read by its own layout are scanned here.
            if (scanBlocks && next < chunks.Count && openQueue != null && !TfBlockDeserializer.FileViewActive)
            {
                using var queue = openQueue(BrowserNameScan.PackIndex(state.AllKnownIds, null));
                if (queue != null)
                {
                    using var pipeline = new BrowserRecordScan.Pipeline(chunks, next, queue);
                    while (next < chunks.Count)
                    {
                        int index = next;
                        var found = pipeline.Take(index);
                        Advance(found, pipeline.Bytes(index));
                        pipeline.Release(index);
                    }
                }
            }
            while (next < chunks.Count) Advance();
            fields?.Seal();
            if (scanBlocks)
            {
                MergeSceneScans(state, otherScans!);
                MergeSceneScans(state, recordScans!);
            }
            state.RecordChunks = records;
            state.NonRecordChunks = other;
            if (diag != null)
            {
                int extraCount = 0;
                foreach (uint id in state.Records.Keys)
                    if (!state.ElemTable.ContainsKey(id)) extraCount++;
                diag.WriteLine($"Records: {state.Records.Count} ({state.Records.Count - extraCount} in ElemTable + {extraCount} discovered)");
            }
            return (other, isNonRecordChunk, scanBlocks);
        }
    }

    /// <summary>Records exact terminal-name provenance only for the three type-side
    /// classes. A second owned block makes the source ambiguous and permanently clears its
    /// value; instance-side and every other class are ignored.</summary>
    internal static void RecordTypeNameSource(
        ParsingState state, uint fullClassIdx, uint elementId, string? terminalName)
    {
        Dictionary<uint, (int BlockCount, string? TerminalName)>? source =
            fullClassIdx switch
            {
                0xFFFF0200 => state.CompoundStructureTypeNameSource,
                0xFFFF077B => state.FloorTypeNameSource,
                0xFFFF0286 => state.CeilingTypeNameSource,
                _ => null,
            };
        if (source == null)
            return;

        if (source.TryGetValue(elementId, out var existingSource))
        {
            source[elementId] = (existingSource.BlockCount + 1, null);
        }
        else
        {
            source[elementId] = (1, terminalName);
        }
    }

    internal static void RecordCurtainFamilyHost(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 1794)) return;
        var host = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
                ? TfBlockDeserializer.ExtractCurtainFamilyHost(data, start, size, classId) : null;
        AddCurtainFamilyHost(state, owner, host);
    }

    private static void AddCurtainFamilyHost(ParsingState state, uint owner, TfBlockDeserializer.CurtainFamilyHost? host)
    {
        state.CurtainFamilyHostSource[owner] = state.CurtainFamilyHostSource.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null) : (1, host);
    }

    internal static void RecordBasicWallTypeFunction(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 513)) return;
        int? value = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractBasicWallTypeFunction(data, start, size, classId, out int function)
                ? function : null;
        state.BasicWallTypeFunctions[owner] = state.BasicWallTypeFunctions.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null) : (1, value);
    }

    internal static void RecordStackedWallTypeRoot(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.IsExactStackedWallTypeRoot(data, start, size, classId))
            state.StackedWallTypeOwners.Add(owner);
    }

    /// <summary>Records a curtain-wall function only when the complete owning block is
    /// validated to be an exact NewCurtainWallType root with a matching serialized owner id.</summary>
    internal static void RecordNewCurtainWallTypeFunction(
        ParsingState state, byte[] segment, int blockStart, uint dataSize,
        ushort classId, uint elementId)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 513)) return;
        int? value = blockStart >= 0
            && blockStart <= segment.Length - 4
            && LittleEndianBytes.U32(segment, blockStart) == elementId
            && TfBlockDeserializer.TryExtractNewCurtainWallTypeFunction(
                segment, blockStart, dataSize, classId, out int function)
                    ? function : null;
        state.NewCurtainWallTypeFunctions[elementId] =
            state.NewCurtainWallTypeFunctions.TryGetValue(elementId, out var old)
                ? (old.BlockCount + 1, null) : (1, value);
    }

    internal static void RecordNewCurtainWallTypeName(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.ExtractNewCurtainWallTypeName(data, start, size, classId) is string name)
            state.NewCurtainWallTypeNames[owner] = name;
    }

    internal static void RecordGroupMembers(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId == 1322 && start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.ExtractGroupMembers(data, start, size, classId) is { } members)
            state.GroupMembers[owner] = members;
    }

    internal static void RecordBasicWallTypeName(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.ExtractBasicWallTypeName(data, start, size, classId) is string name)
            state.BasicWallTypeNames[owner] = name;
    }

    internal static void RecordWallSweepReferenceSource(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        bool ownerMatches = start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner;
        if (TfBlockDeserializer.IsSubclassOf(classId, 363))
        {
            int? typeId = ownerMatches ? TfBlockDeserializer.ExtractWallSweepTypeId(data, start, size, classId) : null;
            state.WallSweepTypeIds[owner] = state.WallSweepTypeIds.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, null) : (1, typeId);
        }
        if (TfBlockDeserializer.IsSubclassOf(classId, 106))
        {
            string? name = ownerMatches ? TfBlockDeserializer.ExtractCorniceTypeName(data, start, size, classId) : null;
            state.CorniceTypeNames[owner] = state.CorniceTypeNames.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, null) : (1, name);
        }
    }

    internal static void RecordFamilySymbolReferenceSource(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner,
        TfBlockDeserializer.WallCompleteInputRead? complete = null, bool includeCurtainHost = false)
    {
        RecordOwnFamilyCutoutInputs(state, data, start, size, classId, owner, complete);
        bool ownerMatches = start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner;
        if (TfBlockDeserializer.IsSubclassOf(classId, 1794))
        {
            (int? MasterId, TfBlockDeserializer.CurtainFamilyHost? CurtainHost)? root = null;
            int? typeId = !includeCurtainHost && ownerMatches
                ? TfBlockDeserializer.ExtractFamilyInstanceSymbolId(data, start, size, classId) : null;
            var computed = ownerMatches
                ? TfBlockDeserializer.ExtractComputedFamilySymbol(data, start, size, classId, out root, includeCurtainHost)
                : null;
            // Every copy counts for curtain membership, even when the symbol is unchanged.
            if (includeCurtainHost)
            {
                if (root is { } shared)
                {
                    typeId = shared.MasterId;
                    AddCurtainFamilyHost(state, owner, shared.CurtainHost);
                }
                else
                {
                    RecordCurtainFamilyHost(state, data, start, size, classId, owner);
                    if (ownerMatches) typeId = TfBlockDeserializer.ExtractFamilyInstanceSymbolId(data, start, size, classId);
                }
            }
            // A root that reads the same class, type, symbol, placement and host as the one before confirms nothing different (a file
            // saved in several increments keeps the old copy of an instance whose other fields changed), so it does not make the
            // instance ambiguous. A root that differs in any of them still does.
            if (RepeatsInstanceRoot(state, owner, classId, typeId, computed)) return;
            state.FamilyInstanceSymbolIds[owner] = state.FamilyInstanceSymbolIds.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, null) : (1, typeId);
            state.ComputedFamilySymbols[owner] = state.ComputedFamilySymbols.TryGetValue(owner, out var prior)
                ? (prior.BlockCount + 1, null) : (1, computed);
        }
        if (TfBlockDeserializer.IsSubclassOf(classId, 106))
        {
            string? name = ownerMatches ? TfBlockDeserializer.ExtractFamilySymbolName(data, start, size, classId) : null;
            state.FamilySymbolNames[owner] = state.FamilySymbolNames.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, null) : (1, name);
        }
        if (TfBlockDeserializer.IsSubclassOf(classId, 37))
        {
            if (state.ComputedSymbolTargetClasses.TryGetValue(owner, out var prior))
            {
                state.ComputedSymbolTargetClasses[owner] = (prior.BlockCount + 1, null);
                return;
            }
            ushort? kind = ownerMatches
                && TfBlockDeserializer.TryExtractOwnElementClass(data, start, size, classId, out int ownId)
                && ownId == owner ? classId : null;
            state.ComputedSymbolTargetClasses[owner] = (1, kind);
        }
    }

    /// <summary>The placement search looks for a transform followed by an id. In the layout of a file's own release the
    /// transform of the group an instance belongs to can stand the same way, so the symbol and the placement that the
    /// instance's own InstanceInfo stores take the place of a pair that names another symbol.</summary>
    internal static void ApplyExactInstancePlacements(ParsingState state)
    {
        if (!state.ReadsOwnLayout) return;
        foreach (uint owner in state.FamilyInstanceTransforms.Keys.ToArray())
            if (state.ComputedFamilySymbols.TryGetValue(owner, out var own) && own.BlockCount == 1
                && own.Symbol is { SymbolId: > 0, Transform: { Length: 12 } transform } symbol
                && symbol.SymbolId != state.FamilyInstanceTransforms[owner].SymbolId)
                state.FamilyInstanceTransforms[owner] = new FamilyInstanceData { Trf = [.. transform], SymbolId = symbol.SymbolId };
    }

    internal static bool RepeatsInstanceRoot(ParsingState state, uint owner, ushort classId, int? typeId,
        TfBlockDeserializer.ComputedFamilySymbol? computed)
    {
        if (typeId is null || computed is null
            || !state.FamilyInstanceSymbolIds.TryGetValue(owner, out var ids) || ids.BlockCount != 1 || ids.TypeId != typeId
            || !state.ComputedFamilySymbols.TryGetValue(owner, out var symbols) || symbols.BlockCount != 1 || symbols.Symbol is not { } first
            || !state.ComputedSymbolTargetClasses.TryGetValue(owner, out var kind) || kind.BlockCount != 1 || kind.ClassId != classId)
            return false;
        return first.SymbolId == computed.SymbolId && first.HostId == computed.HostId
            && first.SubInstanceCount == computed.SubInstanceCount && first.InsertOrientation == computed.InsertOrientation
            && (first.Transform is null ? computed.Transform is null
                : computed.Transform is not null && first.Transform.AsSpan().SequenceEqual(computed.Transform));
    }

    internal static void RecordSystemTypeRoot(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner,
        TfBlockDeserializer.NativeParams? decodedBlock = null)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 106)) return;
        int? discriminator = null;
        bool exact = start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractSystemTypeRoot(data, start, size, classId, out discriminator, decodedBlock);
        bool mep = classId is 3227 or 3181 or 3217 or 3130 or 3135;
        string? mepName = exact && mep ? TfBlockDeserializer.ExtractMepTypeName(data, start, size, classId) : null;
        // A pipe, flex pipe, pipe insulation or cable tray type can occur twice in the stream (two root blocks).
        // A repeat that reads the same class, discriminator and name confirms nothing different.
        if (mepName != null
            && state.SystemTypeRoots.TryGetValue(owner, out var sameRoot) && sameRoot == (1, classId, discriminator)
            && state.MepTypeNames.TryGetValue(owner, out var sameName) && sameName == (1, classId, mepName))
            return;
        // the field walk of a 64-bit-id file records the root of a type once; the same block seen again by the block scan would count it twice
        if (state.WideSchema == null || !state.SystemTypeRoots.ContainsKey(owner))
            state.SystemTypeRoots[owner] = state.SystemTypeRoots.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, (ushort)0, null)
                : (1, exact ? classId : (ushort)0, exact ? discriminator : null);
        if (classId is 3718 or 3697 or 3736)
        {
            string? name = exact ? TfBlockDeserializer.ExtractStairComponentTypeName(data, start, size, classId) : null;
            state.StairComponentTypeNames[owner] = state.StairComponentTypeNames.TryGetValue(owner, out var previous)
                ? (previous.BlockCount + 1, (ushort)0, null) : (1, classId, name);
        }
        if (classId == 110)
        {
            string? name = exact ? TfBlockDeserializer.ExtractDuctTypeName(data, start, size, classId) : null;
            state.DuctTypeNames[owner] = state.DuctTypeNames.TryGetValue(owner, out var previous)
                ? (previous.BlockCount + 1, null) : (1, name);
        }
        if (mep)
            state.MepTypeNames[owner] = state.MepTypeNames.TryGetValue(owner, out var previousMep)
                ? (previousMep.BlockCount + 1, (ushort)0, null) : (1, classId, mepName);
    }

    internal static void RecordSystemOccurrenceTypeId(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner,
        TfBlockDeserializer.NativeParams? decodedBlock = null)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 363)) return;
        bool ownerMatches = start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner;
        int? typeId = ownerMatches ? TfBlockDeserializer.ExtractSystemOccurrenceTypeId(data, start, size, classId, decodedBlock) : null;
        // A repeated block of an MEP curve that names the same type of the same class confirms nothing different.
        if (typeId is > 0 && TfBlockDeserializer.IsSubclassOf(classId, 602)
            && state.SystemOccurrenceTypeIds.TryGetValue(owner, out var same) && same == (1, classId, typeId))
            return;
        // A schema alone cannot resolve duplicate legacy roots.
        if (state.SchemaSystemOccurrenceOwners.Contains(owner)) return;
        state.SystemOccurrenceTypeIds[owner] = state.SystemOccurrenceTypeIds.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, (ushort)0, null) : (1, classId, typeId);
    }

    internal static void RecordMaterialName(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 2486) return;
        bool framed = start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner;
        string? name = framed ? TfBlockDeserializer.ExtractMaterialName(data, start, size, classId) : null;
        state.MaterialNames[owner] = state.MaterialNames.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, name);
        int cutPatternId = -1, surfacePatternId = -1;
        int? surfacePatternColor = null, cutPatternColor = null;
        bool patterns = framed && TfBlockDeserializer.TryExtractMaterialPatterns(
            data, start, size, classId, out cutPatternId, out surfacePatternId, out surfacePatternColor,
            out cutPatternColor);
        state.MaterialPatterns[owner] = state.MaterialPatterns.TryGetValue(owner, out var oldPatterns)
            ? (oldPatterns.BlockCount + 1, oldPatterns.CutPatternId, oldPatterns.SurfacePatternId,
                oldPatterns.SurfacePatternColor, oldPatterns.CutPatternColor)
            : (1, patterns ? cutPatternId : -1, patterns ? surfacePatternId : -1, surfacePatternColor,
                patterns ? cutPatternColor : null);
    }

    internal static void RecordFillPattern(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 1851) return;
        string? name = null;
        List<TfBlockDeserializer.PatternGrid>? grids = null;
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractFillPattern(data, start, size, classId, out name, out grids);
        state.FillPatterns[owner] = state.FillPatterns.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, old.Name, old.Grids)
            : (1, read ? name : null, read ? grids : null);
    }

    internal static void RecordPlanViewRange(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        // PlanViewRange2 is a nested object of the view's block (captured by ExtractParams), not an element
        // block of its own; this hook stays for files that serialize it as a separate record.
        if (classId != 2974) return;
        double[]? offsets = null;
        int[]? levelIds = null;
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractPlanViewRange(data, start, size, classId, out offsets, out levelIds);
        state.PlanViewRanges[owner] = state.PlanViewRanges.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, old.Offsets ?? offsets, old.LevelIds ?? levelIds)
            : (read ? 1 : 0, read ? offsets : null, read ? levelIds : null);
    }

    internal static void RecordGraphicsStyle(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 2050) return;
        bool hasStyle = state.GraphicsStyles.TryGetValue(owner, out var old);
        // Only a drawing takes the pens.
        bool hasPen = state.GraphicsStylePens.TryGetValue(owner, out var oldPen) || state.SceneOnly;
        int category = 0, styleOwner = 0, type = 0, pen = 0, color = 0, pattern = 0, material = 0;
        bool read = (!hasStyle || !hasPen) && start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractGraphicsStyleFull(data, start, size, classId,
                out category, out styleOwner, out type, out pen, out color, out pattern, out material);
        state.GraphicsStyles[owner] = hasStyle
            ? (old.BlockCount + 1, null, 0)
            : (1, read ? material : null, read ? category : 0);
        if (state.SceneOnly) return;
        state.GraphicsStylePens[owner] = hasPen
            ? (oldPen.BlockCount + 1, null, null, null, null, null, null)
            : (1, read ? category : null, read ? styleOwner : null, read ? type : null,
                read ? pen : null, read ? color : null, read ? pattern : null);
    }

    internal static void RecordPenWidthTable(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 2948) return;
        Dictionary<int, double[]> rows = new();
        double[] draft = [];
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractPenWidthTable(data, start, size, classId,
                out rows, out draft);
        state.PenWidthTables[owner] = state.PenWidthTables.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null, null)
            : (1, read ? rows : null, read ? draft : null);
    }

    internal static void RecordLinePattern(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 2325) return;
        string name = "";
        List<(double Data, int Type)> segs = new();
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractLinePattern(data, start, size, classId, out name, out segs);
        state.LinePatterns[owner] = state.LinePatterns.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null, null)
            : (1, read ? name : null, read ? segs : null);
    }

    internal static void RecordLevelDatum(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 2299) return;
        TfBlockDeserializer.LevelDatum? datum = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            ? TfBlockDeserializer.TryExtractLevelDatum(data, start, size, classId)
            : null;
        state.LevelDatums[owner] = state.LevelDatums.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, datum);
    }

    internal static void RecordGridCenterCategory(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 2109) return;
        int? categoryId = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            ? TfBlockDeserializer.TryExtractGridCenterCategory(data, start, size, classId)
            : null;
        state.GridCenterCategories[owner] = state.GridCenterCategories.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, categoryId);
    }

    internal static void RecordTitleBlockLines(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 1829) return;
        List<TfBlockDeserializer.TitleBlockLine> lines = new();
        List<TfBlockDeserializer.TitleBlockText> texts = new();
        List<TfBlockDeserializer.TitleBlockLabel> labels = new();
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractTitleBlockSymbol(data, start, size, classId,
                out lines, out texts, out labels);
        state.TitleBlockLines[owner] = state.TitleBlockLines.TryGetValue(owner, out var oldLines)
            ? (oldLines.BlockCount + 1, null)
            : (1, read ? lines : null);
        state.TitleBlockTexts[owner] = state.TitleBlockTexts.TryGetValue(owner, out var oldTexts)
            ? (oldTexts.BlockCount + 1, null)
            : (1, read ? texts : null);
        state.TitleBlockLabels[owner] = state.TitleBlockLabels.TryGetValue(owner, out var oldLabels)
            ? (oldLabels.BlockCount + 1, null)
            : (1, read ? labels : null);
    }

    internal static void RecordScheduleInstance(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 3532) return;
        TfBlockDeserializer.ScheduleInstancePlacement placement = new(0, 0, 0);
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractScheduleInstance(data, start, size, classId, out placement);
        state.ScheduleInstances[owner] = state.ScheduleInstances.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, read ? placement : null);
    }

    internal static void RecordScheduleTable(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 1012) return;
        TfBlockDeserializer.ScheduleTableDef table = new(new(), 0, false, false, false, false, 0, 0, 0, new(), new(), 0);
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractScheduleTable(data, start, size, classId, out table);
        state.ScheduleTables[owner] = state.ScheduleTables.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, read ? table : null);
    }

    internal static void RecordSheetRevisions(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 995) return;
        List<int> revisionIds = new();
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractSheetRevisions(data, start, size, classId, out revisionIds);
        state.SheetRevisions[owner] = state.SheetRevisions.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, read ? revisionIds : null);
    }

    internal static void RecordSectionViews(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 3545) return;
        TfBlockDeserializer.SectionViewdata viewdata = new(0, 0, null);
        bool read = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
            && TfBlockDeserializer.TryExtractSectionViewdata(data, start, size, classId, out viewdata);
        state.SectionViews[owner] = state.SectionViews.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, read ? viewdata : null);
    }

    internal static void RecordCategoryName(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 632) return;
        string? name = start >= 0 && start <= data.Length - 4
            && LittleEndianBytes.U32(data, start) == owner
                ? TfBlockDeserializer.ExtractCategoryName(data, start, size, classId)
                : null;
        state.CategoryNames[owner] = state.CategoryNames.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, name);
    }

    private static void RecordHostCuts(ParsingState state, byte[] data, int start, uint size,
        ushort cls, uint owner, HostData? host = null)
    {
        if (!state.HostCuttingElementIds.ContainsKey(owner))
        {
            List<(ushort ClassId, int ElementId, bool Cutout)>? steps;
            List<uint>? ids;
            if (host != null) (ids, steps) = (host.Cutters, host.Steps);
            else ids = TfBlockDeserializer.ExtractCuttingElementIdsAndSteps(data, start, size, cls, out steps)
                ?? TfBlockDeserializer.ExtractCuttingElementIds(data, start, size, cls);
            if (ids != null)
            {
                state.HostCuttingElementIds[owner] = ids;
                if (steps != null) state.HostCutOutSteps[owner] = steps;
            }
        }
        // A later root can still supply the layout when the first one supplied only IDs.
        if (!state.HostCutOutSteps.ContainsKey(owner)
            && TfBlockDeserializer.ExtractCutOutStepsWithLayoutSearch(data, start, size, cls) is { } searchedSteps)
        {
            state.HostCutOutSteps[owner] = searchedSteps;
            state.HostCutOutStepsFromLayoutSearch.Add(owner);
        }
    }

    internal static void RecordWallJoinedToTop(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner, HostData? host = null)
    {
        if (classId is not (3524 or 361)) return;
        int[]? targets = null;
        bool? joinedToTop = null, joinedToBase = null;
        if (start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner)
        {
            if (host != null) (joinedToTop, targets, joinedToBase) = (host.JoinedToTop, host.Targets, host.JoinedToBase);
            else joinedToTop = TfBlockDeserializer.ExtractWallJoinedToTop(data, start, size, classId, out _, out targets, out joinedToBase);
        }
        state.WallJoinedToTop[owner] = state.WallJoinedToTop.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null, null, null)
            : (1, joinedToTop, targets, joinedToBase);
    }

    internal static void RecordWallEndJoins(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner, HostData? host = null)
    {
        if (classId is not (3524 or 361)) return;
        string? failure = "owner";
        List<TfBlockDeserializer.WallEndJoin>? joins = null;
        if (start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner)
        {
            if (host != null) (joins, failure) = (host.Joins, host.JoinFailure);
            else joins = TfBlockDeserializer.ExtractWallEndJoins(data, start, size, classId, out failure);
        }
        if (joins == null && failure != null)
            state.WallEndJoinFailures[failure] = state.WallEndJoinFailures.GetValueOrDefault(failure) + 1;
        state.WallEndJoins[owner] = state.WallEndJoins.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, joins);
    }

    internal static void RecordRoofOrRailingReferenceSource(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        bool ownerMatches = start >= 0 && start <= data.Length - 4 && LittleEndianBytes.U32(data, start) == owner;
        if (TfBlockDeserializer.IsSubclassOf(classId, 363) || TfBlockDeserializer.IsSubclassOf(classId, 485))
        {
            int? typeId = ownerMatches ? TfBlockDeserializer.ExtractRoofOrRailingTypeId(data, start, size, classId) : null;
            state.RoofOrRailingTypeIds[owner] = state.RoofOrRailingTypeIds.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, classId, null) : (1, classId, typeId);
        }
        if (TfBlockDeserializer.IsSubclassOf(classId, 106))
        {
            string? name = ownerMatches ? TfBlockDeserializer.ExtractRoofOrRailingTypeName(data, start, size, classId) : null;
            state.RoofOrRailingTypeNames[owner] = state.RoofOrRailingTypeNames.TryGetValue(owner, out var old)
                ? (old.BlockCount + 1, classId, null) : (1, classId, name);
        }
    }

    /// <summary>Records exact named CompoundStructure layers only for the owning
    /// 0xFFFF0286 CompoundCeilingType root. Every matching root contributes to the
    /// count; a malformed first root or any duplicate permanently clears Layers.</summary>
    internal static void RecordCeilingCompoundStructureLayerSource(
        ParsingState state, byte[] segment, int blockStart, uint dataSize,
        ushort classId, uint elementId)
    {
        if (classId != 646
            || blockStart < 0
            || blockStart > segment.Length - 16
            || LittleEndianBytes.U32(segment, blockStart) != elementId
            || BlockHeader.Narrow.ClassWord(segment, blockStart) != 0xFFFF0286)
            return;
        // the record walk of a file with its own schema has read this type's structure (RecordWideHostTypeStructure)
        if (state.ReadsOwnLayout && state.CeilingCompoundStructureLayerSource.TryGetValue(elementId, out var wide)
            && wide.Layers != null) return;

        RawCompoundStructureLayer[]? layers =
            TfBlockDeserializer.TryExtractCompoundCeilingLayers(
                segment, blockStart, dataSize, classId, out var decoded)
                ? decoded
                : null;
        if (state.CeilingCompoundStructureLayerSource.TryGetValue(
            elementId, out var existing))
        {
            state.CeilingCompoundStructureLayerSource[elementId] =
                (existing.BlockCount + 1, null);
        }
        else
        {
            state.CeilingCompoundStructureLayerSource[elementId] = (1, layers);
        }
    }

    private static void ReadOwnDocumentUnits(RootStorage root, ParsingState state, TextWriter? diag)
    {
        byte[]? data = PagedGzipStream.Read(root, "Global", "Latest");
        if (data == null)
        {
            state.OwnDocumentUnitsElemId = null;
            RecordOwnDocumentSchemas(state, null, diag);
            diag?.WriteLine("Own document units unavailable: Global/Latest missing or rejected by CRC/length decoding");
            return;
        }
        var link = TfBlockDeserializer.ExtractOwnDocumentUnitsLink(data, out string? failure);
        state.OwnDocumentUnitsElemId = link?.UnitsElemId;
        diag?.WriteLine(link == null ? $"Own document units unavailable: {failure}"
            : $"Own document UnitsElem: {link.UnitsElemId}; unique complete document root: {state.OwnDocumentUnitOptions != null}");
        var schemas = TfBlockDeserializer.ExtractOwnDocumentSchemas(data, out string? schemaFailure);
        RecordOwnDocumentSchemas(state, schemas, diag);
        diag?.WriteLine(schemas == null ? $"Own document schemas unavailable: {schemaFailure}"
            : $"Own document schemas: units={schemas.Units.Entries.Length}, parameters={schemas.Parameters.Entries.Length}");
    }

    internal static void RecordOwnDocumentSchemas(ParsingState state,
        TfBlockDeserializer.DocumentSchemaPrefix? schemas, TextWriter? diag)
    {
        state.OwnDocumentSchemas = schemas == null ? null : (schemas.Units, schemas.Parameters);
        state.OwnDocumentSiFactors = null;
        state.OwnDocumentUnitCores = null;
        state.OwnDocumentUnitConversions = null;
        if (schemas == null) return;
        state.OwnDocumentSiFactors = UnitSchemaEvaluator.EvaluateOwn(schemas.Units, out string? failure);
        diag?.WriteLine(state.OwnDocumentSiFactors == null ? $"Own document SI projection unavailable: {failure}"
            : $"Own document SI factors: {state.OwnDocumentSiFactors.Count}; not public/internal-unit conversion");
        if (state.OwnDocumentSiFactors == null) return;
        state.OwnDocumentUnitCores = UnitSchemaEvaluator.EvaluateCore(schemas.Units, out failure);
        diag?.WriteLine(state.OwnDocumentUnitCores == null ? $"Own document unit core unavailable: {failure}"
            : $"Own document unit cores: {state.OwnDocumentUnitCores.Count}; not display/public conversion");
        if (state.OwnDocumentUnitCores == null) return;
        state.OwnDocumentUnitConversions = UnitSchemaEvaluator.EvaluateDisplay(schemas.Units, out failure);
        diag?.WriteLine(state.OwnDocumentUnitConversions == null ? $"Own document numeric display unavailable: {failure}"
            : $"Own document numeric display: normal={state.OwnDocumentUnitConversions.NormalByName.Count}, legacy={state.OwnDocumentUnitConversions.LegacyExact.Count}");
    }

    internal static void RecordOwnUnitOptions(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 4029)) return;
        var units = start >= 0 && start <= segment.Length - 16
            && LittleEndianBytes.U32(segment, start) == owner
            ? TfBlockDeserializer.ExtractOwnUnitOptions(segment, start, size, classId) : null;
        if (state.WideUnitsElemAwaitingCopy == owner)
        {
            // The rewritten copy of the block the wide read decoded from the file itself: the same element, not a second block,
            // when the Revit 2022 reading of the copy agrees with it. A further block of the owner counts as usual.
            state.WideUnitsElemAwaitingCopy = null;
            if (state.OwnUnitOptions.TryGetValue(owner, out var read) && read.BlockCount == 1
                && read.Options is { } wide && units is { } copy && SameUnitOptions(wide, copy)) return;
        }
        bool first = !state.OwnUnitOptions.TryGetValue(owner, out var existing);
        if (first && units != null)
        {
            var options = units.Value.Options;
            for (int index = 0; index < options.Length; index++)
                if (state.SharedUnitFormatOptions.TryGetValue(options[index], out var shared)) options[index] = shared;
                else state.SharedUnitFormatOptions.Add(options[index], options[index]);
        }
        state.OwnUnitOptions[owner] = first ? (1, units) : (existing.BlockCount + 1, null);
    }

    /// <summary>Whether two readings of a units element agree in ownership and every format setting (not in their byte ranges).</summary>
    internal static bool SameUnitOptions(TfBlockDeserializer.UnitsElemOptions a, TfBlockDeserializer.UnitsElemOptions b) =>
        a.OwnerId == b.OwnerId && a.FamilyId == b.FamilyId && a.DocumentAccess == b.DocumentAccess
        && a.Value.UniversalUnitSystem == b.Value.UniversalUnitSystem && a.Value.DecimalSymbol == b.Value.DecimalSymbol
        && a.Value.DigitGroupingSymbol == b.Value.DigitGroupingSymbol && a.Value.DigitGroupingAmount == b.Value.DigitGroupingAmount
        && a.Value.Options.AsSpan().SequenceEqual(b.Value.Options);

    internal static void RecordHostTypeCompoundStructure(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 105)) return;
        // the record walk of a file with its own schema has read this type's structure (RecordWideHostTypeStructure)
        if (state.ReadsOwnLayout && state.HostTypeCompoundStructures.TryGetValue(owner, out var wide) && wide.Layers != null) return;
        RawCompoundStructureLayer[]? layers = null;
        string? name = null;
        int? variableLayerIndex = null;
        (int Exterior, int Interior)? shellLayers = null;
        HostTypeFields? typeFields = null;
        if (start >= 0 && start <= segment.Length - 16
            && LittleEndianBytes.U32(segment, start) == owner
            && TfBlockDeserializer.TryExtractHostTypeLayers(segment, start, size, classId, out var decoded,
                out variableLayerIndex, out shellLayers, out typeFields))
        {
            layers = decoded;
            name = TfBlockDeserializer.ExtractHostTypeOwnName(segment, start, size, classId);
        }
        state.HostTypeCompoundStructures[owner] = state.HostTypeCompoundStructures.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, 0, null, null) : (1, classId, layers, name);
        if (classId is 512 or 3452 && state.HostTypeCompoundStructures[owner].BlockCount == 1 && shellLayers is { } shell)
            state.HostTypeShellLayers[owner] = shell;
        else
            state.HostTypeShellLayers.Remove(owner);
        if (state.HostTypeCompoundStructures[owner].BlockCount == 1 && typeFields is { } own)
            state.HostTypeFields[owner] = own with
            {
                Layers = layers?.Select(layer => (BitConverter.Int64BitsToDouble(layer.LayerWidthBits), layer.RawMaterialId)).ToArray(),
            };
        else
            state.HostTypeFields.Remove(owner);
        if (classId is 3452 or 1915 && state.HostTypeCompoundStructures[owner].BlockCount == 1
            && variableLayerIndex is int index)
            state.HostTypeVariableLayerIndices[owner] = index;
        else
            state.HostTypeVariableLayerIndices.Remove(owner);
        if (classId == 646 || state.CompoundCeilingTypeThicknessFeet.ContainsKey(owner))
        {
            double thicknessFeet = 0;
            bool allWidthsSet = false;
            bool validated = classId == 646
                && state.HostTypeCompoundStructures[owner].BlockCount == 1
                && start >= 0 && start <= segment.Length - 16
                && LittleEndianBytes.U32(segment, start) == owner
                && TfBlockDeserializer.TryExtractCompoundCeilingTypeThicknessFeet(
                    segment, start, size, classId, out thicknessFeet, out allWidthsSet);
            state.CompoundCeilingTypeThicknessFeet[owner] = validated ? thicknessFeet : null;
            // The own-schema walk, when present, already resolved the exact source root for Scene.
            if (!state.ReadsOwnLayout || state.NativeRootClassNames.GetValueOrDefault(owner) != "CompoundCeilingType")
                state.SceneCeilingTypeThicknessFeet[owner] = validated && allWidthsSet ? thicknessFeet : null;
        }
        if (classId == 512 || state.BasicWallTypeThicknessFeet.ContainsKey(owner))
            state.BasicWallTypeThicknessFeet[owner] = classId == 512
                && state.HostTypeCompoundStructures[owner].BlockCount == 1
                && start >= 0 && start <= segment.Length - 16
                && LittleEndianBytes.U32(segment, start) == owner
                && TfBlockDeserializer.TryExtractBasicWallTypeThicknessFeet(
                    segment, start, size, classId, out double wallThicknessFeet)
                    ? wallThicknessFeet : null;
    }

    /// <summary>The compound structure of a host type read by the record walk of a file with its own schema: the same facts
    /// <see cref="RecordHostTypeCompoundStructure"/> keeps for the narrow layout. The walk reads a type once, so every count is 1.</summary>
    private static void RecordWideHostTypeStructure(ParsingState state, uint owner, ushort classId,
        WideNativeParams.HostStructure structure, string? name)
    {
        state.HostTypeCompoundStructures[owner] = (1, classId, structure.Layers, name);
        state.HostTypeShellLayers.Remove(owner);
        state.HostTypeVariableLayerIndices.Remove(owner);
        if (classId is 512 or 3452 && structure.ShellLayers is { } shell) state.HostTypeShellLayers[owner] = shell;
        if (classId is 3452 or 1915 && structure.VariableLayerIndex is int variable) state.HostTypeVariableLayerIndices[owner] = variable;
        double? sum = structure.PlainLayerSumFeet;
        if (classId == 646)
        {
            state.CeilingCompoundStructureLayerSource[owner] = (1, structure.Layers);
            state.CompoundCeilingTypeThicknessFeet[owner] = structure.CeilingThicknessFeet;
        }
        // a wall type's thickness is the layer sum, or the extent of its vertical region grid when it has one; a grid with wall sweeps
        // gives none, as in the Revit 2022 read: its boundaries can be those of the sweeps and not of the layers
        if (classId == 512)
        {
            double? thickness = sum ?? (structure.VerticalGridHasSweeps ? null : structure.VerticalGridWidthWholeFeet);
            state.BasicWallTypeThicknessFeet[owner] = thickness;
            // the extent without the boundaries left of the origin, for the width of the type, when it is not the thickness above
            if (sum == null && structure.VerticalGridWidthFeet is { } layers && layers != thickness)
                state.WallTypeLayerGridWidthFeet[owner] = layers;
            else state.WallTypeLayerGridWidthFeet.Remove(owner);
            if (thickness == null && structure.VerticalGridWidthWholeFeet is { } swept) state.WallTypeSweptGridWidthFeet[owner] = swept;
            else state.WallTypeSweptGridWidthFeet.Remove(owner);
        }
    }

    /// <summary>Records exact StairsElement/StairsType schema-root source. Every matching
    /// low-16 class block is counted; invalid framing/root data and every duplicate clear the
    /// retained root so selection can never depend on stream order.</summary>
    internal static void RecordStairRootSource(
        ParsingState state, byte[] segment, int blockStart, uint dataSize,
        ushort classId, uint elementId)
    {
        Dictionary<uint, ExactTfRootSource>? source = classId switch
        {
            3681 => state.StairElementRootSource,
            3742 => state.StairTypeRootSource,
            _ => null,
        };
        if (source == null)
            return;

        TfBlockDeserializer.NativeParams? root = null;
        bool ownerHeaderMatches = blockStart >= 0
            && blockStart <= segment.Length - 4
            && LittleEndianBytes.U32(segment, blockStart) == elementId;
        if (ownerHeaderMatches)
        {
            bool valid = classId == 3681
                ? TfBlockDeserializer.TryExtractExactStairElementRoot(
                    segment, blockStart, dataSize, classId, out root)
                : TfBlockDeserializer.TryExtractExactStairsTypeRoot(
                    segment, blockStart, dataSize, classId, out root);
            if (!valid) root = null;
        }

        if (source.TryGetValue(elementId, out ExactTfRootSource? existing))
            source[elementId] = new(existing.BlockCount + 1, null);
        else
            source[elementId] = new(1, root);
    }

    /// <summary>Retain exact room names only for a single valid owner block.</summary>
    internal static void RecordRoomNameSource(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 3471) return;
        string? name = null;
        int? phase = null;
        bool? locationless = null;
        int? circuit = null;
        if (start >= 0 && start <= segment.Length - 4
            && LittleEndianBytes.U32(segment, start) == owner
            && TfBlockDeserializer.TryExtractExactRoomMetadata(segment, start, size, classId, out var value, out phase, out locationless, out circuit))
            name = value;
        state.RoomNameSource[owner] = state.RoomNameSource.TryGetValue(owner, out var existing)
            ? (existing.BlockCount + 1, null) : (1, name);
        // the record walk of a file with its own schema has already set the phase of a room
        if (!state.ReadsOwnLayout || state.RoomNameSource[owner].BlockCount > 1) state.ExactRoomPhaseIds.Remove(owner);
        state.ExactRoomLocationless.Remove(owner);
        state.ExactRoomCircuitIds.Remove(owner);
        if (state.RoomNameSource[owner].BlockCount == 1 && circuit is { } cachedCircuit)
            state.ExactRoomCircuitIds[owner] = cachedCircuit;
        // A project phase can have id 0 when the file's layout is read from its own schema; the
        // Revit 2022 layout numbers phases from 1.
        if (state.RoomNameSource[owner].BlockCount == 1 && name != null
            && (phase is > 0 || phase == 0 && (state.WideSchema != null || state.ElemClassIdx.GetValueOrDefault(0u) == 3065)))
            state.ExactRoomPhaseIds[owner] = phase.Value;
        if (state.RoomNameSource[owner].BlockCount == 1 && name != null && locationless is { } flag)
            state.ExactRoomLocationless[owner] = flag;
    }

    /// <summary>Retain the topology of a level room plan only for a single valid owner block.</summary>
    internal static void RecordRoomPlanSource(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        // a topology the field walk has read (ReadWideElementIndex) is already recorded; the walk reads one block of one stream
        if (classId != 2306 || state.ReadsOwnLayout && state.RoomPlanSource.GetValueOrDefault(owner).Plan != null) return;
        TfBlockDeserializer.RoomPlanTopology? plan = null;
        if (start >= 0 && start <= segment.Length - 4
            && LittleEndianBytes.U32(segment, start) == owner
            && TfBlockDeserializer.TryExtractExactRoomPlan(segment, start, size, classId, out var value))
            plan = value;
        state.RoomPlanSource[owner] = state.RoomPlanSource.TryGetValue(owner, out var existing)
            ? (existing.BlockCount + 1, null) : (1, plan);
    }

    /// <summary>Keep the project-location records of the block stream (ActiveGeoLocationTrackingElement,
    /// GeoLocation, GeoSite). An element can be stored more than once as the file is saved; the later block is the
    /// current one (the same order the base points use), so each record replaces its element's earlier one.</summary>
    internal static void RecordProjectLocation(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        if (classId is not (131 or 2070 or 2071)
            || start < 0 || start > segment.Length - 4
            || LittleEndianBytes.U32(segment, start) != owner) return;
        switch (classId)
        {
            case 131:
                if (TfBlockDeserializer.ExtractParams(segment, start, size, classId) is { } tracking
                    && tracking.Fields.TryGetValue("m_activeGeoLocationId", out int activeId) && activeId > 0)
                    state.ActiveGeoLocations[owner] = (uint)activeId;
                break;
            case 2070:
                if (TfBlockDeserializer.ExtractGeoLocation(segment, start, size, classId) is { } location)
                    state.GeoLocations[owner] = location;
                break;
            default:
                if (TfBlockDeserializer.ExtractParams(segment, start, size, classId) is { } site
                    && site.DoubleFields.TryGetValue("m_dLatitude", out double latitude)
                    && site.DoubleFields.TryGetValue("m_dLongitude", out double longitude))
                {
                    state.GeoSites[owner] = (latitude, longitude);
                    if (site.DoubleFields.TryGetValue("m_dTimeZone", out double timeZone) && timeZone is >= -14 and <= 14)
                        state.GeoSiteTimeZones[owner] = timeZone;
                    else state.GeoSiteTimeZones.Remove(owner);
                    if (site.StringFields.TryGetValue("m_placeName", out string? placeName))
                        state.GeoSitePlaceNames[owner] = placeName;
                    else state.GeoSitePlaceNames.Remove(owner);
                }
                break;
        }
    }

    internal static void RecordProjectPhaseOrderSource(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        // the field walk of a 64-bit-id file records the phase order once; the block scan would count it twice
        if (classId != 187 || state.WideSchema != null) return;
        int[]? phases = null;
        if (start >= 0 && start <= segment.Length - 4
            && LittleEndianBytes.U32(segment, start) == owner)
            TfBlockDeserializer.TryExtractExactProjectPhaseOrder(segment, start, size, classId, out phases);
        var prior = state.ProjectPhaseOrderSource;
        state.ProjectPhaseOrderSource = (prior.BlockCount + 1, prior.BlockCount == 0 ? phases : null);
    }

    internal static void RecordSpaceBoundarySource(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner)
    {
        if (classId is not (2007 or 2006)) return;
        if (state.SpaceBoundarySource.TryGetValue(owner, out var existing))
        {
            state.SpaceBoundarySource[owner] = (existing.BlockCount + 1, null);
            state.SpaceLiteralBoundaries.Remove(owner);
        }
        else
        {
            state.SpaceBoundarySource[owner] = (1, classId == 2007
                ? GRepParserV2.ParseExactPlanarSpaceBoundary(segment, start, size, owner)
                    ?? GRepParserV2.ParseCurvedSpaceBoundary(segment, start, size, owner) : null);
            if (classId == 2007 && GRepParserV2.ParseLiteralPlanarSpaceBoundary(segment, start, size, owner) is { } literal)
                state.SpaceLiteralBoundaries[owner] = literal;
        }
    }

    internal static void RecordWallLocationLine(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner,
        TfBlockDeserializer.WallCompleteInputRead? complete = null)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 37)) return;
        if (!state.OwnedElementClassRoots.TryGetValue(owner, out var root)
            || root.BlockCount != 1 || root.ClassId != classId)
        { state.OwnWallLocationLines.Remove(owner); return; }
        if (classId is not (3524 or 361)) return;
        var line = (!state.CurveDriverCandidates.TryGetValue(owner, out var candidates) || candidates.Count == 0)
            && start >= 0 && start <= segment.Length - 4 && LittleEndianBytes.U32(segment, start) == owner
            ? TfBlockDeserializer.ExtractOwnWallLocationLine(segment, start, size, classId, out _,
                complete ?? new(segment, start, size, classId)) : null;
        if (line != null) state.OwnWallLocationLines[owner] = line;
    }

    /// <summary>Records the panel order of a wall's curtain grid (<see cref="TfBlockDeserializer.ExtractCurtainGridPanelIds"/>).
    /// Every wall root counts: a second root of the same id makes the order ambiguous.</summary>
    internal static void RecordCurtainPanelOrder(
        ParsingState state, byte[] segment, int start, uint size, ushort classId, uint owner,
        TfBlockDeserializer.WallCompleteInputRead? complete = null)
    {
        if (!TfBlockDeserializer.IsSubclassOf(classId, 362)) return;
        state.CurtainPanelOrders[owner] = state.CurtainPanelOrders.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, start >= 0 && start <= segment.Length - 4 && LittleEndianBytes.U32(segment, start) == owner
                ? TfBlockDeserializer.ExtractCurtainGridPanelIds(segment, start, size, classId, complete) : null);
    }

    internal static void AddDriveCurveFromRewrittenBlock(NativeParameterStore store, uint owner,
        TfBlockDeserializer.NativeParams? tail)
    {
        if (tail?.CapturedDoubleFields is not { Count: > 0 }) return;
        var native = store[owner];
        if (AddDriveCurveFromRewrittenBlock(native, tail)) store[owner] = native;
    }

    /// <summary>The drive curve of a family instance in a file with its own schema: the field walk of the root block names no pointer
    /// target, so its GLine (CurveDriver.m_pCrv: origin, direction, end parameters) is read by the Revit 2022 tail walk over the
    /// rewritten block (the rewrite keeps the bytes of that object). Only the keys the field walk cannot give are added.</summary>
    internal static bool AddDriveCurveFromRewrittenBlock(TfBlockDeserializer.NativeParams target, TfBlockDeserializer.NativeParams? tail)
    {
        if (tail == null) return false;
        bool changed = false;
        foreach (var (key, value) in tail.DoubleFields)
            if (key.StartsWith("87:m_pCrv.", StringComparison.Ordinal)) changed |= target.DoubleFields.TryAdd(key, value);
        return changed;
    }

    /// <summary>Hands <see cref="StairComponentSource.Record"/> the channel-102 records of the project's own block, one root object per
    /// element in its current copy, instead of every block the stream walk meets: the walk also meets the copies of an id in the documents
    /// of loaded families and byte runs inside other items, and each one counted as a second root of the element. The location line of a
    /// wall (<see cref="RecordWallLocationLine"/>) is read from its root record once every root is counted.</summary>
    internal static void RecordFramedRoots(ParsingState state,
        List<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, ushort Class, uint Owner)>? unanchoredTypeRoots = null,
        bool classAndOwnPayloadsOnly = false)
    {
        // When a partition stream cannot be framed the census routing is unavailable, so a framed root of an element whose
        // current copy is held by another partition would be the only counted one. Payloads therefore require the element
        // table and increment table to name this root's partition; the own class may still come from the framed record.
        bool partlyFramed = classAndOwnPayloadsOnly && state.FramedPartitions!.Any(frame => frame is not { IdWidth: 4 });
        bool IsCurrentRoot(PartitionFraming.Framed frame, uint owner) =>
            !partlyFramed || frame.Partition is int partition
                && state.TableRoutedPartitions?.TryGetValue(owner, out int routed) == true && partition == routed;
        var roots = new List<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, ushort Class, uint Owner)>();
        foreach (var frame in state.FramedPartitions!)
        {
            if (frame is not { IdWidth: 4 })
            {
                // The skipped partition may hold a competing root of a stair, as in CountSourceStairRoots.
                state.StairRootCountIncomplete = true;
                continue;
            }
            foreach (var record in frame.Items)
            {
                if (record.Channel != 102 || record.Length < 18 || record.Owner > uint.MaxValue) continue;
                uint owner = (uint)record.Owner;
                if (owner == 0 && !state.AllKnownIds.Contains(0)) continue;
                if (classAndOwnPayloadsOnly && state.StaleCopiesRemoved
                    && state.IncrementRoutedPartitions?.TryGetValue(owner, out int routed) == true
                    && frame.Partition != routed) continue;
                // the item [owner:4][checksum:4][size:4][class:2 ...][size:4] is the block layout the walk hands over
                ushort classId = TfBlockDeserializer.CanonicalTag(frame.ReadBodyClass(record));
                // A root of unknown class is not counted; it may compete with the root of a stair or of one of its parts, so
                // that stair keeps no copies.
                if (!TfBlockDeserializer.HasClass(classId)) state.UncountedRootOwners.Add(owner);
                // A fully framed file seeds the class hint from the first project record of an id, as the walk did before the partial
                // framing path existed; where a partition cannot be framed, only a verified root publishes it (below).
                if (!classAndOwnPayloadsOnly && !state.ElemClassIdx.ContainsKey(owner)) state.ElemClassIdx[owner] = classId;
                if (classId != R22Transcoder.UnknownTag) roots.Add((frame, record, classId, owner));
            }
        }
        // a file with its own class schema has the roots of its element index seeded already (ReadWideElementIndex): the record replaces
        // the seed where it is counted; a root the count leaves out, such as one whose rewrite failed (unknown tag), keeps it
        if (state.WideSchema != null)
            foreach (var (_, _, classId, owner) in roots)
                if (StairComponentSource.CountsClassRoot(state, classId, owner)
                    && !state.SourceSchemaClassRootPartitions.ContainsKey(owner))
                    state.OwnedElementClassRoots.Remove(owner);
        HashSet<uint>? ownersWithCurrentRoot = partlyFramed ? [] : null;
        if (ownersWithCurrentRoot != null)
            foreach (var (frame, _, _, owner) in roots)
                if (IsCurrentRoot(frame, owner)) ownersWithCurrentRoot.Add(owner);
        // The source-schema walk seeded the one root it read of an element; that frame is not counted again.
        var sourceFramesMet = new HashSet<uint>();
        foreach (var (frame, record, classId, owner) in roots)
        {
            bool sourceFrame = state.SourceSchemaClassRootPartitions.TryGetValue(owner, out int? sourcePartition)
                && frame.Partition == sourcePartition && StairComponentSource.CountsClassRoot(state, classId, owner)
                && sourceFramesMet.Add(owner);
            bool preserveMembership = sourceFrame && state.SourceSchemaStairMembershipOwners.Contains(owner)
                && state.StairMembershipRoots.ContainsKey(owner);
            bool preserveClassRoot = sourceFrame && state.OwnedElementClassRoots.ContainsKey(owner);
            if (classAndOwnPayloadsOnly)
            {
                if (partlyFramed && !IsCurrentRoot(frame, owner))
                {
                    // A superseded framed copy cannot supply payloads; a current framed copy of the same owner wins, and otherwise
                    // only the own class is kept from the framed record.
                    if (!ownersWithCurrentRoot!.Contains(owner))
                    {
                        var (classData, classStart) = frame.ReadItem(record);
                        StairComponentSource.RecordClassRoot(state, classData, classStart, (uint)(record.Length - 16), classId, owner,
                            preserveClassRoot);
                    }
                    continue;
                }
                if (StairComponentSource.NeedsRecord(state, classId, owner))
                {
                    var (bytes, offset) = frame.ReadItem(record);
                    StairComponentSource.Record(state, bytes, offset, (uint)(record.Length - 16), classId, owner,
                        preserveMembership, preserveClassRoot);
                }
                continue;
            }
            int? partition = frame.Partition;
            if (classId == 1012 && state.WideSchema == null
                || state.StaleCopiesRemoved && (classId is 2335 or 3971
                || classId is 1005 or 3524 && partition is int partWithType
                    && (state.IncrementRoutedPartitions?.TryGetValue(owner, out int currentTypePartition) != true
                        || partWithType == currentTypePartition)))
                unanchoredTypeRoots?.Add((frame, record, classId, owner));

            // The later wall and category passes use the original frame locations.
            if (classId is not (3471 or 187) && !StairComponentSource.NeedsRecord(state, classId, owner)) continue;
            var (data, start) = frame.ReadItem(record);
            uint size = (uint)(record.Length - 16);
            StairComponentSource.Record(state, data, start, size, classId, owner, preserveMembership, preserveClassRoot);
            if (classId == 3471)
            {
                RecordRoomNameSource(state, data, start, size, classId, owner);
                if (state.StaleCopiesRemoved && partition is int partWithRoom
                    && state.IncrementRoutedPartitions?.TryGetValue(owner, out int currentRoomPartition) == true
                    && partWithRoom == currentRoomPartition
                    && !state.NativeParamsFromRootClass.Contains(owner)
                    && TfBlockDeserializer.ExtractParams(data, start, size, classId) is { Count: > 0 } roomParams
                    && roomParams.Fields.TryGetValue("m_id", out int roomId) && (uint)roomId == owner)
                {
                    state.NativeParams[owner] = roomParams.Stored(state.NativeFieldLayouts);
                    state.NativeParamsFromRootClass.Add(owner);
                }
            }
            if (state.WideSchema == null && classId == 187
                && (state.IncrementRoutedPartitions == null
                    || partition is not int part
                    || !state.IncrementRoutedPartitions.TryGetValue(owner, out int currentPartition)
                    || part == currentPartition))
                RecordProjectPhaseOrderSource(state, data, start, size, classId, owner);
        }
        // Category and native-field recovery use this map too. A frame tag alone
        // cannot seed it: the Element identity must agree and the root must be unique.
        foreach (var (owner, root) in state.WalkedElementClassRoots)
            if (root is { BlockCount: 1, ClassId: ushort classId } && !state.ElemClassIdx.ContainsKey(owner))
                state.ElemClassIdx[owner] = classId;

        foreach (var (frame, record, classId, owner) in roots)
        {
            if (partlyFramed && !IsCurrentRoot(frame, owner)) continue;
            if (classId is 3524 or 361)
            {
                var (data, start, _) = frame.Bytes(record);
                RecordWallLocationLine(state, data, start, (uint)(record.Length - 16), classId, owner);
            }
            else if (classId is 485 or 492
                && state.WalkedElementClassRoots.GetValueOrDefault(owner) is { BlockCount: 1, ClassId: ushort ownClass }
                && ownClass == classId)
            {
                // Both length and plan loops must come from the root that proved the class.
                var (data, start) = frame.ReadItem(record);
                state.RailingQuantityInputs[owner] = (1,
                    TfBlockDeserializer.ExtractOwnRailingQuantityInput(data, start, (uint)(record.Length - 16), classId));
            }
        }

        if (classAndOwnPayloadsOnly || !state.StaleCopiesRemoved) return;
        foreach (var frame in state.FramedPartitions)
            foreach (var record in frame!.Items)
            {
                if (record.Channel != 101 || record.Owner > uint.MaxValue) continue;
                uint owner = (uint)record.Owner;
                if (state.WalkedElementClassRoots.GetValueOrDefault(owner) is not { BlockCount: 1, ClassId: 1794 or 3061 } own
                    || state.IncrementRoutedPartitions?.TryGetValue(owner, out int currentPartition) == true
                        && frame.Partition != currentPartition)
                    continue;
                var (data, start, _) = frame.Bytes(record);
                int? category = ElementHeaderCategory.Read(data, start);
                // These categories are carried by the header of the occurrence, independently of the type.
                if (!(own.ClassId == 1794 && category is -2000150 or -2002000
                    || own.ClassId == 3061 && category == -2003101))
                    category = null;
                if (!state.CurrentFramedCategories.TryAdd(owner, category)
                    && state.CurrentFramedCategories[owner] != category)
                    state.CurrentFramedCategories[owner] = null;
            }
        if (unanchoredTypeRoots != null)
            foreach (var (frame, record, classId, owner) in roots)
                // Every family instance but a detail item, whose symbol is left to the other passes.
                if (classId == 1794 && state.CurrentFramedCategories.GetValueOrDefault(owner) != -2002000
                    && (state.IncrementRoutedPartitions?.TryGetValue(owner, out int currentPartition) != true
                        || frame.Partition == currentPartition))
                    unanchoredTypeRoots.Add((frame, record, classId, owner));
    }

    /// <summary>Hands <see cref="BlockParser.ParseBlock"/> the channel-102 and 103 records of the project's own block (the root objects and the
    /// geometry of the elements, in their current copy) instead of the blocks a scan of the partition chunks finds: the scan also takes the blocks
    /// of the documents of loaded families, whose ids repeat project ids, and it stops or jumps at a header-like byte run and at a block that runs
    /// into the next chunk. The first pass also reads the element headers (channel 101, <see cref="ElementHeaderCategory"/>), in the same pass over
    /// the segments.</summary>
    internal static void ParseFramedBlocks(ParsingState state, bool collectBlockOnlyIds, List<BlockParser.PendingGRep> pending,
        bool repeatOfFirstPass = false)
    {
        byte[] geometryBuffer = [];
        byte[]? BorrowGeometryBuffer(ReadOnlySpan<byte> prefix, int length)
        {
            if (prefix.Length < 16) return null;
            uint cls = (BitConverter.ToUInt32(prefix[12..]) & 0xFFFF0000u) | TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(prefix[12..]));
            // Ordinary GReps are scanned within the declared record length. A crossing GRep
            // is removed from the deferred geometry queue before the next record can reuse its bytes.
            if ((cls & 0xFFFF) is not (0x07D7 or 0x07D6) || cls >> 16 == 0xFFFF) return null;
            if (geometryBuffer.Length < length) geometryBuffer = new byte[length];
            return geometryBuffer;
        }
        PartitionFraming.CrossingRecordBuffer borrow = BorrowGeometryBuffer;
        // On scratch, queued jobs retain a stored range before the next segment
        // can overwrite this buffer. Resident jobs still need their original arrays.
        // Field diagnostics inspect bytes beyond the record for context.
        var buffer = state.PartitionScratch == null || TfBlockDeserializer.CaptureAllFields
            ? null : new PartitionFraming.SegmentBuffer();
        foreach (var frame in state.FramedPartitions!)
            foreach (var record in frame!.Items)
            {
                if (record.Channel == 101)
                {
                    // ReadWideElementIndex has read the headers of a file read by its own schema
                    if (!repeatOfFirstPass && !state.ReadsOwnLayout) RecordFramedHeader(frame, record);
                    continue;
                }
                if (record.Length < 18 || record.Owner > uint.MaxValue || record.Owner == 0 && !state.AllKnownIds.Contains(0)) continue;
                uint eid = (uint)record.Owner;
                // The same byte ranges have already supplied text, defaults and placements
                // for the original owners. Only the block-only owners have just become known.
                bool repeatForKnownOwner = repeatOfFirstPass && !state.BlockOnlyIds.Contains(eid);
                if (repeatForKnownOwner && state.PartitionScratch != null && !state.CollectBlockClassInventory
                    && !PartitionChunks.Backing.IsCacheable(record.Length))
                {
                    var (prefix, at) = frame.ReadItem(record with { Length = 16 });
                    uint classIndex = BitConverter.ToUInt32(prefix, at + 12);
                    // Ordinary ImageHolder and unknown-class blocks have only text to scan.
                    // Keep the full scan for the 0xFFFF BIP layout.
                    if (classIndex >> 16 != 0xFFFF
                        && TfBlockDeserializer.CanonicalTag((ushort)classIndex) is 0x0890 or R22Transcoder.UnknownTag) continue;
                }

                var (data, start, copied) = frame.Bytes(record, out var storedRecord, borrow, boundUncachedRead: true, buffer: buffer);
                int queued = pending.Count;
                BlockParser.ParseBlock(data, start, eid, (uint)(record.Length - 16), state.AllKnownIds.Contains(eid),
                    state, collectBlockOnlyIds, pending, repeatForKnownOwner);
                // shortcut: the geometry of a record that runs into the next segment or is over the size limit of the scan is not decoded (the
                // scan never reached such a block, and the decoder takes minutes on some of them: 28 to 180 s each for ten 0.7 to 0.9 MB geometry
                // records of one model, none of which changed the output); decode it once the geometry decoder is linear in the block size.
                if ((copied || record.Length - 16 > BlockParser.MaxFramedGeometrySize) && pending.Count > queued)
                    pending.RemoveRange(queued, pending.Count - queued);
                else if (state.PartitionScratch is { } backing)
                    for (int i = queued; i < pending.Count; i++)
                    {
                        var job = pending[i];
                        var stored = storedRecord ?? new PartitionChunks.Block(job.Chunk, job.Start, (int)job.Size + 16, backing);
                        pending[i] = job with { Chunk = [], Stored = stored };
                    }
            }

        // The stream walk can miss a header at the start of a chunk: the end of the chunk before it and the header together also have the
        // shape of a block. Removing superseded copies moves other records to that place.
        void RecordFramedHeader(PartitionFraming.Framed frame, PartitionFraming.ProjectItem record)
        {
            // Another id is left to the walk, as is a record of another class.
            if (record.Length < 14 || record.Owner is 0 or > uint.MaxValue || !state.AllKnownIds.Contains((uint)record.Owner)
                || frame.ReadBodyClass(record) is not (0x053C or 0x04F8)) return;
            var (data, start, _) = frame.Bytes(record, out _, boundUncachedRead: true, buffer: buffer);
            ElementHeaderCategory.Record(state, data, start, (uint)record.Owner);
            state.FramedHeaderOwners.Add((uint)record.Owner);
        }
    }
    private static void RecoverFramedScheduleTypes(ParsingState state,
        List<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, ushort Class, uint Owner)> roots)
    {
        const string typeField = "m_dbViewTypeId";
        foreach (var schedule in roots.Where(root => root.Class == 1012).GroupBy(root => root.Owner))
        {
            uint owner = schedule.Key;
            state.NativeParams.TryGetValue(owner, out var native);
            if ((state.ElemClassIdx.TryGetValue(owner, out ushort classHint) && classHint != 1012)
                || (native?.Fields.GetValueOrDefault(typeField) ?? 0) > 0
                || state.WalkedElementClassRoots.GetValueOrDefault(owner).BlockCount != schedule.Count())
                continue;

            // Copies cannot seed a unique class hint, but they can each prove the
            // schedule's ownership and agree on the stored reference.
            int typeId = 0;
            foreach (var (frame, item, classId, _) in schedule)
            {
                var (data, start, _) = frame.Bytes(item);
                uint size = (uint)(item.Length - 16);
                if (!TfBlockDeserializer.TryExtractOwnElementClass(data, start, size, classId, out int ownId)
                    || ownId != owner
                    || TfBlockDeserializer.ExtractParams(data, start, size, classId) is not { } fields
                    || !fields.Fields.TryGetValue(typeField, out int value) || value <= 0
                    || typeId != 0 && typeId != value)
                {
                    typeId = 0;
                    break;
                }
                typeId = value;
            }
            if (typeId <= 0
                || state.WalkedElementClassRoots.GetValueOrDefault((uint)typeId) is not { BlockCount: 1, ClassId: 1020 })
                continue;
            native ??= new();
            native.Fields[typeField] = typeId;
            state.NativeParams[owner] = native.Stored(state.NativeFieldLayouts);
        }
    }

    /// <summary>The root blocks (channel 102) of the known project elements in a file read by its framing.</summary>
    private static IEnumerable<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, ushort Class, uint Owner)> FramedRootsOf(ParsingState state)
    {
        foreach (var frame in state.FramedPartitions!)
            foreach (var item in frame!.Items)
                if (item.Channel == 102 && item.Length >= 18 && item.Owner is not 0 and <= uint.MaxValue && state.AllKnownIds.Contains((uint)item.Owner)
                    && TfBlockDeserializer.CanonicalTag(frame.ReadBodyClass(item)) is var classId && TfBlockDeserializer.HasClass(classId))
                    yield return (frame, item, classId, (uint)item.Owner);
    }

    private static void CountSourceStairRoots(ParsingState state, FileSchema schema)
    {
        if (state.StairMembershipRoots.Count == 0 || state.FramedPartitions == null
            || WideElementRecords.IdWidth(schema) is not int width || schema.ByName("Element") is not { } element) return;

        // The native index decodes only roots anchored by a header in the same partition.
        // Count the other project frames without decoding their payload or using the shipped class numbers.
        var sourceFramesMet = new HashSet<uint>();
        foreach (var frame in state.FramedPartitions)
        {
            // A partition that is not framed at this width may hold a competing root that is not counted here.
            // Its uniqueness is then unknown, so the copies of the stairs are withheld.
            if (frame?.IdWidth != width)
            {
                state.StairRootCountIncomplete = true;
                continue;
            }
            foreach (var item in frame.Items)
            {
                if (item.Channel != 102 || item.Length < width + 14 || item.Owner > long.MaxValue) continue;
                uint owner;
                if (state.ElementIds is { } ids)
                {
                    if (!ids.TryGetKey((long)item.Owner, out int key)) continue;
                    owner = (uint)key;
                }
                else if (item.Owner <= uint.MaxValue) owner = (uint)item.Owner;
                else continue;

                bool stair = state.StairMembershipRoots.TryGetValue(owner, out var membership);
                if (!stair && !(state.ElemRecOwningElementIds?.TryGetValue(owner, out int parent) == true
                    && parent > 0 && state.StairMembershipRoots.ContainsKey((uint)parent))) continue;
                if (!state.SourceSchemaClassRootPartitions.TryGetValue(owner, out int? sourcePartition)) continue;
                ushort cls = frame.ReadBodyClass(item);
                // A class the schema does not have may be that of a competing root.
                if (schema.Get(cls) == null) state.UncountedRootOwners.Add(owner);
                if (!schema.IsSubclassOf(cls, element.Id)
                    || frame.Partition == sourcePartition && sourceFramesMet.Add(owner)) continue;

                var root = state.OwnedElementClassRoots[owner];
                state.OwnedElementClassRoots[owner] = new(root.BlockCount + 1, null);
                if (membership != null && schema.Get(cls)?.Name == "StairsElement")
                    state.StairMembershipRoots[owner] = new(membership.BlockCount + 1, null);
            }
        }
    }

    /// <summary>Continuous-stream anchored block walk (see TfStreamWalker): native param
    /// stores + full-coverage re-run of block-driven signals (curve owners, node owners,
    /// registry categories, sketch/detail curves).</summary>
    internal static void RunTfStreamWalk(ParsingState state, IProgress<RvtReadProgress>? progress = null,
        HashSet<BlockParser.GRepRange>? unreadable = null, Task? blockGeometry = null, Func<bool>? advanceNames = null)
    {
        // The byte walk reads 4-byte ids and Revit 2022 class numbers, not the source schema.
        if (state.WideSchema is { } sourceSchema && !state.R22View)
        {
            CountSourceStairRoots(state, sourceSchema);
            return;
        }
        // Diagnostic: RVTIO_DUMP_GREP=<eid> dumps that element's raw G-blocks.
        string? dumpGrepEnv = Environment.GetEnvironmentVariable("RVTIO_DUMP_GREP");
        var dumpGrepEids = new HashSet<uint>();
        if (dumpGrepEnv != null)
            foreach (var part in dumpGrepEnv.Split(','))
                if (uint.TryParse(part, out uint dge)) dumpGrepEids.Add(dge);
        state.ReserveWalkTables();
        bool paged = state.PartitionScratch != null;
        if (paged) unreadable = null;
        var wallGReps = new List<OwnWallGRep>();
        var segmentSources = new TfStreamWalker.SegmentSources();
        // The workers decode by the shipped layout; a file read by its own layout is decoded here.
        using var parameterQueue = paged && !TfBlockDeserializer.CaptureAllFields && !TfBlockDeserializer.FileViewActive
            ? BrowserParameterQueueFactory?.Invoke() : null;
        var nativeBlocks = new TfNativeBlocks(state, segmentSources, parameterQueue);
        // Class identity and its dependent payloads come from the same framed project roots,
        // even if another partition cannot be framed. The scan may see a same-ID family copy.
        bool framedRoots = state.ReadsFramedRecords;
        List<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, ushort Class, uint Owner)>? unanchoredTypeRoots =
            framedRoots ? [] : null;
        bool traceParameters = OperatingSystem.IsBrowser() && (parameterQueue != null || BrowserDecodeParameterBatches != null);
        long framedStart = traceParameters ? Environment.TickCount64 : 0;
        // The project elements whose root block (channel 102) the walk has not met yet. Several copies leave the element ambiguous.
        // A block of a loaded family with the id and class of the element counts as met: the walk does not tell the two apart.
        var rootsNotWalked = framedRoots ? new Dictionary<uint, ushort>() : null;
        if (framedRoots)
        {
            RecordFramedRoots(state, unanchoredTypeRoots);
            foreach (var (_, _, classId, owner) in FramedRootsOf(state))
                if (!rootsNotWalked!.TryAdd(owner, classId)) rootsNotWalked[owner] = R22Transcoder.UnknownTag;
        }
        else if (state.FramedPartitions != null) RecordFramedRoots(state, classAndOwnPayloadsOnly: true);
        long walkStart = traceParameters ? Environment.TickCount64 : 0;
        Action<long, long>? reportPosition = progress is null ? null
            : (completed, total) => progress.Report(new("parameter-stream", completed, total));
        void VisitResident(byte[] seg, int bs, uint ds, ushort cls, uint id) => VisitWalked(seg, bs, ds, cls, id, null);
        void VisitWalked(byte[] seg, int bs, uint ds, ushort cls, uint id, PartitionChunks.Block? location)
        {
            if (rootsNotWalked != null && rootsNotWalked.TryGetValue(id, out ushort root) && root == cls) rootsNotWalked.Remove(id);
            VisitBlock(seg, bs, ds, cls, id, location);
        }
        bool indexDuringWalk = OperatingSystem.IsBrowser() && paged && state.RecordsNotReferredTo is { Count: > 0 }
            && dumpGrepEids.Count == 0 && !GRepParserV2.IsDecodeTracingEnabled();
        TfStreamWalker.TargetLocationIndex? targetLocations = null;
        if (paged)
            targetLocations = TfStreamWalker.WalkLocated(state.Chunks, state.AllKnownIds,
                (seg, bs, ds, cls, id, block) => VisitWalked(seg, bs, ds, cls, id, block), VisitRecord, reportPosition,
                maxIndexedHits: indexDuringWalk ? TfStreamWalker.MaxScratchTargetLocations : 0);
        else if (dumpGrepEids.Count == 0 && !TfBlockDeserializer.CaptureAllFields)
            TfStreamWalker.WalkBounded(state.Chunks, state.AllKnownIds,
                VisitResident, VisitRecord, segmentSources, windowSize: reportPosition == null ? 64 * 1024 * 1024 : 8 * 1024 * 1024,
                progress: reportPosition);
        else
            TfStreamWalker.Walk(state.Chunks, state.AllKnownIds, VisitResident, VisitRecord, reportPosition, sources: segmentSources);
        segmentSources.Clear(); // the ranges of the last window say nothing about the bytes the framing hands over below
        // Identifiers of eight bytes make a root larger than Revit 2022 stores it: one the walk leaves out for its size comes from the framing.
        if (framedRoots && state.ReadsOwnLayout)
        {
            foreach (var frame in state.FramedPartitions!)
                foreach (var record in frame!.Items)
                {
                    if (record.Channel != 102 || record.Length - 16 < TfStreamWalker.MaxWalkedData || record.Owner is 0 or > uint.MaxValue) continue;
                    ushort classId = TfBlockDeserializer.CanonicalTag(frame.ReadBodyClass(record));
                    if (!TfBlockDeserializer.HasClass(classId)) continue;
                    var (data, start) = frame.ReadItem(record);
                    VisitWalked(data, start, (uint)(record.Length - 16), classId, (uint)record.Owner, null);
                }
        }
        if (indexDuringWalk && progress != null)
            Console.WriteLine($"IOExtend geometry target index: {targetLocations?.Count ?? 0} cached locations during walk");
        // The walk cannot anchor on a block at the start of a chunk when nothing it can read follows, nor reach one behind a misread item.
        // Removing superseded copies leaves current blocks there, so the framing hands over those the walk did not meet. The classes left
        // out are recovered below, where their type has to be proved first.
        if (rootsNotWalked is { Count: > 0 })
            foreach (var (frame, item, classId, owner) in FramedRootsOf(state))
                if (classId is not (1005 or 1012 or 1794 or 2335 or 3524 or 3971)
                    && rootsNotWalked.TryGetValue(owner, out ushort missed) && missed == classId
                    && (state.IncrementRoutedPartitions?.TryGetValue(owner, out int routed) != true || frame.Partition == routed))
                {
                    var (data, start) = frame.ReadItem(item);
                    VisitBlock(data, start, (uint)(item.Length - 16), classId, owner, null);
                }
        // Neither is read again, and geometry recovery, the peak of the read, comes next.
        rootsNotWalked?.Clear();
        rootsNotWalked?.TrimExcess();
        state.FramedHeaderOwners.Clear();
        state.FramedHeaderOwners.TrimExcess();
        long drainStart = traceParameters ? Environment.TickCount64 : 0;
        nativeBlocks.Flush();
        if (traceParameters)
            Console.WriteLine($"IOExtend parameter stream: framing {walkStart - framedStart} ms, "
                + $"walk {drainStart - walkStart} ms, drain {Environment.TickCount64 - drainStart} ms, {nativeBlocks.Timing}");

        // A header read by the framing is the project's own; the walk also meets those of loaded families, whose ids repeat project ids.
        // A file read by its own schema has the headers of its own element records already (ReadWideElementIndex).
        void VisitRecord(byte[] segment, int start, uint id)
        {
            if (!state.ReadsOwnLayout && !state.FramedHeaderOwners.Contains(id)) ElementHeaderCategory.Record(state, segment, start, id);
        }

        void VisitBlock(byte[] seg, int bs, uint ds, ushort cls, uint eid, PartitionChunks.Block? location)
        {
            uint fullClassIdx = BlockHeader.Narrow.ClassWord(seg, bs);
            if (fullClassIdx is 0xFFFF0200 or 0xFFFF077B or 0xFFFF0286)
            {
                string? terminalName = BlockParser.ExtractTerminalElementName(
                    seg, bs + 16, bs + 16 + (int)ds);
                RecordTypeNameSource(state, fullClassIdx, eid, terminalName);
            }
            if (fullClassIdx == 0xFFFF0286)
                RecordCeilingCompoundStructureLayerSource(
                    state, seg, bs, (uint)ds, cls, eid);
            if (dumpGrepEids.Count > 0 && dumpGrepEids.Contains(eid))
            {
                try
                {
                    int len = (int)Math.Min(16L + ds, (long)seg.Length - bs);
                    var buf = new byte[len];
                    Array.Copy(seg, bs, buf, 0, len);
                    File.WriteAllBytes(Path.Combine(Path.GetTempPath(), $"grep_{eid}_{cls:X4}_{bs}.bin"), buf);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    DiagnosticSink.WriteLine($"Block dump failed: {ex.Message}");
                }
            }
            if (state.ReadsOwnLayout && TfBlockDeserializer.IsSubclassOf(cls, 621))
                BlockParser.CollectViewCrop(seg, bs, ds, eid, state.FramedViewCrops);
            if (!state.ElemClassIdx.ContainsKey(eid)) state.ElemClassIdx[eid] = cls;
            var completeWall = TfBlockDeserializer.IsSubclassOf(cls, 362)
                ? new TfBlockDeserializer.WallCompleteInputRead(seg, bs, ds, cls) : null;
            RecordCurtainPanelOrder(state, seg, bs, ds, cls, eid, completeWall);
            bool shareInstanceRoot = cls == 1794 && parameterQueue != null;
            if (!shareInstanceRoot && TfBlockDeserializer.IsSubclassOf(cls, 1794))
                RecordCurtainFamilyHost(state, seg, bs, ds, cls, eid);
            if (cls is 3681 or 3742)
                RecordStairRootSource(state, seg, bs, (uint)ds, cls, eid);
            if (cls is 3111 or 3122)
                StairComponentSource.RecordLegacyPlan(state, seg, bs, ds, cls, eid);
            if (!framedRoots && cls == 3471)
                RecordRoomNameSource(state, seg, bs, ds, cls, eid);
            if (cls == 2306)
                RecordRoomPlanSource(state, seg, bs, ds, cls, eid);
            if (!framedRoots && cls == 187)
                RecordProjectPhaseOrderSource(state, seg, bs, ds, cls, eid);
            RecordProjectLocation(state, seg, bs, (uint)ds, cls, eid);
            RecordNewCurtainWallTypeFunction(state, seg, bs, (uint)ds, cls, eid);
            if (cls == 2559)
                RecordNewCurtainWallTypeName(state, seg, bs, ds, cls, eid);
            if (cls == 512)
                RecordBasicWallTypeName(state, seg, bs, ds, cls, eid);
            RecordGroupMembers(state, seg, bs, (uint)ds, cls, eid);
            RecordWallSweepReferenceSource(state, seg, bs, ds, cls, eid);
            RecordFamilySymbolReferenceSource(state, seg, bs, ds, cls, eid, completeWall, shareInstanceRoot);
            RecordRoofOrRailingReferenceSource(state, seg, bs, ds, cls, eid);
            if (parameterQueue == null) RecordSystemTypeRoot(state, seg, bs, ds, cls, eid);
            RecordHostTypeCompoundStructure(state, seg, bs, ds, cls, eid);
            RecordOwnUnitOptions(state, seg, bs, ds, cls, eid);
            if (parameterQueue == null)
            {
                RecordSystemOccurrenceTypeId(state, seg, bs, ds, cls, eid);
                RecordWallJoinedToTop(state, seg, bs, ds, cls, eid);
                RecordWallEndJoins(state, seg, bs, ds, cls, eid);
            }
            if (cls == 4007)
            {
                if (TfBlockDeserializer.ExtractSiteCutGraphics(seg, bs, ds, cls, out var bearing) is { } siteCut)
                {
                    state.SiteCutGraphics = siteCut;
                    state.SiteCutGraphicsCount++;
                }
                if (bearing is { } format)
                {
                    state.PropertyBearingFormat = format;
                    state.PropertyBearingFormatCount++;
                }
            }
            RecordMaterialName(state, seg, bs, ds, cls, eid);
            RecordFillPattern(state, seg, bs, ds, cls, eid);
            if (cls == 1471 && TfBlockDeserializer.ExtractViewDatumExtents(seg, bs, ds, cls) is { } datumExtents)
            {
                // Counted apart: a record that only moves section line ends says nothing about the view's datums.
                if (datumExtents.EmptyPlanMap || datumExtents.Datums.Count > 0 || datumExtents.Sections?.Count > 0)
                {
                    var previous = state.DatumExtents.GetValueOrDefault(datumExtents.ViewId);
                    state.DatumExtents[datumExtents.ViewId] = (previous.BlockCount + 1, datumExtents);
                }
                if (datumExtents.SectionEnds is { Count: > 0 } sectionEnds)
                {
                    var previous = state.SectionViewEnds.GetValueOrDefault(datumExtents.ViewId);
                    state.SectionViewEnds[datumExtents.ViewId] = (previous.BlockCount + 1, sectionEnds);
                }
            }
            if (cls is 2109 or 2301)
                state.DatumHeads[(int)eid] = state.DatumHeads.ContainsKey((int)eid)
                    ? null : TfBlockDeserializer.ExtractDatumHead(seg, bs, ds, cls);
            // A standalone range updates the same owner entry as a view's deferred
            // parameter block. Commit earlier views before applying this record.
            if (cls == 2974 && parameterQueue != null) nativeBlocks.Flush();
            RecordPlanViewRange(state, seg, bs, ds, cls, eid);
            RecordGraphicsStyle(state, seg, bs, ds, cls, eid);
            RecordPenWidthTable(state, seg, bs, ds, cls, eid);
            RecordLinePattern(state, seg, bs, ds, cls, eid);
            RecordLevelDatum(state, seg, bs, ds, cls, eid);
            RecordGridCenterCategory(state, seg, bs, ds, cls, eid);
            if (state.CollectPrintGraphics)
            {
                RecordTitleBlockLines(state, seg, bs, ds, cls, eid);
                RecordPretaggedSymbols(state, seg, bs, ds, cls, eid);
            }
            RecordScheduleInstance(state, seg, bs, ds, cls, eid);
            RecordScheduleTable(state, seg, bs, ds, cls, eid);
            RecordSheetRevisions(state, seg, bs, ds, cls, eid);
            RecordSectionViews(state, seg, bs, ds, cls, eid);
            RecordCategoryName(state, seg, bs, ds, cls, eid);
            if (cls == 3666)
                RecordStackedWallTypeRoot(state, seg, bs, ds, cls, eid);
            if (TfBlockDeserializer.IsSubclassOf(cls, 513))
                RecordBasicWallTypeFunction(state, seg, bs, ds, cls, eid);
            // The element's own root block (its ElemTable class) wins over an earlier block of another class
            // (e.g. a FamilySymbol's geometry GRep decoded first).
            bool rootClassBlock = state.ElemClassIdx.TryGetValue(eid, out var rootClass) && rootClass == cls;
            nativeBlocks.Add(seg, bs, ds, cls, eid, rootClassBlock);
            if (cls == 480) // BasePoint: internal + shared positions
            {
                var coordinates = TfBlockDeserializer.ExtractBasePointCoordinates(
                    seg, bs, (uint)ds, cls);
                if (coordinates is { } bp) state.BasePointCoordinates[eid] = bp;
            }
            if (cls == 1829 && (!state.FamilyCutLoops.ContainsKey(eid)
                    || !state.FamilySymbolCutLoopCounts.ContainsKey(eid)))
            {
                var cutLoops = TfBlockDeserializer.ExtractFamilySymbolCutLoops(
                    seg, bs, (uint)ds, cls, out int? cutLoopCount);
                if (cutLoops is { Count: > 0 } && !state.FamilyCutLoops.ContainsKey(eid))
                    state.FamilyCutLoops[eid] = cutLoops;
                if (cutLoopCount is int count)
                    state.FamilySymbolCutLoopCounts.TryAdd(eid, count);
            }
            if (parameterQueue == null && TfBlockDeserializer.IsSubclassOf(cls, 363))
                RecordHostCuts(state, seg, bs, ds, cls, eid);
            // GRep geometry blocks (0x07D7 R22 / 0x07D6 R20): the per-chunk BlockParser
            // scan misses most blocks that cross chunk boundaries, so decode them here at
            // full coverage. Prefer the result with more real world faces (or an instance
            // ref) over whatever the chunk scan stored.
            if ((cls & 0xFFFF) is 0x07D7 or 0x07D6)
            {
                if (location is not { } block)
                {
                    var (data, start) = segmentSources.Retain(seg, bs, (int)ds + 16);
                    block = new PartitionChunks.Block(data, start, (int)ds + 16, null);
                }
                wallGReps.Add(new(block, ds, cls, eid));
            }
            // Sketch/detail curves at full coverage (safe: extraction has strict filters).
            if (cls == 0x0346 && !state.SketchCurves.ContainsKey(eid))
                BlockParser.ExtractSketchCurve(seg, bs + 14, bs + 16 + (int)ds, eid,
                    state.SketchCurves, state.DetailCurveStyles, state.Directions);
            // Full schema walk of the curve: recovers detail-arc style+length (the pattern
            // scan above only handles lines).
            if (cls == 0x0346 && !state.CurveGeometry.ContainsKey(eid))
            {
                var cg = TfBlockDeserializer.ExtractCurveGeometry(seg, bs, (uint)ds);
                if (cg is { } g) state.CurveGeometry[eid] = g;
            }
            // Deliberately NOT expanded here: CurveBlockOwners (uncategorized owners were mislabeled OST_Lines),
            // AnalyticalNodeOwners, registry category assignment.
        }

        const int recoveryPasses = 4;
        int completedRecoveryPasses = 0;
        progress?.Report(new("recover-geometry", completedRecoveryPasses, recoveryPasses));
        Action<int, int>? recoveryProgress = progress == null ? null : (completed, total) =>
            progress.Report(new("recover-geometry", completedRecoveryPasses, recoveryPasses)
                { GeometryBlocks = (completed, total) });
        if (unanchoredTypeRoots != null)
        {
            RecoverFramedScheduleTypes(state, unanchoredTypeRoots);
            // Pruning can leave an element's own record where the sequential scan cannot anchor.
            foreach (var (frame, item, classId, owner) in unanchoredTypeRoots)
            {
                if (classId == 1012 || state.NativeParamsFromRootClass.Contains(owner)
                    || !state.WalkedElementClassRoots.TryGetValue(owner, out var root)
                    || root.BlockCount != 1 || root.ClassId != classId)
                    continue;
                var (data, start, _) = frame.Bytes(item);
                uint size = (uint)(item.Length - 16);
                if (TfBlockDeserializer.ExtractParams(data, start, size, classId) is not { } parameters
                    || NativeTypePointers.Of(classId, parameters) is not int typeId || !state.AllKnownIds.Contains((uint)typeId))
                    continue;
                if (classId == 3524)
                {
                    if (TfBlockDeserializer.ExtractSystemOccurrenceTypeId(data, start, size, classId, parameters) != typeId
                        || state.SystemTypeRoots.GetValueOrDefault((uint)typeId) is not { BlockCount: 1, ClassId: 512 })
                        continue;
                    state.SystemOccurrenceTypeIds[owner] = (1, classId, typeId);
                }
                if (classId == 1005
                    && state.WalkedElementClassRoots.GetValueOrDefault((uint)typeId) is not { BlockCount: 1, ClassId: 1020 })
                    continue;
                if (classId == 1794
                    && (TfBlockDeserializer.ExtractFamilyInstanceSymbolId(data, start, size, classId) != typeId
                        || state.WalkedElementClassRoots.GetValueOrDefault((uint)typeId) is not { BlockCount: 1, ClassId: 1829 }))
                    continue;
                state.NativeParams[owner] = parameters.Stored(state.NativeFieldLayouts);
                state.NativeParamsFromRootClass.Add(owner);
            }
        }

        // The scalar walk only records candidates. Decide which owners are missing after
        // the earlier block passes have committed their geometry in stream order.
        if (blockGeometry != null)
        {
            blockGeometry.GetAwaiter().GetResult();
            DiagnosticSink.WriteLine($"GRep blocks: {state.GrepBlocks.Count} elements");
        }
        // The walk has filled the tables it keeps for every record, and the block geometry that read them alongside it is done.
        // Each grew by doubling, so up to half of it is empty slots; give those back before geometry recovery, the peak of the read.
        state.HeaderCategories.TrimExcess();
        state.HeaderDesignOptions.TrimExcess();
        state.HeaderBoundingBoxes.TrimExcess();
        state.ComputedSymbolTargetClasses.TrimExcess();
        state.NativeParams.TrimExcess();
        // A record that nothing refers to yet (ProjectElementsOnly) has no geometry decoded: see the waves below.
        var workers = OperatingSystem.IsBrowser() && paged && state.ReadSourceSceneGeometry
            && !state.FineCircularEdges && !state.KeepSurfaces && !state.CollectPrintGraphics && !DiagnosticSink.IsActive
            && !GRepParserV2.IsDecodeTracingEnabled() ? BrowserPendingGeometry.QueueFactory?.Invoke() : null;
        // Only now are both the known IDs and the parameter-owner roots final.
        // Leave the shared pool configured for geometry until the last reply has been applied.
        using var recoveryQueue = workers != null && advanceNames != null
            ? new BrowserPendingGeometry.RecoveryQueue(workers, advanceNames) : workers;
        var notReferredTo = state.RecordsNotReferredTo;
        var rejected = recoveryQueue != null && notReferredTo != null ? new BlockParser.RejectedStoredGReps() : null;
        if (notReferredTo != null)
        {
            // The walk has read the family id of every element. An element of the table that belongs to the document of a
            // loaded family is no element of the project: it waits like a record outside the table. The blocks the block scan
            // collected are decoded now, for the owners that do not wait.
            state.FamilyDocumentElements = FamilyDocumentElementsOf(state);
            notReferredTo.UnionWith(state.FamilyDocumentElements.Keys);
            // The owners that are never drawn are known from here on, before a block of theirs is decoded.
            if (state.UndrawnFaces is { LeaveBlocks: true }) ElementBuilder.LeaveBlocksAtDecode(state);
            foreach (var pass in state.CollectedGReps ?? [])
                BlockParser.ApplyPendingGReps(state, pass, unreadable, owner => !notReferredTo.Contains(owner),
                    workerQueue: recoveryQueue, rejected: rejected);
            DiagnosticSink.WriteLine($"GRep blocks: {state.GrepBlocks.Count} elements; {state.FamilyDocumentElements.Count} elements of family documents wait");
        }
        DecodeWalkCandidates(owner => notReferredTo?.Contains(owner) != true);
        progress?.Report(new("recover-geometry", ++completedRecoveryPasses, recoveryPasses));

        void DecodeWalkCandidates(Func<uint, bool> ofOwner)
        {
            var jobs = new List<RecoveryJob>();
            foreach (var candidate in wallGReps)
                if (!state.GrepBlocks.ContainsKey(candidate.Owner) && ofOwner(candidate.Owner))
                    jobs.Add(new(candidate.Block, candidate.Size, candidate.Owner));
            DecodeRecovery(jobs);
        }

        int DecodeRecovery(List<RecoveryJob> jobs)
        {
            if (rejected != null) jobs.RemoveAll(job => rejected.Contains(job.Block, job.Size));
            return ApplyFirstDecodableGReps(state, jobs, unreadable, recoveryProgress, recoveryQueue);
        }

        // Second pass: geometry blocks the anchored walk missed. Family symbols live in
        // the family doc's own id space (absent from ElemTable), so whole symbol regions
        // fail to anchor, and ordinary INSTANCE blocks get skipped the same way. Targeted
        // signature scan for every id we know about that still lacks a GRep block: referenced
        // symbols, ElemTable ids, record ids. Ids that legitimately have no geometry
        // cost nothing (no block bytes match them).
        var missingIds = InitialGeometryTargets(state);
        int cachedTargetScans = 0;
        // New family-document roots can enable indexing after the walk. Do not
        // repeat an attempt that has already exhausted the scratch allowance.
        bool cacheTargetLocations = !indexDuringWalk && OperatingSystem.IsBrowser() && paged && notReferredTo is { Count: > 0 };
        ScanForMissing(missingIds, reportScan: true);
        // The scan counts the blocks of a room it meets: an id is a target of one scan only.
        var scanned = missingIds;

        // What the kept ids refer to is kept in its turn, wave by wave, and gets its geometry by the same three steps in the
        // same order: the collected blocks, the candidates of the walk, the targeted scan.
        if (notReferredTo is { Count: > 0 })
        {
            var reached = new HashSet<uint>();
            var followed = new HashSet<uint>();
            while (true)
            {
                // Plain loops: LINQ over the maps' id keys runs interpreted in the browser build.
                var kept = new List<uint>();
                foreach (uint id in state.ElemTable.Keys)
                    if (!notReferredTo.Contains(id) && followed.Add(id)) kept.Add(id);
                foreach (uint id in state.Records.Keys)
                    if (!notReferredTo.Contains(id) && followed.Add(id)) kept.Add(id);
                foreach (uint id in state.GrepBlocks.Keys)
                    if (followed.Add(id)) kept.Add(id);
                var wave = new HashSet<uint>();
                foreach (uint id in ReachOutsideTheElementTable(state, [], reached, kept))
                    if (notReferredTo.Contains(id)) wave.Add(id);
                if (wave.Count == 0) break;
                notReferredTo.ExceptWith(wave);
                foreach (var pass in state.CollectedGReps ?? [])
                    BlockParser.ApplyPendingGReps(state, pass, unreadable, wave.Contains, workerQueue: recoveryQueue, rejected: rejected);
                DecodeWalkCandidates(wave.Contains);
                var missing = new HashSet<uint>();
                foreach (uint id in wave)
                {
                    if (!state.GrepBlocks.ContainsKey(id)) missing.Add(id);
                    else
                        foreach (var instance in state.GrepBlocks.Instances(id))
                            if (instance.SymbolElemId > 0 && !state.GrepBlocks.ContainsKey((uint)instance.SymbolElemId))
                                missing.Add((uint)instance.SymbolElemId);
                    if (state.Records.TryGetValue(id, out var rec))
                        foreach (uint r in rec.ReferenceIds)
                            if (r > 0 && !state.GrepBlocks.ContainsKey(r)) missing.Add(r);
                    if (state.RoomNameSource.ContainsKey(id)) missing.Add(id);
                }
                missing.ExceptWith(notReferredTo);
                missing.ExceptWith(scanned);
                ScanForMissing(missing);
                scanned.UnionWith(missing);
            }
        }
        if (targetLocations != null && progress != null)
            Console.WriteLine($"IOExtend geometry target index: reused in {cachedTargetScans} searches");
        targetLocations = null;
        state.CollectedGReps = null;
        progress?.Report(new("recover-geometry", ++completedRecoveryPasses, recoveryPasses));
        // Before the wall bodies: they narrow the candidates to the walls.
        ReadLegendHolders(state, wallGReps);
        ReadOwnWallPlanarBodies(state, wallGReps, recoveryProgress, recoveryQueue != null, advanceNames);
        progress?.Report(new("recover-geometry", ++completedRecoveryPasses, recoveryPasses));

        void ScanForMissing(HashSet<uint> missingIds, bool reportScan = false)
        {
            if (missingIds.Count == 0)
            {
                if (reportScan) progress?.Report(new("recover-geometry", ++completedRecoveryPasses, recoveryPasses));
                return;
            }
            int foundSketch = 0;
            BlockParser.CurveWindow? curves = null;
            var scanGReps = new List<RecoveryJob>();
            GRepParserV2.DirectContextRecovery? directContext = null;
            bool scanSlices = dumpGrepEids.Count == 0 && !GRepParserV2.IsDecodeTracingEnabled();
            if (paged && scanSlices)
            {
                if (targetLocations != null)
                {
                    targetLocations.Visit(missingIds, VisitLocation);
                    cachedTargetScans++;
                }
                else
                {
                    targetLocations = TfStreamWalker.ScanTargetLocations(state.Chunks, missingIds, VisitLocation,
                        maxIndexedHits: cacheTargetLocations ? TfStreamWalker.MaxScratchTargetLocations : 0);
                    if (cacheTargetLocations && progress != null)
                        Console.WriteLine($"IOExtend geometry target index: {targetLocations?.Count ?? 0} cached locations");
                    cacheTargetLocations = false;
                }
            }
            else if (paged)
                TfStreamWalker.ScanLocated(state.Chunks, missingIds,
                    (seg, bs, ds, cls, id, block) => VisitTarget(seg, bs, ds, cls, id, block));
            else if (scanSlices)
                TfStreamWalker.ScanBlockSlices(state.Chunks, missingIds,
                    (seg, bs, ds, cls, id) => VisitTarget(seg, bs, ds, cls, id, new(seg, bs, (int)ds + 16, null)));
            else
                TfStreamWalker.ScanBlocks(state.Chunks, missingIds, (seg, bs, ds, cls, id) =>
                {
                    var (data, start) = segmentSources.Retain(seg, bs, (int)ds + 16);
                    VisitTarget(seg, bs, ds, cls, id, new(data, start, (int)ds + 16, null));
                }, segmentSources);

            void VisitLocation(uint size, ushort cls, uint id, PartitionChunks.Block block)
            {
                // VisitTarget uses a curve block only to fill these two independent results.
                if (cls == 0x0346 && state.SketchCurves.ContainsKey(id) && state.CurveGeometry.ContainsKey(id)) return;
                if (cls == 0x0346 || state.RoomNameSource.ContainsKey(id))
                {
                    if (cls == 0x0346 && !TfBlockDeserializer.CaptureAllFields && block.WindowRange is { } range
                        && range.Length <= PartitionChunks.Backing.CacheLimit)
                    {
                        var (data, offset, mayHaveSketch) = (curves ??= new()).Read(range.Source, range.Start, range.Length);
                        VisitTarget(data, offset, size, cls, id, block, mayHaveSketch);
                        return;
                    }

                    var (seg, start) = block.Read();
                    VisitTarget(seg, start, size, cls, id, block);
                }
                else if (!state.GrepBlocks.ContainsKey(id))
                {
                    // Check oversized targets before materializing a separate worker packet for each.
                    if (size + 16 + BrowserPendingGeometry.FrameHeaderSize > BrowserPendingGeometry.MaxPacketBytes
                        && !state.CollectPrintGraphics && !DiagnosticSink.IsActive
                        && (directContext ??= new()).CanSkip(cls, block)) return;
                    scanGReps.Add(new RecoveryJob(block, size, id));
                }
            }

            void VisitTarget(byte[] seg, int bs, uint ds, ushort cls, uint eid, PartitionChunks.Block block, bool mayHaveSketch = true)
            {
                if (dumpGrepEids.Count > 0 && dumpGrepEids.Contains(eid))
                {
                    try
                    {
                        int len = (int)Math.Min(16L + ds, (long)seg.Length - bs);
                        var buf = new byte[len];
                        Array.Copy(seg, bs, buf, 0, len);
                        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), $"grep_{eid}_{cls:X4}_scan.bin"), buf);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        DiagnosticSink.WriteLine($"Block dump failed: {ex.Message}");
                    }
                }
                if (cls == 0x0346)
                {
                    // Sketch/detail curve blocks: floor/slab profile lines whose blocks the
                    // anchored walk missed - hole loops depend on them.
                    if (mayHaveSketch && !state.SketchCurves.ContainsKey(eid))
                    {
                        int before = state.SketchCurves.Count;
                        BlockParser.ExtractSketchCurve(seg, bs + 14, bs + 16 + (int)ds, eid,
                            state.SketchCurves, state.DetailCurveStyles, state.Directions);
                        if (state.SketchCurves.Count > before) foundSketch++;
                    }
                    if (!state.CurveGeometry.ContainsKey(eid))
                    {
                        var cg = TfBlockDeserializer.ExtractCurveGeometry(seg, bs, ds);
                        if (cg is { } g) state.CurveGeometry[eid] = g;
                    }
                    return;
                }
                if (state.RoomNameSource.ContainsKey(eid))
                    RecordSpaceBoundarySource(state, seg, bs, ds, cls, eid);
                if (state.GrepBlocks.ContainsKey(eid)) return;
                scanGReps.Add(new RecoveryJob(block, ds, eid));
            }
            if (reportScan) progress?.Report(new("recover-geometry", ++completedRecoveryPasses, recoveryPasses));
            int found = DecodeRecovery(scanGReps);
            DiagnosticSink.WriteLine($"  [gscan] targeted scan recovered {found} G-blocks + {foundSketch} sketch curves for {missingIds.Count} candidate ids");
        }
    }

    internal static HashSet<uint> InitialGeometryTargets(ParsingState state)
    {
        // The family records that wait for a later wave must not size the first
        // scan's set. A removed entry would still leave its slot allocated.
        var deferred = state.RecordsNotReferredTo;
        var targets = new HashSet<uint>();
        // This scan also counts spatial-cache blocks, even for rooms with geometry.
        foreach (uint id in state.RoomNameSource.Keys)
            if (deferred?.Contains(id) != true) targets.Add(id);
        foreach (uint symbol in state.GrepBlocks.ReferencedSymbols()) Include(symbol);
        foreach (uint id in state.AllKnownIds) Include(id);
        foreach (var (owner, record) in state.Records)
        {
            if (deferred?.Contains(owner) == true) continue;
            if (!state.GrepBlocks.ContainsKey(owner)) targets.Add(owner);
            // Sketch-profile lines can be known only by a reference.
            foreach (uint id in record.ReferenceIds)
                if (id > 0) Include(id);
        }
        return targets;

        void Include(uint id)
        {
            if (deferred?.Contains(id) != true && !state.GrepBlocks.ContainsKey(id)) targets.Add(id);
        }
    }

    /// <summary>Decodes collected GRep blocks in parallel and stores, in collection order, the first decodable block of
    /// each element that has none yet. Returns the number stored.</summary>
    internal readonly record struct RecoveryJob(PartitionChunks.Block Block, uint Size, uint Eid);

    private static int ApplyFirstDecodableGReps(
        ParsingState state, List<RecoveryJob> jobs,
        HashSet<BlockParser.GRepRange>? unreadable, Action<int, int>? progress, BrowserSourceGeometry.IQueue? workerQueue)
    {
        // Previous passes already rejected these exact byte ranges. Group only candidates that can be tried.
        if (unreadable is { Count: > 0 })
            jobs.RemoveAll(job => unreadable.Contains(Key(job)));
        if (jobs.Count == 0) return 0;
        bool slowDiag = Environment.GetEnvironmentVariable("RVTIO_GREP_SLOW") is { Length: > 0 };
        if (OperatingSystem.IsBrowser() && !state.CollectPrintGraphics
            && !DiagnosticSink.IsActive && !GRepParserV2.IsDecodeTracingEnabled())
        {
            var (storedCount, skipped) = ApplyFirstDecodableGRepsInOrder(state, jobs, job => Decode(job), unreadable, progress, workerQueue);
            Console.WriteLine($"IOExtend geometry recovery: {jobs.Count} candidates, {skipped} already resolved");
            return storedCount;
        }
        var planFixtures = state.CollectPrintGraphics ? new PlanFixtureGraphics?[jobs.Count] : null;
        var detailGraphics = state.CollectPrintGraphics ? new DetailGraphics?[jobs.Count] : null;
        if (OperatingSystem.IsBrowser() || unreadable == null || slowDiag)
        {
            int count = 0;
            BlockParser.DecodeGRepBlocksInOrder(jobs.Count, DecodeIndexed,
                (index, geometry) =>
                {
                    var job = jobs[index];
                    ApplyPrintGraphics(index);
                    if (geometry == null && unreadable != null) unreadable.Add(Key(job));
                    if (StoreFirstDecodableGRep(state, job.Eid, geometry, job.Block, job.Size)) count++;
                }, progress);
            return count;
        }

        var decoded = new GRepData?[jobs.Count];
        var failed = new bool[jobs.Count];
        if (TfBlockDeserializer.RequiresOrderedIdReads)
        {
            var done = new HashSet<uint>();
            for (int index = 0; index < jobs.Count; index++)
                if (!done.Contains(jobs[index].Eid) && DecodeCandidate(index)) done.Add(jobs[index].Eid);
        }
        else
        {
            var candidates = Enumerable.Range(0, jobs.Count).ToLookup(index => jobs[index].Eid);
            Parallel.ForEach(candidates, elementJobs =>
            {
                foreach (int index in elementJobs)
                    if (DecodeCandidate(index)) break;
            });
        }

        bool DecodeCandidate(int index)
        {
            var job = jobs[index];
            var geometry = DecodeIndexed(index);
            if (geometry == null)
            {
                failed[index] = true;
                return false;
            }
            // The first block that decodes is the one its owner keeps.
            if (state.UndrawnFaces is { LeaveBlocks: true })
            {
                var (data, start) = job.Block.Read();
                ElementBuilder.LeaveBlockAtDecode(state, job.Eid, geometry, data, start, job.Size, onlyBlock: true);
            }
            decoded[index] = geometry;
            return true;
        }
        int stored = 0;
        for (int index = 0; index < jobs.Count; index++)
        {
            ApplyPrintGraphics(index);
            if (failed[index])
            {
                var job = jobs[index];
                unreadable.Add(Key(job));
            }
            if (StoreFirstDecodableGRep(state, jobs[index].Eid, decoded[index], jobs[index].Block, jobs[index].Size)) stored++;
            decoded[index] = null;
        }
        return stored;

        static BlockParser.GRepRange Key(RecoveryJob job)
        {
            var (data, start) = job.Block.Read();
            return new(data, start, job.Size);
        }

        void ApplyPrintGraphics(int index)
        {
            var job = jobs[index];
            BlockParser.ReadCurveOnlyDisplayGraphics(state, job.Eid, job.Size, job.Block);
            if (planFixtures?[index] is { } graphics) state.PlanFixtureGraphicsBySymbol.TryAdd(job.Eid, graphics);
            if (detailGraphics?[index] is { } fills) state.AddDetailGraphics(job.Eid, fills);
        }

        GRepData? DecodeIndexed(int index) => Decode(jobs[index],
            planFixtures == null ? null : graphics => planFixtures[index] = graphics,
            detailGraphics == null ? null : graphics => detailGraphics[index] = graphics);

        GRepData? Decode(RecoveryJob job, Action<PlanFixtureGraphics>? fixtures = null, Action<DetailGraphics>? details = null)
        {
            var clock = slowDiag ? System.Diagnostics.Stopwatch.StartNew() : null;
            var (data, start) = job.Block.Read();
            var geometry = GRepParserV2.Parse(data, start, job.Size, shareEqualVertices: state.ShareEqualVertices, keepSource: state.KeepBlockSources,
                fineCircularEdges: state.FineCircularEdges, keepSurfaces: state.KeepSurfaces, collectPlanFixtures: fixtures, collectDetailGraphics: details);
            if (clock != null && (clock.ElapsedMilliseconds > 2000 || geometry?.Faces.Count > 100000))
                DiagnosticSink.WriteLine($"slow GRep eid={job.Eid} ms={clock.ElapsedMilliseconds} faces={geometry?.Faces.Count}");
            return geometry;
        }
    }

    /// <summary>Tries candidates in source order and skips those whose owner already has a decoded block.</summary>
    internal static (int Stored, int Skipped) ApplyFirstDecodableGRepsInOrder(
        ParsingState state, IReadOnlyList<RecoveryJob> jobs, Func<RecoveryJob, GRepData?> decode,
        HashSet<BlockParser.GRepRange>? unreadable = null, Action<int, int>? progress = null,
        BrowserSourceGeometry.IQueue? workerQueue = null)
    {
        int stored = 0, skipped = 0;
        if (workerQueue != null)
        {
            var blocks = jobs.Select(job => new BlockParser.PendingGRep([], job.Eid, 0, job.Size, false) { Stored = job.Block }).ToArray();
            progress?.Invoke(0, jobs.Count);
            var clock = progress == null ? null : Stopwatch.StartNew();
            BrowserPendingGeometry.Decode(blocks, null, block => state.GrepBlocks.ContainsKey(block.Eid),
                block => decode(new RecoveryJob(block.Stored!.Value, block.Size, block.Eid)),
                (index, geometry, encoded) =>
                {
                    Apply(index, geometry, encoded);
                    if (clock != null && (index + 1 == jobs.Count || clock.ElapsedMilliseconds >= 500))
                    {
                        progress!(index + 1, jobs.Count);
                        clock.Restart();
                    }
                }, workerQueue, (block, geometry, shared) => BlockParser.PrepareWorkerGeometry(state, block, geometry, collected: false, shared),
                sceneMeshFactsOnly: state.ShareEqualVertices && state.GrepBlocks.SceneMeshFactsOnly,
                canDefer: _ => state.PartitionScratch != null, firstDecodable: state.PartitionScratch != null);
            return (stored, skipped);
        }

        BlockParser.DecodeGRepBlocksInOrder(jobs.Count,
            index => state.GrepBlocks.ContainsKey(jobs[index].Eid) ? null : decode(jobs[index]),
            (index, geometry) => Apply(index, geometry, default), sequential: true, progress);
        return (stored, skipped);

        void Apply(int index, GRepData? geometry, GRepBlockStore.PendingBody encoded)
        {
            var job = jobs[index];
            if (state.GrepBlocks.ContainsKey(job.Eid))
            {
                skipped++;
                return;
            }
            if (geometry == null && unreadable != null)
            {
                var (data, start) = job.Block.Read();
                unreadable.Add(new(data, start, job.Size));
            }
            if (StoreFirstDecodableGRep(state, job.Eid, geometry, job.Block, job.Size, encoded)) stored++;
        }
    }

    /// <summary>Stores a decoded block for an element that has none yet; the first decodable block of an element wins.</summary>
    internal static bool StoreFirstDecodableGRep(ParsingState state, uint eid, GRepData? geometry,
        PartitionChunks.Block? block = null, uint size = 0, GRepBlockStore.PendingBody encoded = default) =>
        geometry != null && state.GrepBlocks.TryAdd(eid, geometry, state.PartitionScratch != null ? block : null, size, encoded);

    private static void ScanScratchChunk(ReadOnlySpan<byte> chunk, ParsingState state, HashSet<uint>? knownIds,
        BrowserRecordScan.Tables tables = BrowserRecordScan.Tables.All, bool namesAndBipStrings = true)
    {
        if (namesAndBipStrings && (tables & BrowserRecordScan.Tables.Names) != 0) NameTableScanner.Scan(chunk, state);
        if ((tables & BrowserRecordScan.Tables.Shading) != 0 && TfBlockDeserializer.FileIdBytes == 4)
            BlockParser.CollectShadingEntries(chunk, state.ShadingEntries);
        if ((tables & BrowserRecordScan.Tables.Hvac) != 0)
            BlockParser.CollectHvacTables(chunk, knownIds, state.HvacSpaceTypeParams, state.HvacScheduleRefs);
        if ((tables & BrowserRecordScan.Tables.LevelsAndStrings) != 0)
            BlockParser.CollectLevelElevationsAndBipStrings(chunk, state, collectStrings: namesAndBipStrings);
        if ((tables & BrowserRecordScan.Tables.TextNotes) != 0) BlockParser.CollectTextNotes(chunk, state);
    }

    /// <summary>The scans of <see cref="ScanScratchChunk"/> that find something in the chunk. What earlier chunks gave only makes a
    /// scan skip an entry, so a scan that finds nothing here finds nothing in the reader either.</summary>
    internal static BrowserRecordScan.Tables FindScratchTables(ReadOnlySpan<byte> chunk)
    {
        var state = new ParsingState();
        ScanScratchChunk(chunk, state, knownIds: null);
        var found = BrowserRecordScan.Tables.None;
        if (state.ElementNameTable.Count + state.NameHolderTarget.Count > 0) found |= BrowserRecordScan.Tables.Names;
        if (state.ShadingEntries.Count > 0) found |= BrowserRecordScan.Tables.Shading;
        if (state.HvacSpaceTypeParams.Count + state.HvacScheduleRefs.Count > 0) found |= BrowserRecordScan.Tables.Hvac;
        if (state.LevelElevCandidates.Count + state.BipKeyedStrings.Count > 0) found |= BrowserRecordScan.Tables.LevelsAndStrings;
        if (state.TextNotes.Count > 0) found |= BrowserRecordScan.Tables.TextNotes;
        return found;
    }

    /// <summary>The segments of a verified framing that hold no record of the project's own block: those of the keyed blocks of
    /// loaded family documents.</summary>
    private static List<int> KeyedSegments(PartitionFraming.Framed frame)
    {
        var keyed = new List<int>();
        long start = 0, coveredTo = 0;
        int nextItem = 0;
        for (int s = 0; s < frame.Segments.Count; s++)
        {
            long end = start + PartitionChunks.LengthAt(frame.Segments, s);
            bool project = coveredTo > start;
            while (nextItem < frame.Items.Count && frame.Items[nextItem].Offset < end)
            {
                var item = frame.Items[nextItem++];
                if (item.Offset + item.Length > start) project = true;
                coveredTo = Math.Max(coveredTo, item.Offset + item.Length);
            }
            if (!project) keyed.Add(s);
            start = end;
        }
        return keyed;
    }

    /// <summary>The chunks of a verified unsigned partition framing that hold no record of the project's own block: the keyed blocks of
    /// loaded family documents, whose element ids repeat those of the project. Null when there are none.</summary>
    private static bool[]? UnsignedKeyedChunks(PartitionChunks chunks, IReadOnlyList<PartitionFraming.Framed?>? frames)
    {
        if (frames is null) return null;
        var keyedRefs = new HashSet<PartitionChunks.Chunk>(ReferenceEqualityComparer.Instance);
        var keyedArrays = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var frame in frames)
        {
            if (frame is not { Unsigned: true } unsigned) continue;
            foreach (int s in KeyedSegments(unsigned))
            {
                if (unsigned.Segments is PartitionChunks segments) keyedRefs.Add(segments.Reference(s));
                else keyedArrays.Add(unsigned.Segments[s]);
            }
        }
        if (keyedRefs.Count == 0 && keyedArrays.Count == 0) return null;
        var keyed = new bool[chunks.Count];
        for (int i = 0; i < keyed.Length; i++)
            keyed[i] = keyedRefs.Count > 0 && keyedRefs.Contains(chunks.Reference(i))
                || keyedArrays.Count > 0 && keyedArrays.Contains(chunks[i]);
        return keyed;
    }

    /// <summary>With the framing of <see cref="PartitionFraming.Tags.Unsigned"/> a partition gives names and BIP strings from the
    /// project's own block only: the keyed block of a family repeats element ids of the project. Read them from the original streams,
    /// before the read releases them: a rewrite into the Revit 2022 layout puts both blocks into one chunk.</summary>
    private static void ReadProjectNamesAndBipStrings(ParsingState state, IReadOnlyList<IReadOnlyList<byte[]>> partitionStreams,
        IReadOnlyList<PartitionFraming.Framed?> framedStreams)
    {
        if (!framedStreams.Any(frame => frame is { Unsigned: true })) return;
        var keyedSegments = new List<HashSet<int>>(partitionStreams.Count);
        for (int index = 0; index < partitionStreams.Count; index++)
            keyedSegments.Add(framedStreams[index] is { } frame ? KeyedSegments(frame).ToHashSet() : new HashSet<int>());
        // As ParseBlocks orders the chunks of other files: first what has no record anchor (see RecordScan), then what has one, so an
        // anchored record or chunk gives a name or a BIP string only where the rest gives none. Each group takes the partitions
        // first, then the Formats and Global streams, which follow the partition chunks.
        var anchoredSegments = new bool[partitionStreams.Count][];
        for (int pass = 0; pass < 2; pass++)
        {
            bool anchoredPass = pass == 1;
            for (int index = 0; index < partitionStreams.Count; index++)
            {
                if (framedStreams[index] is { Unsigned: true } projectFrame)
                {
                    ScanProjectItems(projectFrame, anchoredSegments[index] ??= AnchoredSegments(projectFrame.Segments), anchoredPass);
                    continue;
                }
                var chunks = partitionStreams[index];
                var keyed = keyedSegments[index];
                for (int i = 0; i < chunks.Count; i++)
                    if (!keyed.Contains(i)) ScanChunk(chunks[i], anchoredPass);
            }
            for (int i = state.PartitionChunkCount; i < state.Chunks.Count; i++)
                ScanChunk(state.Chunks[i], anchoredPass);
        }
        state.ProjectNamesAndBipStringsRead = true;

        bool Anchored(ReadOnlySpan<byte> bytes) => RecordScan.FindAnchor(bytes, state.AllKnownIds).Offset >= 0;

        bool[] AnchoredSegments(IReadOnlyList<byte[]> segments)
        {
            var anchored = new bool[segments.Count];
            PartitionChunks.ScanReadOnlyInOrder(segments, (i, bytes) => anchored[i] = Anchored(bytes));
            return anchored;
        }

        void ScanChunk(byte[] bytes, bool anchoredPass)
        {
            if (Anchored(bytes) != anchoredPass) return;
            NameTableScanner.Scan(bytes, state);
            BlockParser.CollectBipStrings(bytes, state);
        }

        void ScanProjectItems(PartitionFraming.Framed projectFrame, bool[] anchored, bool anchoredPass)
        {
            // A name holder or string block can straddle segments. Scan only complete project items, never keyed items.
            var buffer = new PartitionFraming.SegmentBuffer();
            bool scanStrings = projectFrame.IdWidth == sizeof(uint);
            // An item counts with the segment it starts in; the items are in file order.
            int segment = -1;
            long segmentEnd = 0;
            foreach (var item in projectFrame.Items)
            {
                while (item.Offset >= segmentEnd) segmentEnd += PartitionChunks.LengthAt(projectFrame.Segments, ++segment);
                if (anchored[segment] != anchoredPass) continue;
                bool scanName = item.Channel != 101 || item.Length >= 56;
                if (!scanName && !scanStrings) continue;
                var (data, start, _) = projectFrame.Bytes(item, out _, boundUncachedRead: true, buffer: buffer);
                var bytes = data.AsSpan(start, item.Length);
                if (scanName) NameTableScanner.Scan(bytes, state);
                if (scanStrings) BlockParser.CollectBipStrings(bytes, state);
            }
        }
    }

    private static void MergeSceneScans(ParsingState state, ParsingState scans)
    {
        foreach (var (id, name) in scans.ElementNameTable)
        {
            if (!state.ElementNameTable.TryAdd(id, name)) continue;
            state.NameEntryCategory[id] = scans.NameEntryCategory[id];
            if (scans.NameEntryParentHolder.TryGetValue(id, out uint parent))
                state.NameEntryParentHolder[id] = parent;
        }
        foreach (var (holder, id) in scans.NameHolderTarget)
            state.NameHolderTarget.TryAdd(holder, id);
        foreach (var (id, entries) in scans.ShadingEntries)
        {
            if (state.ShadingEntries.TryAdd(id, entries)) continue;
            var votes = state.ShadingEntries[id];
            foreach (var (key, count) in entries)
                votes[key] = votes.GetValueOrDefault(key) + count;
        }
        // A table may precede the record that authenticates its owner. Do not expand
        // AllKnownIds during classification: that would change later record anchors.
        foreach (var (id, values) in scans.HvacSpaceTypeParams)
        {
            if (!state.AllKnownIds.Contains(id) && !state.Records.ContainsKey(id)) continue;
            if (state.HvacSpaceTypeParams.TryAdd(id, values) && scans.HvacScheduleRefs.TryGetValue(id, out var refs))
                state.HvacScheduleRefs[id] = refs;
        }
        foreach (var (id, elevation) in scans.LevelElevCandidates)
            state.LevelElevCandidates.TryAdd(id, elevation);
        foreach (var (id, strings) in scans.BipKeyedStrings)
        {
            if (state.BipKeyedStrings.TryAdd(id, strings)) continue;
            var target = state.BipKeyedStrings[id];
            foreach (var (bip, value) in strings)
                target.TryAdd(bip, value);
        }
        foreach (var (id, note) in scans.TextNotes)
            state.TextNotes.TryAdd(id, note);
    }

    internal static Task? ParseBlocks(ParsingState state, TextWriter? diag, IProgress<RvtReadProgress>? progress = null,
        HashSet<BlockParser.GRepRange>? unreadable = null, bool overlapGeometry = false, bool scannedBlocks = false)
    {
        const int passCount = 8;
        int completedPasses = 0;
        progress?.Report(new("element-blocks", 0, passCount));
        var lap = System.Diagnostics.Stopwatch.StartNew();
        void Lap(string name)
        {
            diag?.WriteLine($"Timing: {name} {lap.Elapsed.TotalSeconds:F1}s");
            lap.Restart();
            progress?.Report(new("element-blocks", ++completedPasses, passCount));
        }
        Action<int, int>? geometryProgress = progress == null ? null : (completed, total) =>
            progress.Report(new("element-blocks", completedPasses, passCount) { GeometryBlocks = (completed, total) });
        // Expand known IDs with discovered record IDs
        foreach (var eid in state.Records.Keys)
            state.AllKnownIds.Add(eid);

        // Each scan owns its result maps and keeps the original order of its input chunks.
        var commonScans = new (string Name, Action<byte[]> Scan)[]
        {
            ("name table", chunk => { if (!state.ProjectNamesAndBipStringsRead) NameTableScanner.Scan(chunk, state); }),
            // the bytes the scan looks for are those of 32-bit identifiers; the material blocks of a 64-bit file gave its entries
            ("shading entries", chunk => { if (TfBlockDeserializer.FileIdBytes == 4) BlockParser.CollectShadingEntries(chunk, state.ShadingEntries); }),
            ("hvac tables", chunk => BlockParser.CollectHvacTables(
                chunk, state.AllKnownIds, state.HvacSpaceTypeParams, state.HvacScheduleRefs)),
        };
        if (state.PartitionScratch != null)
        {
            // A scratch chunk is expensive to restore. Run independent scans while its bytes are in hand.
            if (!scannedBlocks)
            {
                ScanChunks(chunk =>
                {
                    ScanScratchChunk(chunk, state, state.AllKnownIds, namesAndBipStrings: !state.ProjectNamesAndBipStringsRead);
                    if (state.CollectPrintGraphics)
                        BlockParser.CollectViewPlanes(chunk, state, includeImages: true);
                });
            }
            if (!scannedBlocks && state.CollectPrintGraphics) CollectRemainingViewBlocks();
            diag?.WriteLine($"Timing: scratch block scans {lap.Elapsed.TotalSeconds:F1}s");
            completedPasses += commonScans.Length + 3; // elevations, strings, and view planes
            progress?.Report(new("element-blocks", completedPasses, passCount));
        }
        else
        {
            (string Name, Action<byte[]> Scan)[] scans =
            [
                .. commonScans,
                ("level elevations", chunk => BlockParser.CollectLevelElevations(chunk, state)),
                ("bip strings", chunk => { if (!state.ProjectNamesAndBipStringsRead) BlockParser.CollectBipStrings(chunk, state); }),
            ];
            var scanTimes = new TimeSpan[scans.Length + 1];
            TfBlockDeserializer.DecodeInOrderWhenMappingIds(scanTimes.Length, index =>
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                if (index == scans.Length) ScanTextNotesAndPrintViews();
                else ScanChunks(scans[index].Scan);
                scanTimes[index] = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            });
            for (int index = 0; index < scanTimes.Length; index++)
            {
                string name = index == scans.Length ? "text notes and views" : scans[index].Name;
                diag?.WriteLine($"Timing: {name} {scanTimes[index].TotalSeconds:F1}s");
                progress?.Report(new("element-blocks", ++completedPasses, passCount));
            }
        }
        diag?.WriteLine($"Name table: {state.ElementNameTable.Count} entries, {state.NameHolderTarget.Count} holders");
        lap.Restart();

        void ScanChunks(Action<byte[]> scan)
        {
            foreach (var chunk in state.NonRecordChunks) scan(chunk);
            foreach (var chunk in state.RecordChunks) scan(chunk);
        }

        void ScanTextNotesAndPrintViews()
        {
            ScanChunks(chunk => BlockParser.CollectTextNotes(chunk, state));
            if (!state.CollectPrintGraphics) return;
            ScanChunks(chunk => BlockParser.CollectViewPlanes(chunk, state, includeImages: true));
            CollectRemainingViewBlocks();
        }

        void CollectRemainingViewBlocks()
        {
            // A chunk restored from scratch can be a new array each time, so compare what the lists refer to.
            var scanned = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var list in new[] { state.NonRecordChunks, state.RecordChunks })
                for (int index = 0; index < list.Count; index++) scanned.Add(Identity(list, index));
            // Some view blocks only appear in the unclassified chunks.
            for (int index = 0; index < state.Chunks.Count; index++)
                if (scanned.Add(Identity(state.Chunks, index)))
                    BlockParser.CollectViewPlanes(state.Chunks[index], state);
            // Viewer crop boxes (m_boundedSpace): the crop rectangle each viewport draws, with the basis of its view.
            BlockParser.CollectViewCrops(state.Chunks, state);

            static object Identity(IReadOnlyList<byte[]> list, int index) =>
                list is PartitionChunks partition ? partition.Reference(index) : list[index];
        }
        // a file read by its framing or an unrewritten 64-bit file: skip the legacy 32-bit partition chunk scan
        bool framedBlocks = state.ReadsFramedRecords;
        // A file of 64-bit ids read by its own layout has its partition chunks narrowed (R22View): when its framing did not hold
        // (a damaged partition) there is no frame to take the blocks from, and the narrowed chunks are what is left to scan.
        bool skipPartitionScan = framedBlocks
            || (!state.R22View && state.WideSchema != null && WideElementRecords.IdWidth(state.WideSchema) == 8);
        var partitionSegments = (state.Chunks as PartitionChunks);
        var partitionRefs = partitionSegments == null ? null : Enumerable.Range(0, state.PartitionChunkCount)
            .Select(partitionSegments.Reference).ToHashSet(ReferenceEqualityComparer.Instance);
        var partitionArrays = partitionSegments != null ? null : state.Chunks.Take(state.PartitionChunkCount)
            .ToHashSet(ReferenceEqualityComparer.Instance);

        bool IsPartitionChunk(IReadOnlyList<byte[]> list, int index) =>
            list is PartitionChunks segments && partitionRefs != null
                ? partitionRefs.Contains(segments.Reference(index)) : partitionArrays?.Contains(list[index]) == true;

        // Chunks of a verified partition framing that hold no record of the project's own block (the keyed blocks of loaded
        // family documents) are not scanned by the legacy fallback: their records are not project elements.
        var keyedPartitionRefs = new HashSet<PartitionChunks.Chunk>(ReferenceEqualityComparer.Instance);
        var keyedPartitionArrays = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        if (!skipPartitionScan && state.FramedPartitions is { Count: > 0 } framedPartitions)
        {
            foreach (var frame in framedPartitions)
            {
                if (frame == null) continue;
                var segmentsList = frame.Segments;
                foreach (int s in KeyedSegments(frame))
                {
                    if (segmentsList is PartitionChunks segments) keyedPartitionRefs.Add(segments.Reference(s));
                    else keyedPartitionArrays.Add(segmentsList[s]);
                }
            }
        }
        bool IsKeyedPartitionChunk(IReadOnlyList<byte[]> list, int index) =>
            list is PartitionChunks segments
                ? keyedPartitionRefs.Contains(segments.Reference(index)) : keyedPartitionArrays.Contains(list[index]);

        IReadOnlyList<byte[]> GetLegacyScanChunks(IReadOnlyList<byte[]> list)
        {
            if (!skipPartitionScan)
            {
                if (keyedPartitionRefs.Count == 0 && keyedPartitionArrays.Count == 0) return list;
                if (list is PartitionChunks selected)
                    return selected.Select(Enumerable.Range(0, selected.Count).Where(i => !IsKeyedPartitionChunk(list, i)));
                return list.Where((_, i) => !IsKeyedPartitionChunk(list, i)).ToArray();
            }
            if (list is PartitionChunks partitionList)
                return partitionList.Select(Enumerable.Range(0, partitionList.Count).Where(i => !IsPartitionChunk(list, i)));
            return list.Where((_, i) => !IsPartitionChunk(list, i)).ToArray();
        }
        var nonRecordScan = GetLegacyScanChunks(state.NonRecordChunks);
        var recordScan = GetLegacyScanChunks(state.RecordChunks);

        var firstPassGReps = CollectPass(collectBlockOnlyIds: true);
        // Family-document owners are known after the parameter walk.
        bool decodedByTheWalk = state.RecordsNotReferredTo != null;
        if (!overlapGeometry && !decodedByTheWalk) BlockParser.ApplyPendingGReps(state, firstPassGReps, unreadable, progress: geometryProgress);
        diag?.WriteLine($"Block-only elements: {state.BlockOnlyIds.Count}");

        Lap("first parse pass");
        // Second pass: re-parse for block-only elements
        var secondPassGReps = new List<BlockParser.PendingGRep>();
        if (state.BlockOnlyIds.Count > 0)
        {
            foreach (var bid in state.BlockOnlyIds)
                state.AllKnownIds.Add(bid);
            secondPassGReps = CollectPass(collectBlockOnlyIds: false);
            BlockParser.SkipRepeatedFirstGReps(firstPassGReps, secondPassGReps);
            if (!overlapGeometry && !decodedByTheWalk) BlockParser.ApplyPendingGReps(state, secondPassGReps, unreadable, progress: geometryProgress);
        }
        if (decodedByTheWalk) state.CollectedGReps = [firstPassGReps, secondPassGReps];
        state.ReleaseParamTexts();
        Lap("second parse pass");
        bool deferGeometry = overlapGeometry && (firstPassGReps.Count > 0 || secondPassGReps.Count > 0);
        if (!deferGeometry) diag?.WriteLine($"GRep blocks: {state.GrepBlocks.Count} elements");
        diag?.WriteLine($"FamilyInstance transforms: {state.FamilyInstanceTransforms.Count} elements");
        diag?.WriteLine($"Dimensions/constraints (0x091F+0x009D): {state.Dimensions.Count} elements");
        diag?.WriteLine($"Sketch-line curves (0x0346): {state.SketchCurves.Count} elements");
        diag?.WriteLine($"Material appearances (0x09B6): {state.MaterialAppearances.Count} materials");
        diag?.WriteLine($"HVAC space types (0x085A): {state.HvacSpaceTypeParams.Count} elements");
        if (state.ForgeSpecRegistry.Count > 0)
            diag?.WriteLine($"ForgeTypeId spec registry: {state.ForgeSpecRegistry.Count} entries");
        if (state.ForgeParamSpecs.Count > 0)
            diag?.WriteLine($"ForgeId to spec mappings: {state.ForgeParamSpecs.Count} params");
        return deferGeometry
            ? decodedByTheWalk ? Task.CompletedTask : Task.Run(() =>
            {
                BlockParser.ApplyPendingGReps(state, firstPassGReps, unreadable);
                BlockParser.ApplyPendingGReps(state, secondPassGReps, unreadable);
            })
            : null;

        List<BlockParser.PendingGRep> CollectPass(bool collectBlockOnlyIds)
        {
            var pending = new List<BlockParser.PendingGRep>();
            if (framedBlocks) ParseFramedBlocks(state, collectBlockOnlyIds, pending, repeatOfFirstPass: !collectBlockOnlyIds);
            Scan(nonRecordScan);
            Scan(recordScan);
            pending.TrimExcess();
            return pending;

            void Scan(IReadOnlyList<byte[]> chunks)
            {
                var segments = chunks as PartitionChunks;
                for (int i = 0; i < chunks.Count; i++)
                {
                    int first = pending.Count;
                    // Global and Formats streams use other layouts: scanning beyond
                    // their old stop can mistake schema metadata for element blocks.
                    bool recover = !skipPartitionScan && IsPartitionChunk(chunks, i);
                    BlockParser.ParseChunk(chunks[i], state, collectBlockOnlyIds, pending,
                        recoverPartitionBlocks: recover, recordRanges: recover && segments != null
                            ? state.LegacyRecordRanges?.GetValueOrDefault(segments.Reference(i)) : null);
                    if (segments?.Store == null) continue;
                    for (int j = first; j < pending.Count; j++)
                    {
                        var job = pending[j];
                        if (segments.StoredBlock(i, job.Start, (int)job.Size + 16) is { } stored)
                            pending[j] = job with { Chunk = [], Stored = stored };
                    }
                }
            }
        }
    }

    /// <summary>Finds unaligned CompoundStructure records within a chunk in byte order.</summary>
    private static List<(uint Id, int Function)>? ScanWallFunctions(ReadOnlySpan<byte> chunk)
    {
        // classIdx bytes: 00 21 01 00 (little-endian 0x00012100)
        ReadOnlySpan<byte> classIdxPattern = [0x00, 0x21, 0x01, 0x00];

        List<(uint, int)>? matches = null;
        int lastStart = chunk.Length - 16 - 0x1C;
        for (int i = 0; i <= lastStart; i++)
        {
            int next = chunk.Slice(i + 12, lastStart - i + classIdxPattern.Length).IndexOf(classIdxPattern);
            if (next < 0) break;
            i += next;

            uint eid = BitConverter.ToUInt32(chunk[i..]);
            if (eid == 0) continue;
            uint dataSize = BitConverter.ToUInt32(chunk[(i + 8)..]);
            if (dataSize is < 0x1C or > 500_000) continue;

            int function = BitConverter.ToInt32(chunk[(i + 16 + 0x18)..]);
            if (function is >= 0 and <= 5) (matches ??= []).Add((eid, function));
        }
        return matches;
    }

    private static readonly byte[] FamilyForgeIdMarker = System.Text.Encoding.Unicode.GetBytes("autodesk.parameter.aec.revit.family:");

    internal static Dictionary<uint, List<string>>? ScanFamilyForgeIds(ReadOnlySpan<byte> chunk, HashSet<uint> knownIds)
    {
        ReadOnlySpan<byte> marker = FamilyForgeIdMarker;
        Dictionary<uint, List<string>>? matches = null;
        for (int pos = 0; pos <= chunk.Length - 16;)
        {
            uint owner = BitConverter.ToUInt32(chunk[pos..]);
            int size = BitConverter.ToInt32(chunk[(pos + 8)..]);
            uint classIdx = BlockHeader.Narrow.ClassWord(chunk, pos);
            if (size < 0 || size > chunk.Length - pos - 16) break;
            int start = pos + 16;
            pos = start + size;
            if ((classIdx & 0xFFFF) != 0x0725 || size <= 100 || owner == 0 || !knownIds.Contains(owner)) continue;

            var body = chunk.Slice(start, size);
            List<string>? forgeIds = null;
            for (int offset = 0; offset <= body.Length - marker.Length;)
            {
                int next = body[offset..].IndexOf(marker);
                if (next < 0) break;
                offset += next;
                int end = offset + marker.Length;
                // The caption pass reads at most 201 printable ASCII code units.
                while (end + 1 < body.Length && end - offset < 402
                    && body[end + 1] == 0 && body[end] is >= 0x20 and <= 0x7E)
                    end += 2;
                (forgeIds ??= []).Add(System.Text.Encoding.Unicode.GetString(body[offset..end]));
                offset = end + 1;
            }
            if (forgeIds != null) (matches ??= new())[owner] = forgeIds;
        }
        return matches;
    }

    private static void ExtractForgeParamDefs(ParsingState state)
    {
        foreach (var (eid, strs) in state.ElemStrings)
        {
            var forgeStr = strs.FirstOrDefault(s => s.StartsWith("autodesk.parameter."));
            if (forgeStr != null)
            {
                // Prefer &-prefixed name (reliable marker), fallback to " - " heuristic
                var displayName = strs.FirstOrDefault(s => s.StartsWith('&') && s.Length > 1)
                    ?? strs.FirstOrDefault(s => StringScanner.IsValidParamName(s) && s.Contains(" - ") && s.Length <= 80)
                    ?? strs.FirstOrDefault(s => StringScanner.IsValidParamName(s));
                state.ForgeParamDefs[eid] = (forgeStr, StringScanner.NormalizeParamName(displayName));
            }
        }

        foreach (var (eid, strs) in state.ElemScanStrings)
        {
            if (state.ForgeParamDefs.ContainsKey(eid)) continue;
            var forgeStr = strs.FirstOrDefault(s => s.StartsWith("autodesk.parameter."));
            if (forgeStr != null)
            {
                var displayName = strs.FirstOrDefault(s => s.StartsWith('&') && s.Length > 1)
                    ?? strs.FirstOrDefault(s => StringScanner.IsValidParamName(s) && s.Contains(" - ") && s.Length <= 80)
                    ?? strs.FirstOrDefault(s => StringScanner.IsValidParamName(s));
                if (displayName == null && state.ElemStrings.TryGetValue(eid, out var blkStrs))
                    displayName = blkStrs.FirstOrDefault(s => s.StartsWith('&') && s.Length > 1) ?? blkStrs.FirstOrDefault(StringScanner.IsValidParamName);
                state.ForgeParamDefs[eid] = (forgeStr, StringScanner.NormalizeParamName(displayName));
            }
        }

        // Fill missing display names from scan strings
        foreach (var eid in state.ForgeParamDefs.Keys.ToList())
        {
            if (state.ForgeParamDefs[eid].DisplayName != null) continue;
            if (state.ElemScanStrings.TryGetValue(eid, out var scanStrs))
            {
                var name = scanStrs.FirstOrDefault(StringScanner.IsValidParamName);
                if (name != null)
                    state.ForgeParamDefs[eid] = (state.ForgeParamDefs[eid].ForgeId, StringScanner.NormalizeParamName(name));
            }
        }
    }


    /// <summary>Collects captions from the raw [FFFFFFFF][header][GUID][name] pattern in one inflated chunk.</summary>
    internal static Dictionary<Guid, string>? ScanRawParameterCaptions(ReadOnlySpan<byte> chunk, ParsingState? ownerLookup,
        out Dictionary<uint, (Guid Guid, string Caption)>? ownedCaptions) =>
        ScanRawParameterCaptions(chunk, ownerLookup, out ownedCaptions, out _);

    internal static Dictionary<Guid, string>? ScanRawParameterCaptions(ReadOnlySpan<byte> chunk, ParsingState? ownerLookup,
        out Dictionary<uint, (Guid Guid, string Caption)>? ownedCaptions, out bool hasLayout)
    {
        hasLayout = false;
        ownedCaptions = null;
        Dictionary<Guid, string>? captions = null;
        Span<char> decodedName = stackalloc char[200];
        int next = 0;
        uint candidates = 0;
        int end = chunk.Length - 39;
        uint layouts = 0;
        int s;
        while ((s = NextRawCaptionSentinel(chunk, end, ref next, ref candidates, ref layouts, out uint offsets)) >= 0)
        {
            // These bytes overlap every possible GUID. Four FF bytes would reject them all.
            if (BitConverter.ToUInt32(chunk[(s + 14)..]) == uint.MaxValue) continue;
            bool tookCaption = false;
            // Visit the surviving header offsets in ascending order, including later marked layouts.
            for (; offsets != 0; offsets &= offsets - 1)
            {
                int guidOff = s + 4 + BitOperations.TrailingZeroCount(offsets);
                int afterGuid = guidOff + 16;
                if (chunk[afterGuid] != 0 || chunk[afterGuid + 1] != 0) continue;
                uint nameLen = BitConverter.ToUInt32(chunk[(afterGuid + 2)..]);
                if (nameLen < 3 || nameLen > 200) continue;
                if (afterGuid + 6 + nameLen * 2 > chunk.Length) continue;
                byte loFirst = chunk[afterGuid + 6], hiFirst = chunk[afterGuid + 7];
                bool marked = loFirst == 0x26 && (hiFirst == 0x20 || hiFirst == 0x00) || hiFirst == 0x04;
                bool ascii = hiFirst == 0x00 && (loFirst is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z');
                if (!marked && (tookCaption || !ascii)) continue;
                var guidBytes = chunk.Slice(guidOff, 16);
                if (Vector128.IsHardwareAccelerated)
                {
                    var bytes = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(guidBytes));
                    if (BitOperations.PopCount(Vector128.Equals(bytes, Vector128.Create(byte.MaxValue)).ExtractMostSignificantBits()) > 3
                        || BitOperations.PopCount(Vector128.Equals(bytes, Vector128<byte>.Zero).ExtractMostSignificantBits()) > 10)
                        continue;
                }
                else
                {
                    int ff = 0, zz = 0;
                    for (int b = 0; b < 16; b++) { if (guidBytes[b] == 0xFF) ff++; if (guidBytes[b] == 0x00) zz++; }
                    if (ff > 3 || zz > 10) continue;
                }
                var guid = new Guid(guidBytes);
                for (int k = 0; k < (int)nameLen; k++)
                {
                    byte lo = chunk[afterGuid + 6 + k * 2], hi = chunk[afterGuid + 6 + k * 2 + 1];
                    decodedName[k] = hi == 0x04 ? (char)(0x0400 | lo) : hi == 0x20 ? (char)(0x2000 | lo) : (char)lo;
                }
                var rawName = decodedName[..(int)nameLen].Trim();
                if (rawName.Length > 0 && (rawName[0] == '\u2026' || rawName[0] == '&')) rawName = rawName[1..];
                string? caption = rawName.IsEmpty ? null : new string(rawName);
                if (!tookCaption)
                {
                    // The general caption scan uses the first valid layout at this sentinel.
                    if (caption != null) (captions ??= new()).TryAdd(guid, caption);
                    hasLayout = tookCaption = true;
                }
                if (ownerLookup == null) break;
                // The first marked layout supplies the same first GUID and name as the owner scan.
                if (!marked || caption == null) continue;
                uint owner = FindRawCaptionOwner(chunk, s, ownerLookup);
                if (owner != 0) (ownedCaptions ??= []).TryAdd(owner, (guid, caption));
                break;
            }
        }
        return captions;
    }

    private static int NextRawCaptionSentinel(ReadOnlySpan<byte> chunk, int end, ref int next, ref uint candidates,
        ref uint layouts, out uint offsets)
    {
        // Bit k denotes a GUID starting k bytes after the shortest header. The scalar tail tests all six.
        const uint allOffsets = 0b10101010101;
        offsets = allOffsets;
        const int startsPerVector = 13;
        if (Vector128.IsHardwareAccelerated)
        {
            ref byte start = ref MemoryMarshal.GetReference(chunk);
            var ones = Vector128.Create(byte.MaxValue);
            while (candidates == 0 && next <= end - startsPerVector)
            {
                uint ff = Vector128.Equals(Vector128.LoadUnsafe(ref start, (nuint)next), ones).ExtractMostSignificantBits();
                candidates = ff & (ff >> 1) & (ff >> 2) & (ff >> 3);
                if (candidates != 0)
                {
                    // Exclude a run of FF bytes in the GUID shared by every header layout.
                    uint guid = Vector128.Equals(Vector128.LoadUnsafe(ref start, (nuint)(next + 14)), ones).ExtractMostSignificantBits();
                    candidates &= ~(guid & (guid >> 1) & (guid >> 2) & (guid >> 3));
                    if (candidates != 0 && BitConverter.IsLittleEndian)
                    {
                        // For each start one of six GUID layouts must end in 00 00 nn 00 00 00
                        // (length 3..200). Two overlapping loads cover offsets 20..47 for
                        // all 13 starts. The loop requires at least 39 + 13 bytes.
                        var lo = Vector128.LoadUnsafe(ref start, (nuint)(next + 20));
                        var hi = Vector128.LoadUnsafe(ref start, (nuint)(next + 32));
                        uint zero = Vector128.Equals(lo, Vector128<byte>.Zero).ExtractMostSignificantBits()
                            | (Vector128.Equals(hi, Vector128<byte>.Zero).ExtractMostSignificantBits() << 12);
                        uint pair = zero & (zero >> 1);
                        layouts = pair & (~zero >> 2) & (pair >> 3) & (zero >> 5);
                        uint three = layouts | (layouts >> 2) | (layouts >> 4);
                        candidates &= three | (three >> 6);
                    }
                }
                next += startsPerVector;
            }
            if (candidates != 0)
            {
                int startIndex = BitOperations.TrailingZeroCount(candidates);
                candidates &= candidates - 1;
                if (BitConverter.IsLittleEndian) offsets &= layouts >> startIndex;
                return next - startsPerVector + startIndex;
            }
        }

        if (next >= end) return -1;
        ReadOnlySpan<byte> sentinel = [0xFF, 0xFF, 0xFF, 0xFF];
        int found = chunk[next..(end + 3)].IndexOf(sentinel);
        if (found < 0) return -1;
        int offsetInChunk = next + found;
        next = offsetInChunk + 1;
        return offsetInChunk;
    }

    private static uint FindRawCaptionOwner(ReadOnlySpan<byte> chunk, int sentinelOffset, ParsingState state)
    {
        for (int back = sentinelOffset - 4; back >= Math.Max(0, sentinelOffset - 600); back -= 2)
        {
            uint id = BitConverter.ToUInt32(chunk[back..]);
            if (id > 200000 && id < 400000 && state.AllKnownIds.Contains(id) && state.IsParameterElement(id))
                return id;
        }
        return 0;
    }

    /// <summary>Resolves raw caption GUIDs to parameter elements after the ForgeId captions have been applied.</summary>
    private static void ApplyRawParameterCaptions(ParsingState state, Dictionary<Guid, string> guidToCaption,
        StringScanner.ElementIdIndex knownIds, Dictionary<Guid, uint>?[]? idsByChunk,
        ref int applied, TextWriter? diag)
    {
        if (guidToCaption.Count == 0)
        {
            diag?.WriteLine("  GUID+Caption scan: no captions found");
            return;
        }

        // Resolve GUID to elemId via record chunk table [GUID:16][elemId:4]
        var guidToElemId = new Dictionary<Guid, uint>();
        foreach (var (eid, g) in state.ParamDefGuids)
            guidToElemId.TryAdd(g, eid);
        foreach (var (eid, def) in state.ForgeParamDefs)
        {
            var g = BipHelpers.ParseGuidFromForgeId(def.ForgeId);
            if (g.HasValue) guidToElemId.TryAdd(g.Value, eid);
        }
        if (idsByChunk == null)
        {
            var captionPrefixes = BuildGuidPrefixSet(guidToCaption.Keys);
            idsByChunk = new Dictionary<Guid, uint>?[state.RecordChunks.Count];
            PartitionChunks.ScanReadOnly(state.RecordChunks, 0, idsByChunk.Length, (index, chunk) =>
            {
                var ids = new Dictionary<Guid, uint>();
                MapRecordChunkGuids(chunk, guidToCaption, captionPrefixes, knownIds, ids);
                if (ids.Count > 0) idsByChunk[index] = ids;
            });
        }
        foreach (var ids in idsByChunk)
            if (ids != null)
                foreach (var (guid, eid) in ids) guidToElemId[guid] = eid;
        int guidApplied = 0;
        foreach (var (guid, caption) in guidToCaption)
        {
            if (!guidToElemId.TryGetValue(guid, out var eid)) continue;
            if (!state.ForgeParamDefs.TryGetValue(eid, out var existing) || existing.DisplayName == null)
            {
                state.ForgeParamDefs[eid] = (existing.ForgeId ?? "", caption);
                guidApplied++;
                applied++;
            }
            state.ParamDefGuids.TryAdd(eid, guid);
        }
        diag?.WriteLine($"  GUID+Caption scan: {guidToCaption.Count} GUIDs, {guidToElemId.Count} mapped, {guidApplied} applied");
    }

    /// <summary>Marks the first two stored bytes of every caption GUID.</summary>
    internal static bool[] BuildGuidPrefixSet(IEnumerable<Guid> guids)
    {
        var prefixes = new bool[1 << 16];
        Span<byte> buf = stackalloc byte[16];
        foreach (var g in guids)
        {
            g.TryWriteBytes(buf);
            prefixes[buf[0] | (buf[1] << 8)] = true;
        }
        return prefixes;
    }

    /// <summary>Scans one record chunk at every even offset for [GUID:16][elemId:4] where the GUID has a caption; the last match wins.
    /// Check the two-byte prefix and the element ID before looking up the full GUID.</summary>
    internal static void MapRecordChunkGuids(ReadOnlySpan<byte> chunk, Dictionary<Guid, string> guidToCaption,
        bool[] prefixes, StringScanner.ElementIdIndex knownIds, Dictionary<Guid, uint> guidToElemId)
    {
        if (guidToCaption.Count == 0) return;
        for (int i = 0; i + 20 <= chunk.Length; i += 2)
        {
            if (!prefixes[chunk[i] | (chunk[i + 1] << 8)]) continue;
            uint eid = BitConverter.ToUInt32(chunk[(i + 16)..]);
            if (eid < 100 || !knownIds.Contains(eid)) continue;
            var guid = new Guid(chunk.Slice(i, 16));
            if (guidToCaption.ContainsKey(guid)) guidToElemId[guid] = eid;
        }
    }

    /// <summary>Collect the first valid GUID and name in each 0x0B39 block while its chunk is borrowed.</summary>
    internal static List<(uint Id, Guid Guid, string Name)>? ScanBlockParameterGuids(
        ReadOnlySpan<byte> chunk, HashSet<uint> knownIds)
    {
        List<(uint, Guid, string)>? definitions = null;
        int pos = 0;
        while (pos <= chunk.Length - 16)
        {
            uint beid = BitConverter.ToUInt32(chunk[pos..]);
            int bsz = BitConverter.ToInt32(chunk[(pos + 8)..]);
            uint bci = BlockHeader.Narrow.ClassWord(chunk, pos);
            if (bsz < 0 || bsz > chunk.Length - pos - 16) break;

            if ((bci & 0xFFFF) == 0x0B39 && bsz >= 40 && beid > 0 && knownIds.Contains(beid))
            {
                int dataStart = pos + 16;
                int dataEnd = dataStart + bsz;
                // 0x0B39 block format: [...description...][FFFFFFFF][N-byte hdr][GUID:16][00 00][nameLen:4][name][ForgeId]
                // Find FFFFFFFF sentinel, then scan for GUID at various offsets
                bool foundGuidInBlock = false;
                for (int s = dataStart; s + 4 <= dataEnd - 30 && !foundGuidInBlock; s++)
                {
                    if (BitConverter.ToUInt32(chunk[s..]) != 0xFFFFFFFF) continue;
                    // Try multiple header sizes (4-12 bytes after sentinel including the FFFFFFFF)
                    for (int hdrSize = 4; hdrSize <= 14 && !foundGuidInBlock; hdrSize += 2)
                    {
                        int guidOff = s + hdrSize;
                        if (guidOff > dataEnd - 22) continue;
                        int afterGuid = guidOff + 16;
                        if (chunk[afterGuid] != 0 || chunk[afterGuid + 1] != 0) continue;
                        uint nameLen = BitConverter.ToUInt32(chunk[(afterGuid + 2)..]);
                        if (nameLen < 3 || nameLen > 200) continue;
                        if (nameLen * 2 > dataEnd - afterGuid - 6) continue;
                        byte nhi = chunk[afterGuid + 7];
                        if (nhi != 0x00 && nhi != 0x04 && nhi != 0x20) continue;

                        var guidBytes = chunk.Slice(guidOff, 16);
                        var guid = new Guid(guidBytes);
                        if (guid == Guid.Empty) continue;
                        int ffCnt = 0;
                        for (int b = 0; b < 16; b++) if (guidBytes[b] == 0xFF) ffCnt++;
                        if (ffCnt > 3) continue;

                        var sb = new System.Text.StringBuilder();
                        for (int k = 0; k < (int)nameLen; k++)
                        {
                            byte lo = chunk[afterGuid + 6 + k * 2];
                            byte hi = chunk[afterGuid + 6 + k * 2 + 1];
                            sb.Append(hi == 0x04 ? (char)(0x0400 | lo) : hi == 0x20 ? (char)(0x2000 | lo) : (char)lo);
                        }
                        string rawName = sb.ToString().Trim();
                        // Strip leading ellipsis (U+2026) or & prefix
                        if (rawName.Length > 0 && (rawName[0] == '\u2026' || rawName[0] == '&'))
                            rawName = rawName[1..];

                        (definitions ??= []).Add((beid, guid, rawName));
                        foundGuidInBlock = true;
                    }
                }
            }
            pos += 16 + bsz;
        }
        return definitions;
    }

    // Worker submissions and local retries may arrive out of order. Only apply the final
    // results, in partition order, after the text definitions and before the raw captions.
    internal static int ApplyBlockParameterGuids(ParsingState state,
        List<(uint Id, Guid Guid, string Name)>?[] byChunk)
    {
        int found = 0;
        foreach (var definitions in byChunk)
        {
            if (definitions == null) continue;
            foreach (var (id, guid, name) in definitions)
            {
                if (name.Length != 0 && (!state.ForgeParamDefs.TryGetValue(id, out var existing) || existing.DisplayName == null))
                    state.ForgeParamDefs[id] = (existing.ForgeId ?? "", name);
                if (state.ParamDefGuids.TryAdd(id, guid)) found++;
            }
        }
        return found;
    }

    /// <summary>Resolve unit symbols for parameters using ForgeTypeId pipeline and BIP name heuristics.
    /// Chain: ForgeId to ForgeParamSpecs (0x0B3A), specType, unit category, symbol.</summary>
    /// <summary>Recover the active project-location transform. The dominant repeated
    /// Z-rotation is true north; the survey BasePoint stores matching internal and shared
    /// positions, from which the translation follows exactly.</summary>
    internal static double[]? FindSharedTransform(
        IReadOnlyList<byte[]> chunks,
        IReadOnlyDictionary<uint, (double[] Internal, double[] Shared)> basePoints,
        IReadOnlyDictionary<uint, ElementRecord> records,
        TextWriter? diag)
    {
        // A general-angle Z-rotation matrix appears in ONE record per rotated family
        // instance (unique angle) AND in MANY records for the shared true-north (all the
        // site-plan geometry carries the same angle). Histogram the general angles; a
        // dominant one that clears a threshold IS the project north. Axis-aligned models
        // have no general-angle winner, in which case the identity rotation is used.
        static bool Unit(double v) => !double.IsNaN(v) && Math.Abs(v) <= 1.0000001;
        static bool AxisAligned(double s) =>
            Math.Abs(s) < 1e-4 || Math.Abs(Math.Abs(s) - 1) < 1e-4;
        var votes = new Dictionary<long, (int Count, int Chunk, int Offset, double C, double S)>();
        bool vectorized = BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated;
        var signMask = Vector128.Create((byte)0x7F);
        var unitExponent = Vector128.Create((byte)0x3F);
        PartitionChunks.ScanReadOnlyInOrder(chunks, (chunkIndex, chunk) =>
        {
            int limit = chunk.Length - 71;
            int off = 0;
            if (vectorized)
            {
                // The eligible c01 interval and c22 tolerance both use 0x3F in
                // their high byte after masking the sign. Keep NaN c22 candidates
                // because the existing tolerance comparison also accepts them.
                ref byte data = ref MemoryMarshal.GetReference(chunk);
                int width = Vector128<byte>.Count;
                for (; off <= limit - width; off += width)
                {
                    var sin = Vector128.LoadUnsafe(ref data, (nuint)(off + 15)) & signMask;
                    var axis = Vector128.LoadUnsafe(ref data, (nuint)(off + 71)) & signMask;
                    uint matches = (Vector128.Equals(sin, unitExponent)
                        & (Vector128.Equals(axis, unitExponent) | Vector128.Equals(axis, signMask)))
                        .ExtractMostSignificantBits();
                    while (matches != 0)
                    {
                        Vote(chunk, chunkIndex, off + BitOperations.TrailingZeroCount(matches));
                        matches &= matches - 1;
                    }
                }
            }

            // For 1e-4 <= |c01| <= 1.0000001, its high byte is 0x3F or 0xBF.
            for (; off < limit; off++)
            {
                int next = chunk.Slice(off + 15, limit - off).IndexOfAny((byte)0x3F, (byte)0xBF);
                if (next < 0) break;
                off += next;
                Vote(chunk, chunkIndex, off);
            }
        });

        void Vote(ReadOnlySpan<byte> chunk, int chunkIndex, int off)
        {
            double c00 = BitConverter.ToDouble(chunk[off..]);
            double c01 = BitConverter.ToDouble(chunk[(off + 8)..]);
            if (!Unit(c00) || !Unit(c01) || AxisAligned(c01)) return;
            double c02 = BitConverter.ToDouble(chunk[(off + 16)..]);
            double c10 = BitConverter.ToDouble(chunk[(off + 24)..]);
            double c11 = BitConverter.ToDouble(chunk[(off + 32)..]);
            double c12 = BitConverter.ToDouble(chunk[(off + 40)..]);
            double c20 = BitConverter.ToDouble(chunk[(off + 48)..]);
            double c21 = BitConverter.ToDouble(chunk[(off + 56)..]);
            double c22 = BitConverter.ToDouble(chunk[(off + 64)..]);
            if (Math.Abs(c02) > 1e-9 || Math.Abs(c12) > 1e-9 || Math.Abs(c20) > 1e-9
                || Math.Abs(c21) > 1e-9 || Math.Abs(c22 - 1) > 1e-9) return;
            if (Math.Abs(c00 * c00 + c01 * c01 - 1) > 1e-9) return;
            if (Math.Abs(c10 + c01) > 1e-9 || Math.Abs(c11 - c00) > 1e-9) return;
            long key = (long)Math.Round(Math.Atan2(c01, c00) * 1e6);
            if (!votes.TryGetValue(key, out var vote))
                votes[key] = (1, chunkIndex, off, c00, c01);
            // Keep the first matrix in the original alignment-first order.
            else if (vote.Chunk == chunkIndex && (off & 7) < (vote.Offset & 7))
                votes[key] = (vote.Count + 1, chunkIndex, off, c00, c01);
            else
                votes[key] = (vote.Count + 1, vote.Chunk, vote.Offset, vote.C, vote.S);
        }

        double cc = 1, ss = 0;
        bool foundRotation = false;
        var ranked = votes.Values.OrderByDescending(v => v.Count)
            .ThenBy(v => v.Chunk).ThenBy(v => v.Offset & 7).ThenBy(v => v.Offset).Take(2).ToList();
        int top = ranked.Count > 0 ? ranked[0].Count : 0;
        int runner = ranked.Count > 1 ? ranked[1].Count : 0;
        diag?.WriteLine($"Shared transform signals: basePoints={basePoints.Count}, rotations={votes.Count}, top={top}, runner={runner}");
        // Require a clear, well-supported winner: the shared north is carried by many
        // records; a stray furniture angle is not (and does not clear a 2.5x runner-up).
        if (top >= 8 && top * 2 >= runner * 5)
        {
            (cc, ss) = (ranked[0].C, ranked[0].S);
            foundRotation = true;
        }
        diag?.WriteLine($"SharedTransform diag: foundRotation={foundRotation} cc={cc:R} ss={ss:R} "
            + $"angleRad={Math.Atan2(ss, cc):R} votes={votes.Count} top={top} runner={runner}");
        if (diag != null && ranked.Count > 0)
        {
            var (_, _, _, topC, topS) = ranked[0];
            diag.WriteLine($"SharedTransform diag: topWinner(rawVote) angleRad={Math.Atan2(topS, topC):R} "
                + $"c={topC:R} s={topS:R} count={top}");
        }
        if (diag != null && ranked.Count > 1)
        {
            var (_, _, _, runnerC, runnerS) = ranked[1];
            diag.WriteLine($"SharedTransform diag: runnerUp angleRad={Math.Atan2(runnerS, runnerC):R} "
                + $"c={runnerC:R} s={runnerS:R} count={runner}");
        }

        if (diag != null)
        {
            foreach (var kv in basePoints)
            {
                records.TryGetValue(kv.Key, out var rec);
                diag.WriteLine($"SharedTransform diag: basePoint id={kv.Key} category={rec?.CategoryId} "
                    + $"internal=[{string.Join(",", kv.Value.Internal.Select(v => v.ToString("R")))}] "
                    + $"shared=[{string.Join(",", kv.Value.Shared.Select(v => v.ToString("R")))}]");
            }
        }

        var surveyPoint = basePoints.FirstOrDefault(kv =>
            records.TryGetValue(kv.Key, out var record) && record.CategoryId == -2001272);
        if (surveyPoint.Value.Internal is { Length: >= 3 } internalPoint
            && surveyPoint.Value.Shared is { Length: >= 3 } sharedPoint)
        {
            double tx = sharedPoint[0] - (cc * internalPoint[0] - ss * internalPoint[1]);
            double ty = sharedPoint[1] - (ss * internalPoint[0] + cc * internalPoint[1]);
            double tz = sharedPoint[2] - internalPoint[2];
            diag?.WriteLine($"SharedTransform diag: internal=[{internalPoint[0]:R},{internalPoint[1]:R},{internalPoint[2]:R}]");
            diag?.WriteLine($"SharedTransform diag: shared=[{sharedPoint[0]:R},{sharedPoint[1]:R},{sharedPoint[2]:R}]");
            diag?.WriteLine($"SharedTransform diag: tx={tx:R} ty={ty:R} tz={tz:R} "
                + $"txNoRotation={sharedPoint[0] - internalPoint[0]:R} tyNoRotation={sharedPoint[1] - internalPoint[1]:R}");
            return [cc, ss, 0, -ss, cc, 0, 0, 0, 1.0, tx, ty, tz];
        }

        // Preserve the previous rotation-only behavior for files whose survey point is
        // absent or could not be decoded. With neither signal there is no shared transform.
        return foundRotation
            ? [cc, ss, 0, -ss, cc, 0, 0, 0, 1.0, 0, 0, 0.0]
            : null;
    }

    /// <summary>The active project location as the IFC site needs it: the internal-to-shared transform (the
    /// <see cref="RevitFileInfo.SharedTransform"/> layout), the GeoSite coordinates and the project base point's
    /// shared elevation (feet).</summary>
    internal sealed record ActiveProjectLocation(
        double[] SharedTransform, double? Latitude, double? Longitude, double ElevationFeet, string? PlaceName = null,
        double? TimeZoneHours = null);

    /// <summary>Resolve the active project location exactly: ActiveGeoLocationTrackingElement names the active
    /// GeoLocation, whose Trf holds the angle to true north and the origin, and whose symbol is the GeoSite with
    /// the latitude and longitude. Revit maps an internal point P to shared coordinates as R(P - origin), R being
    /// the rotation by the angle, so the internal-to-shared transform is R with translation -R*origin; the base
    /// points are not involved. Null when the active location is absent, ambiguous, not a rotation about Z, or
    /// disagrees with the survey point's stored shared position (the caller then keeps its older fallback).</summary>
    internal static ActiveProjectLocation? ResolveActiveProjectLocation(ParsingState state, TextWriter? diag)
    {
        if (state.ActiveGeoLocations.Count != 1
            || !state.GeoLocations.TryGetValue(state.ActiveGeoLocations.Values.Single(), out var location))
        {
            diag?.WriteLine($"Active project location: unresolved (trackers={state.ActiveGeoLocations.Count}, locations={state.GeoLocations.Count})");
            return null;
        }
        var (m, o, symbolId) = location;
        const double Tolerance = 1e-9;
        if (m.Concat(o).Any(v => !double.IsFinite(v))
            || Math.Abs(m[2]) > Tolerance || Math.Abs(m[5]) > Tolerance
            || Math.Abs(m[6]) > Tolerance || Math.Abs(m[7]) > Tolerance || Math.Abs(m[8] - 1) > Tolerance
            || Math.Abs(m[0] * m[0] + m[1] * m[1] - 1) > Tolerance
            || Math.Abs(m[3] + m[1]) > Tolerance || Math.Abs(m[4] - m[0]) > Tolerance)
        {
            diag?.WriteLine("Active project location: Trf is not a rotation about Z");
            return null;
        }
        double c = m[0], s = m[1];
        // shared = R(internal - origin), R = [[c, -s], [s, c]]  =>  translation = -R * origin
        // (0.0 - x, not -x, so a zero component never becomes -0).
        double tx = 0.0 - (c * o[0] - s * o[1]);
        double ty = 0.0 - (s * o[0] + c * o[1]);
        double tz = 0.0 - o[2];

        // The survey point stores its own shared position; it must be the image of its internal position.
        var survey = state.BasePointCoordinates.FirstOrDefault(kv =>
            state.Records.TryGetValue(kv.Key, out var record) && record.CategoryId == -2001272);
        if (survey.Value.Internal is { Length: >= 3 } sInternal && survey.Value.Shared is { Length: >= 3 } sShared)
        {
            double dx = c * sInternal[0] - s * sInternal[1] + tx - sShared[0];
            double dy = s * sInternal[0] + c * sInternal[1] + ty - sShared[1];
            double dz = sInternal[2] + tz - sShared[2];
            if (Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) > 1e-6)
            {
                diag?.WriteLine($"Active project location: survey point disagrees by ({dx:R},{dy:R},{dz:R}) ft");
                return null;
            }
        }

        var projectBasePoint = state.BasePointCoordinates.FirstOrDefault(kv =>
            state.Records.TryGetValue(kv.Key, out var record) && record.CategoryId == -2001271);
        double elevation = projectBasePoint.Value.Internal is { Length: >= 3 } pInternal ? pInternal[2] + tz : 0;
        double? latitude = null, longitude = null;
        double? timeZoneHours = null;
        string? placeName = null;
        if (symbolId > 0 && state.GeoSites.TryGetValue((uint)symbolId, out var site)
            && site.Latitude is >= -Math.PI / 2 and <= Math.PI / 2 && site.Longitude is >= -Math.PI and <= Math.PI)
        {
            (latitude, longitude) = site;
            if (state.GeoSiteTimeZones.TryGetValue((uint)symbolId, out double timeZone)) timeZoneHours = timeZone;
            placeName = state.GeoSitePlaceNames.GetValueOrDefault((uint)symbolId);
        }
        diag?.WriteLine($"Active project location: angle={Math.Atan2(s, c) * 180 / Math.PI:F4}deg "
            + $"translation=({tx:R},{ty:R},{tz:R}) ft, lat/lon={latitude?.ToString("R") ?? "?"}/{longitude?.ToString("R") ?? "?"}, elevation={elevation:R} ft, place={placeName ?? "?"}");
        return new ActiveProjectLocation([c, s, 0, -s, c, 0, 0, 0, 1.0, tx, ty, tz], latitude, longitude, elevation,
            placeName, timeZoneHours);
    }

    internal static void FinalizeParameterValues(RevitFileInfo rvtInfo, ParsingState state, UserParameterCatalog? userParameters = null)
    {
        // A file with its own schema stores the spec of every parameter it defines. The scan that fills ForgeParamSpecs pairs
        // the first spec string with the first "autodesk.parameter." string of a block, which in such a file is a parameter
        // group, so a defined parameter takes its unit from its stored definition and never from that table.
        var ownDefinitions = state.ReadsOwnLayout ? userParameters?.Definitions : null;
        var unitChange = DisplayUnitChanges(state.ForgeParamSpecs, ownDefinitions);
        var (hasZeroPhase, hasZeroDimStyle) = Parameter.ResolveZeroElementIdDomains(rvtInfo, state);
        var archive = state.ArchiveSceneParameters;
        if (archive != null)
        {
            var relevant = Parameter.ZeroReferenceKinds.Resolved;
            if (hasZeroPhase) relevant |= Parameter.ZeroReferenceKinds.Phase;
            if (hasZeroDimStyle) relevant |= Parameter.ZeroReferenceKinds.DimensionStyle;
            foreach (var element in rvtInfo.Elements)
            {
                if (ownDefinitions != null) FillStoredUserValues(element, userParameters!);
                if (element.CanSkipArchivedValueFinalization) continue;
                // Zero-id resolution depends on the owner. Only unit metadata can be
                // reconstructed from the parameter alone when a consumer reads it.
                if (!ElementParameterArchive.TryDeferDisplayUnits(element, relevant, unitChange))
                    Finalize(element);
            }
        }
        else Parallel.For(0, rvtInfo.Elements.Count, index =>
        {
            if (ownDefinitions != null) FillStoredUserValues(rvtInfo.Elements[index], userParameters!);
            Finalize(rvtInfo.Elements[index]);
        });

        void Finalize(Element elem)
        {
            int index = -1;
            foreach (var param in elem.ReadParameters)
            {
                index++;
                bool resolves = param.StorageType == StorageType.ElementId && param.Value is int id && id == 0
                    && Parameter.IsValidZeroElementIdTarget(elem, param.Id, hasZeroPhase, hasZeroDimStyle);
                if (param.HasResolvedZeroElementId != resolves)
                    elem.Parameters[index].HasResolvedZeroElementId = resolves;
                if (param.StorageType == StorageType.Double && unitChange(param) is { } units)
                    elem.Parameters[index].SetDisplayUnits(units);
            }
            archive?.Invoke(elem);
        }
    }

    // Archived lists outlive the parser. Retain only the finished spec map and the
    // shared per-definition cache, never the reader state or the model.
    private static Func<Parameter, Parameter.Metadata?> DisplayUnitChanges(Dictionary<string, string> specs,
        IReadOnlyDictionary<int, UserParameterDefinition>? ownDefinitions)
    {
        var bySource = new System.Collections.Concurrent.ConcurrentDictionary<
            (string? ForgeId, string? Name), Parameter.Metadata?>();
        var byStoredSpec = new System.Collections.Concurrent.ConcurrentDictionary<string, Parameter.Metadata?>();
        return param =>
        {
            if (ownDefinitions != null && param.Id > 0 && ownDefinitions.TryGetValue(param.Id, out var ownDefinition))
                return ownDefinition.Spec is { } storedSpec
                    ? Changed(param, byStoredSpec.GetOrAdd(storedSpec, static spec => DisplayUnits(spec, null))) : null;
            var units = bySource.GetOrAdd((param.ForgeId, param.DefinitionName), static (source, map) =>
                DisplayUnits(source.ForgeId == null ? null : map.GetValueOrDefault(source.ForgeId), source.Name), specs);
            return Changed(param, units);
        };

        static Parameter.Metadata? Changed(Parameter param, Parameter.Metadata? units) =>
            units != null && (units.SpecType != param.SpecType || units.Symbol != param.UnitSymbol
                || units.Factor != param.ConversionFactor) ? units : null;
    }

    /// <summary>A user parameter a family chain or a record body listed without a value gets the value the file stores for it: the
    /// element's own (a symbol's type default included), else what the catalog resolves for an instance from its symbol. A flag
    /// listed as 0 is the stored Yes. Numbers are left alone: the type default of a number is not what an instance prints.</summary>
    private static void FillStoredUserValues(Element elem, UserParameterCatalog catalog)
    {
        // An archived list is opened for changes only when a value of it can be filled.
        if (!elem.ReadParameters.Any(CanFill)) return;
        var empty = elem.Parameters.Where(CanFill).ToList();
        IReadOnlyList<UserParameterEntry>? entries = null;
        foreach (var target in empty)
        {
            var definition = catalog.Definitions[target.Id];
            UserParameterValue? value = catalog.StoredValueOf(elem, target.Id);
            if (value == null)
            {
                entries ??= catalog.EntriesOf(elem);
                foreach (var entry in entries)
                    if (entry.Definition.Id == target.Id) { value = entry.Value; break; }
            }
            if (value is not { } v) continue;
            switch (definition.Storage)
            {
                case StorageType.Integer: target.StorageType = StorageType.Integer; target.Value = v.Integer; break;
                case StorageType.ElementId: target.StorageType = StorageType.ElementId; target.Value = v.ElementId; break;
                case StorageType.String: target.StorageType = StorageType.String; target.Value = v.Text ?? ""; break;
            }
        }

        bool CanFill(Parameter p) => p.Id > 0 && !p.FromNativeFields && IsEmptyValue(p)
            && catalog.Definitions.TryGetValue(p.Id, out var definition)
            && definition.Storage is (StorageType.Integer or StorageType.ElementId or StorageType.String);
    }

    /// <summary>A value a chain or a record body only held a slot for: none, 0, -1 or an empty string. A number 0 counts too: the
    /// number table of an element lists every parameter a NamedParam stores as a number first, so a flag shows as 0.0 there.</summary>
    internal static bool IsEmptyValue(Parameter p) =>
        p.HasNoRevitValue || p.Value is null or 0 or -1 or 0.0 or "";

    /// <summary>The display unit of a number: by its spec, else by the words of its built-in name; null when neither gives
    /// one.</summary>
    internal static Parameter.Metadata? DisplayUnits(string? specType, string? name)
    {
        string? unitCat = specType != null ? GetUnitCategory(specType) : null;
        if (unitCat == null && name != null)
            unitCat = GetUnitCategoryFromBipName(name);
        if (unitCat == null) return null;
        var (symbol, factor) = GetUnitDisplay(unitCat);
        return new Parameter.Metadata(SpecType: specType, Symbol: symbol, Factor: factor);
    }

    /// <summary>Extract unit category from spec type URN.</summary>
    private static string? GetUnitCategory(string specType)
    {
        // Extract the measurement type from spec URN
        // e.g. "autodesk.spec.aec:length-2.0.0" gives "length"
        // e.g. "autodesk.spec.aec.electrical:current-1.0.0" gives "current"
        int colon = specType.LastIndexOf(':');
        if (colon < 0) return null;
        string name = specType[(colon + 1)..];
        int dash = name.IndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }

    /// <summary>Infer unit category from BIP parameter name.</summary>
    private static string? GetUnitCategoryFromBipName(string bipName)
    {
        if (bipName.Contains("WIDTH") || bipName.Contains("HEIGHT") || bipName.Contains("LENGTH")
            || bipName.Contains("OFFSET") || bipName.Contains("THICKNESS") || bipName.Contains("DEPTH")
            || bipName.Contains("DISTANCE") || bipName.Contains("RADIUS") || bipName.Contains("PERIMETER"))
            return "length";
        if (bipName.Contains("AREA")) return "area";
        if (bipName.Contains("VOLUME")) return "volume";
        if (bipName.Contains("ANGLE")) return "angle";
        return null;
    }

    /// <summary>Get the display unit symbol of a unit category and the factor from Revit's internal unit to it. The internal
    /// units are SI with the foot in place of the metre, so the factor has the power of the foot the quantity has. Both are null
    /// for a category whose conversion is not listed: a factor of 1 would pass the internal number off as converted.</summary>
    private static (string? symbol, double? factor) GetUnitDisplay(string unitCategory) => unitCategory switch
    {
        "length" or "barDiameter" or "cableTraySize" or "conduitSize" or "crackWidth"
            or "ductInsulationThickness" or "ductLiningThickness" or "ductSize"
            or "pipeInsulationThickness" or "pipeSize" or "pipeDimension"
            or "reinforcementCover" or "reinforcementLength" or "reinforcementSpacing"
            or "wireDiameter" or "displacement" or "sectionDimension"
            or "decimalSheetLength" or "sheetLength" or "distance" or "roughness" or "sectionProperty"
            or "stationing" or "stationingInterval"
            => ("mm", 304.8),
        "area" or "crossSection" or "sectionArea" or "reinforcementArea"
            => ("m\u00B2", 0.09290304),
        "surfaceAreaPerUnitLength" or "reinforcementAreaPerUnitLength"
            => ("m\u00B2/m", Foot),
        "volume" or "reinforcementVolume"
            => ("m\u00B3", 0.0283168466),
        "angle" or "siteAngle" or "rotation"
            => ("\u00B0", 180.0 / Math.PI),
        "number" or "factor" or "demandFactor" or "slope"
            => ("", 1.0),
        "temperature" or "colorTemperature"
            => ("K", 1.0), // stored in kelvin; degrees Celsius need an offset, which a factor cannot give
        "temperatureDifference"
            => ("\u0394\u00B0C", 1.0),
        "current" => ("A", 1.0),
        "potential" => ("V", Foot * Foot),
        "power" or "wattage" or "coolingLoad" or "heatingLoad" or "heatGain"
            => ("W", Foot * Foot),
        "apparentPower" => ("VA", Foot * Foot),
        "frequency" => ("Hz", 1.0),
        "illuminance" => ("lx", 1.0 / (Foot * Foot)),
        "luminousFlux" => ("lm", 1.0),
        "luminousIntensity" => ("cd", 1.0),
        "energy" => ("J", Foot * Foot),
        "pressure" or "stress" => ("Pa", 1.0 / Foot),
        "force" => ("N", Foot),
        "linearForce" => ("N/m", 1.0),
        "areaForce" => ("N/m\u00B2", 1.0 / Foot),
        "moment" => ("N\u00B7m", Foot * Foot),
        "mass" => ("kg", 1.0),
        "massPerUnitLength" => ("kg/m", 1.0 / Foot),
        "density" or "massDensity" => ("kg/m\u00B3", 1.0 / (Foot * Foot * Foot)),
        "velocity" => ("m/s", Foot),
        "airFlow" or "flow" => ("L/s", Foot * Foot * Foot * 1000.0),
        _ => (null, null),
    };

    /// <summary>The international foot in metres.</summary>
    private const double Foot = 0.3048;

    /// <summary>Rewrite instance ElemParamStrings user-param entries to use the
    /// project param def ID instead of the binary "family-local" key found in 0x702 blocks.
    /// Looks up each instance's typeId in FamilyParamMaps.</summary>
    private static void RemapInstanceParamKeys(ParsingState state, TextWriter? diag)
    {
        if (state.FamilyParamMaps.Count == 0)
        {
            diag?.WriteLine("Family param maps: 0 (no 0x725 mapping tables found)");
            return;
        }
        int remappedStrings = 0, remappedDoubles = 0, droppedNoMap = 0;
        // Double values already have project IDs. Only owners of strings need a lookup.
        foreach (var eid in state.ElemParamStrings.Keys.ToArray())
        {
            // Find the actual project type/symbol ID. ElemTable has no type column,
            // so resolve via ELEM_TYPE_PARAM / SYMBOL_ID_PARAM extracted
            // from the same 0x702 block during BIP int extraction.
            uint symbolId = 0;
            if (state.ElemBipInts.TryGetValue(eid, out var bipInts))
            {
                if (bipInts.TryGetValue(-1002050, out int t1) && t1 > 0) symbolId = (uint)t1;
                else if (bipInts.TryGetValue(-1002000, out int t2) && t2 > 0) symbolId = (uint)t2;
                else if (bipInts.TryGetValue(-1002052, out int t3) && t3 > 0) symbolId = (uint)t3;
            }
            if (symbolId == 0) continue;
            if (!state.FamilyParamMaps.TryGetValue(symbolId, out var map)) continue;
            if (state.ElemParamStrings.TryGetValue(eid, out var strs))
            {
                var remapped = new Dictionary<uint, string>();
                foreach (var (binKey, val) in strs)
                {
                    if (map.TryGetValue(binKey, out uint projKey))
                    {
                        remapped[projKey] = val;
                        remappedStrings++;
                    }
                    else
                    {
                        // No mapping: keep original key (won't match any record body entry, but harmless)
                        remapped[binKey] = val;
                        droppedNoMap++;
                    }
                }
                state.ElemParamStrings[eid] = remapped;
            }
            // NOTE: doubles from 0x702 blocks are stored under the paramKey of the entry whose
            // sentinel directly follows the double bytes; that paramKey is already the project
            // ID for doubles. Strings use family-local keys and need the chain remap above.
        }
        diag?.WriteLine($"Family param maps: {state.FamilyParamMaps.Count} symbols; remapped {remappedStrings} strings, {remappedDoubles} doubles ({droppedNoMap} unmapped)");
    }

    /// <summary>Gives a wall that has no width of its own the width of the wall type it refers to.
    /// No other value passes from a referenced record to an element.</summary>
    internal static void PropagateWallWidths(ParsingState state, TextWriter? diag)
    {
        // Wide scene elements read their native parameters. Nothing is added to a record owner of such a read, and a separate
        // block-only definition is never touched.
        if (!state.KeepExportProvenance && state.ReadSourceSceneGeometry && state.WideSchema != null
            && !state.R22View && !state.BlockOnlyIds.Any(state.Records.ContainsKey))
            return;

        int wallWidthPropagated = 0;
        // the width of the layers: a boundary of the grid left of the origin counts for the thickness of the type, not for its width
        double? StructureWidth(uint typeId) => state.WallTypeLayerGridWidthFeet.TryGetValue(typeId, out double layerGrid) ? layerGrid
            : state.BasicWallTypeThicknessFeet.TryGetValue(typeId, out double? thickness) && thickness is > 0 ? thickness : null;
        double? TypeWidth(uint typeId) =>
            // the width a wall of the type gave, as the Revit 2022 read takes it before any other
            state.WallTypeWidthsFromWalls.Contains(typeId) && state.WallTypeWidths.TryGetValue(typeId, out var wallWidth) ? wallWidth
            // the width the type's own structure gives (layer sum, or the extent of its vertical region grid), as the Revit 2022 read does
            : StructureWidth(typeId) is { } ownWidth ? ownWidth
            : state.CompoundLayers.TryGetValue(typeId, out var layers) && layers.Sum(layer => layer.ThicknessFt) is > 0 and var layerWidth ? layerWidth
            : state.WallTypeWidths.TryGetValue(typeId, out var width) ? width : null;
        foreach (var (eid, rec) in state.Records)
        {
            if (rec.CategoryId != -2000011) continue;
            state.ElemBipDoubles.TryGetValue(eid, out var bd);
            // The symbol of an in-place wall family is no wall type: it stores no width, and what the byte scan matched in its block or
            // took from an element it refers to is not one.
            if (state.ReadsOwnLayout && state.NativeRootClassNames.GetValueOrDefault(eid) == "FamilySymbol")
            {
                bd?.Remove(-1001000);
                continue;
            }
            // A wall type of a file with its own schema takes the width its own structure gives, not the width of a pattern a byte scan
            // matched in its block: the scan stops at a repeated coordinate or at the first run of a split grid.
            if (state.ReadsOwnLayout && bd != null && bd.TryGetValue(-1001000, out double scanned) && !state.WallTypeWidthsFromWalls.Contains(eid)
                && state.WallTypeWidths.TryGetValue(eid, out double scanWidth) && scanWidth == scanned
                && StructureWidth(eid) is { } structure && structure != scanned)
            {
                bd[-1001000] = state.WallTypeWidths[eid] = structure;
                wallWidthPropagated++;
                continue;
            }
            if (bd != null && bd.ContainsKey(-1001000)) continue;
            // A file read by its own schema stores the wall type in a field of the wall, and the width of a basic wall is the total
            // thickness of the layers of that type.
            if (state.ReadsOwnLayout)
            {
                if (state.NativeParams.TryGetValue(eid, out var nativeWall) && nativeWall.Fields.TryGetValue("m_WallAttributesId", out int wallTypeId)
                    && wallTypeId > 0 && TypeWidth((uint)wallTypeId) is { } typeWidth)
                {
                    if (bd == null) state.ElemBipDoubles[eid] = bd = new Dictionary<int, double>();
                    bd[-1001000] = typeWidth;
                    wallWidthPropagated++;
                }
                // A wall type that no grid scan gave a width has the width its own structure gives.
                else if (StructureWidth(eid) is { } ownWidth)
                {
                    if (bd == null) state.ElemBipDoubles[eid] = bd = new Dictionary<int, double>();
                    bd[-1001000] = ownWidth;
                    wallWidthPropagated++;
                }
                // A wall whose type has no width of its own (a curtain wall) takes the width of the first wall type it refers to that has
                // one, as the Revit 2022 read gives it.
                if (bd != null && bd.ContainsKey(-1001000)) continue;
            }
            foreach (var refId in rec.References)
            {
                if (refId == eid) continue;
                if (state.WallTypeWidths.TryGetValue(refId, out var tw))
                {
                    if (bd == null) state.ElemBipDoubles[eid] = bd = new Dictionary<int, double>();
                    bd[-1001000] = tw;
                    wallWidthPropagated++;
                    break;
                }
            }
        }
        if (wallWidthPropagated > 0)
            diag?.WriteLine($"Wall width propagated to {wallWidthPropagated} additional instances");
    }

    /// <summary>
    /// Scan all chunks and produce a complete block classIdx inventory.
    /// Returns a map: classIdx to (count, totalBytes, minSize, maxSize, sampleElemIds).
    /// Also returns record stats separately.
    /// </summary>
    internal static (Dictionary<uint, BlockClassInfo> blocks, int totalBlocks, long totalBlockBytes,
                    int totalRecords, long totalRecordBytes)
        BuildBlockMap(List<byte[]> chunks, HashSet<uint>? knownIds = null)
    {
        var map = new Dictionary<uint, BlockClassInfo>();
        int totalBlocks = 0, totalRecords = 0;
        long totalBlockBytes = 0, totalRecordBytes = 0;

        foreach (var chunk in chunks)
        {
            int pos = 0;
            while (pos + 16 <= chunk.Length)
            {
                uint eid = LittleEndianBytes.U32(chunk, pos);

                if (pos + 12 <= chunk.Length)
                {
                    uint rBodySize = LittleEndianBytes.U32(chunk, pos + 4);
                    ushort rMagic = LittleEndianBytes.U16(chunk, pos + 8);
                    if (TfBlockDeserializer.IsRecordMagic(rMagic)
                        && ElementIdEncoding.IsSupported(eid)
                        && rBodySize > 0 && rBodySize < 500_000
                        && pos + 12 + (int)rBodySize <= chunk.Length)
                    {
                        totalRecords++;
                        totalRecordBytes += rBodySize;
                        pos += 12 + (int)rBodySize;
                        continue;
                    }
                }

                // Block format: [elemId:4][hash:4][dataSize:4][classIdx:4][data: dataSize bytes]
                if (eid == 0) { pos += 4; continue; }
                uint dataSize = LittleEndianBytes.U32(chunk, pos + 8);
                if (dataSize == 0 || dataSize > 1_000_000) { pos++; continue; }
                if (pos + 16 + (int)dataSize > chunk.Length) { pos++; continue; }

                // Validate against ElemTable when available; otherwise use the exact public
                // model representability range instead of a project-size ceiling.
                if (knownIds != null ? !knownIds.Contains(eid)
                    : !ElementIdEncoding.IsSupported(eid)) { pos++; continue; }

                uint classIdx = BlockHeader.Narrow.ClassWord(chunk, pos);
                totalBlocks++;
                totalBlockBytes += dataSize;

                if (!map.TryGetValue(classIdx, out var info))
                    map[classIdx] = info = new BlockClassInfo { ClassIdx = classIdx };
                info.Count++;
                info.TotalBytes += dataSize;
                if (dataSize < info.MinSize) info.MinSize = (int)dataSize;
                if (dataSize > info.MaxSize) info.MaxSize = (int)dataSize;
                if (info.SampleElemIds.Count < 5 && ElementIdEncoding.IsSupported(eid))
                    info.SampleElemIds.Add(eid);

                // Sample first 64 bytes of data for pattern analysis
                if (info.SampleData == null)
                {
                    int sampleLen = Math.Min(64, (int)dataSize);
                    info.SampleData = new byte[sampleLen];
                    Array.Copy(chunk, pos + 16, info.SampleData, 0, sampleLen);
                }

                pos += 16 + (int)dataSize;
            }
        }
        return (map, totalBlocks, totalBlockBytes, totalRecords, totalRecordBytes);
    }
}

/// <summary>Statistics for a single block classIdx value.</summary>
internal class BlockClassInfo
{
    public uint ClassIdx { get; set; }
    public int Count { get; set; }
    public long TotalBytes { get; set; }
    public int MinSize { get; set; } = int.MaxValue;
    public int MaxSize { get; set; }
    public List<uint> SampleElemIds { get; set; } = new();
    public byte[]? SampleData { get; set; }

    public string ClassIdxHex => $"0x{ClassIdx:X8}";
    public double AvgSize => Count > 0 ? (double)TotalBytes / Count : 0;
}
