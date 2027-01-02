using System.Diagnostics.CodeAnalysis;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Internal;

internal class ParsingState : JsonReadFacts
{
    internal bool KeepExportProvenance { get; init; } = true;
    /// <summary>The read builds a scene: parameters that a rule for the exports replaces keep the stored value.</summary>
    internal bool SceneOnly { get; init; }
    /// <summary>The read captures the tables the scene lists (assembly descriptions, fill patterns, keys). Set for any scene output,
    /// including combined exports that are not scene-only, so the tables do not depend on the reader mode.</summary>
    internal bool ReadSceneTables { get; init; }
    internal Action<Model.Element>? ArchiveSceneParameters { get; init; }
    internal UserParameterCatalog? UserParameters { get; set; }
    internal Dictionary<uint, TfBlockDeserializer.RegionSketch> FilledRegionSketches { get; } = new();
    internal IReadOnlyDictionary<string, string?>? AssemblyDescriptions { get; set; }
    internal IReadOnlyDictionary<int, string?>? FillPatternCaptions { get; set; }
    internal IReadOnlyDictionary<int, string?>? KeyNames { get; set; }
    internal IReadOnlyDictionary<int, double>? MitredMullionAxes { get; set; }
    internal IReadOnlyDictionary<uint, IReadOnlyList<Parsing.StoredRebarValue>>? RebarStoredValues { get; set; }
    internal double? PipeFittingAnnotationSize { get; set; }
    internal double? DuctFittingAnnotationSize { get; set; }
    internal (double PaperSize, int Drop, int Rise)? ConduitRiseDropSymbol { get; set; }
    internal (double PaperSize, int Drop, int Rise)? CableTrayRiseDropSymbol { get; set; }
    public Dictionary<uint, OwnPartitionParts.WallParts>? OwnPartitionWallParts { get; set; }
    public Dictionary<uint, int> OwnWallSide0Ids { get; } = new();
    /// <summary>Face-history table of the first BaseWallGStep of the current own wall root (see
    /// <see cref="TfBlockDeserializer.SelectOwnWallBaseFaceHistories"/>).</summary>
    public Dictionary<uint, IReadOnlyList<TfBlockDeserializer.WallHistoryEntry>> OwnWallBaseFaces { get; } = new();
    /// <summary>Parameters of the trimmed location line of a straight own wall (see
    /// <see cref="TfBlockDeserializer.SelectOwnWallTrimmedRange"/>), on the line of its curve driver.</summary>
    public Dictionary<uint, (double Lo, double Hi)> OwnWallTrimmedRanges { get; } = new();
    public Dictionary<uint, (uint SourceFace, double[] Normal)> OwnWallSide0Normals { get; } = new();
    /// <summary>The <see cref="RvtReaderOptions.SeparateFacesWithDistinctOpenings"/> of the read this state belongs to; a value of the read, so
    /// reads with different options, even at the same time, do not affect each other.</summary>
    internal bool SeparateFacesWithDistinctOpenings { get; init; }

    /// <summary>The key layouts that the named fields of the stored records share (see <see cref="Parsing.NativeFieldMap{TValue}"/>).</summary>
    internal Parsing.NativeFieldLayouts NativeFieldLayouts { get; } = new();

    /// <summary>The placements of the instances of the read: instances that stand at the same place hold one
    /// <see cref="Model.PlacementMatrix"/> (a model places very many symbols and most of them repeat a few hundred turns).</summary>
    internal Model.PlacementMatrix.Pool Placements { get; private set; } = new();

    /// <summary>The directions of the straight curves of the read: curves that run the same way hold one
    /// <see cref="Model.DirectionVector"/>.</summary>
    internal Model.DirectionVector.Pool Directions { get; } = new();

    /// <summary>The small arrays of numbers of the read that are only read after they are made (the normals of the faces that only
    /// classify a solid): equal arrays are one.</summary>
    internal SharedArrays Vectors { get; } = new();

    /// <summary>Set with <see cref="RvtReaderOptions.ShareEqualVertices"/>: the equal vertices of a decoded block are one array.</summary>
    internal bool ShareEqualVertices { get; init; }

    /// <summary>Set with <see cref="RvtReaderOptions.FineCircularEdges"/>: the circular edges of the faces keep the points the file stores.</summary>
    internal bool FineCircularEdges { get; init; }

    /// <summary>Set for a family file: the patches of its curved faces keep their surfaces, to be shown round
    /// (<see cref="Meshes.ElementMeshOptions.SmoothFamilySurfaces"/>).</summary>
    internal bool KeepSurfaces { get; init; }

    /// <summary>Set for a family file read in the <see cref="JsonReadFacts.R22View"/> whose element ids all fit in 32 bits,
    /// whatever width it stores them in.</summary>
    internal bool RewrittenFamily { get; init; }

    /// <summary>Whether elements are built for the records outside the element table. A file read by its own class schema
    /// has the elements of its table only; a <see cref="RewrittenFamily"/> builds the rest too, apart from the elements it
    /// lists (<see cref="Model.RevitFileInfo.LoadedFamilyElements"/>).</summary>
    internal bool BuildsRecordsOutsideTheTable => WideSchema == null || RewrittenFamily;

    /// <summary>Set with <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: a decoded block remembers where its bytes lie until
    /// <see cref="UndrawnFaces"/> is chosen.</summary>
    internal bool KeepBlockSources { get; init; }

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>, once the blocks are decoded: the bytes of the blocks
    /// whose owner gives up its faces when it is built (ElementBuilder.ChooseUndrawnFaces).</summary>
    internal UndrawnFaceSource? UndrawnFaces { get; set; }

    internal sealed class UndrawnFaceSource
    {
        internal readonly Dictionary<uint, (byte[] Bytes, uint Size, GRepData Block)> Blocks = new();
        /// <summary>The owners that are never drawn (ElementBuilder.OwnersNeverDrawn), from the choice until the elements are
        /// built: such an element gives up the faces of the symbols it places also where they were clipped to its box.</summary>
        internal HashSet<uint>? NeverDrawn;
        /// <summary>The reader takes no measures at the other detail levels: a block may give up its faces itself.</summary>
        internal bool LeaveBlocks { get; init; }
        /// <summary>The geometry of the owners whose block gave up its faces as soon as it was chosen: built from the faces
        /// before they went, and left to demand itself. The build of the element takes it from here.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (RvtIO.Model.GeometryData Geometry, GRepData Block)> Prebuilt = new();
        /// <summary>The elements that gave up their faces, the faces they gave up, the times such faces were built again, the
        /// blocks that gave up their faces and the times such a block was decoded again.</summary>
        internal readonly System.Runtime.CompilerServices.StrongBox<int> Left = new(), Rebuilt = new(), BlocksLeft = new(), BlocksDecodedAgain = new();
        internal readonly System.Runtime.CompilerServices.StrongBox<long> LeftFaces = new();

        /// <summary>Set when the blocks of the owners that wait are about to be decoded: a large block of such an owner gives up
        /// its faces in the thread that decoded it (ElementBuilder.LeaveBlockAtDecode), so that the largest blocks of a model
        /// are not all held until the last one is decoded. The owners that wait are never drawn (the content of the documents
        /// of loaded families and the records outside the element table, which is exact), and a block of theirs is decoded
        /// only after the blocks that led to it are stored, so the placements that read it are mostly known.</summary>
        internal DecodeLeave? AtDecode;

        /// <param name="Collected">How many blocks the scan collected for each owner: a block that is the only one of its
        /// owner is the block the owner keeps.</param>
        /// <param name="MinFaces">A block of fewer faces waits for the choice made when all blocks are decoded.</param>
        /// <param name="BytesPerFace">See ElementBuilder.UndrawnBlockBytesPerFace.</param>
        internal sealed record DecodeLeave(Dictionary<uint, int> Collected, int MinFaces, int BytesPerFace);

        /// <summary>The blocks that gave up their faces in the thread that decoded them.</summary>
        internal readonly System.Runtime.CompilerServices.StrongBox<int> BlocksLeftAtDecode = new();
    }

    /// <summary>Set with <see cref="RvtReaderOptions.PlacedFacesOnDemand"/>: what the faces left to demand are built from again.</summary>
    internal PlacedFaceSource? PlacedFaces
    {
        get => _placedFaces;
        // The source reads from this state until the reader detaches it: faces read while the elements are built come from here.
        init { _placedFaces = value; if (value != null) value.State = this; }
    }
    private readonly PlacedFaceSource? _placedFaces;

    /// <summary>The geometry blocks of the elements whose placed faces are left to demand, and of the symbols they place, with the
    /// state the placement reads them from: first the state of the read, after the elements are built a state that holds these
    /// blocks alone, so that the rest of the read can be released. A block in the scratch of the read is held as its bytes, not
    /// decoded: the faces of next to none of these elements are read on the way to a scene.</summary>
    internal sealed class PlacedFaceSource
    {
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<uint, GRepBlockStore.Kept> Blocks = new();
        internal volatile ParsingState State = null!;
        /// <summary>The elements that gave up placed faces clipped to their box, and the times placed faces were built again.</summary>
        internal readonly System.Runtime.CompilerServices.StrongBox<int> LeftClipped = new(), Rebuilt = new();

        /// <summary>From here on the faces are built from a state that holds their blocks alone: <paramref name="read"/> is not held.</summary>
        internal void Detach(ParsingState read)
        {
            State = new ParsingState
            {
                SeparateFacesWithDistinctOpenings = read.SeparateFacesWithDistinctOpenings,
                GrepBlocks = GRepBlockStore.Kept.Hold(Blocks),
                FamilyInstanceTransforms = read.FamilyInstanceTransforms,
            };
            // the store above holds them
            Blocks.Clear();
        }
    }
    public HashSet<uint> OwnCurrentWallRoots { get; } = new();
    public Dictionary<uint, IReadOnlyDictionary<uint, uint>> OwnCurrentWallFaceGroups { get; } = new();
    /// <summary>Element-table membership. Values are zero: ElemRec has no type/class column.</summary>
    public FastMap<uint, uint> ElemTable { get; set; } = new();
    internal ElementIdMap? ElementIds { get; set; }

    /// <summary>Per-element workset ids from ElemTable offset-20 (workshared files only).</summary>
    public Dictionary<uint, uint> ElemWorksets { get; set; } = new();
    public FastMap<uint, ElementRecord> Records { get; set; } = new();

    /// <summary>Complete own UnitsElem roots, retaining family/document ownership and
    /// every format option. Duplicates or malformed roots clear the value. This is not
    /// Document.GetUnits: Global/Latest's owned UnitsTracking must choose the owner.</summary>
    public Dictionary<uint, (int BlockCount, TfBlockDeserializer.UnitsElemOptions? Options)>
        OwnUnitOptions { get; } = new();

    /// <summary>One instance of each format option that <see cref="OwnUnitOptions"/> holds: a model holds much the same options in
    /// the units element of every family it has loaded.</summary>
    internal Dictionary<TfBlockDeserializer.UnitFormatOption, TfBlockDeserializer.UnitFormatOption> SharedUnitFormatOptions { get; }
        = new(TfBlockDeserializer.SameUnitFormatOption.Instance);

    /// <summary>Positive owner reached through the CRC-checked Global/Latest root's
    /// named AppInfoManager and its unique owned UnitsTracking. Not a first UnitsElem.</summary>
    public uint? OwnDocumentUnitsElemId { get; set; }

    /// <summary>The units element the wide read recorded in <see cref="OwnUnitOptions"/> from the file's own block, until the
    /// continuous walk of the rewritten streams meets the Revit 2022 copy of that block (see RecordOwnUnitOptions); null otherwise.</summary>
    public uint? WideUnitsElemAwaitingCopy { get; set; }

    /// <summary>The unit id of the Length format option of a file with 64-bit ids (see ReadWideDocumentUnits); null when not read.</summary>
    public string? WideLengthUnit { get; set; }

    /// <summary>Why the wide reader found no Length unit; null when it found one or did not run.</summary>
    public string? WideLengthUnitIssue { get; set; }

    /// <summary>Verbatim persisted maps from the unique named-manager ESSchemaStorage.
    /// Not SDK defaults, parsed/evaluated schemas or a winning native unit table.</summary>
    public (TfBlockDeserializer.DocumentSchemaMap Units, TfBlockDeserializer.DocumentSchemaMap Parameters)?
        OwnDocumentSchemas { get; set; }

    /// <summary>SDK numeric components plus own unknown-full-key additions.
    /// SI factors only: not current options, internal-foot conversion, offsets or
    /// native DisplayUnitTypeInfo/legacy lookup. A rejected projection is null.</summary>
    public IReadOnlyDictionary<string, double>? OwnDocumentSiFactors { get; set; }

    /// <summary>Dimension/offset/universal internal-scale components only.
    /// Not display UnitInfo lookup or complete public conversion semantics.</summary>
    public IReadOnlyDictionary<string, UnitSchemaEvaluator.UnitCore>? OwnDocumentUnitCores { get; set; }

    /// <summary>Numeric normal/legacy display lookup and conversion.
    /// Separate from current format options, display strings and IFC unit assignment.</summary>
    public UnitSchemaEvaluator.UnitConversions? OwnDocumentUnitConversions { get; set; }

    /// <summary>Only the unique, complete document-owned partition root selected by
    /// Global/Latest. Computed so a later duplicate or rejected root revokes acceptance.</summary>
    public TfBlockDeserializer.UnitsElemOptions? OwnDocumentUnitOptions
        => OwnDocumentUnitsElemId is uint owner
            && OwnUnitOptions.TryGetValue(owner, out var validation) && validation.BlockCount == 1
            && validation.Options is { } options && options.OwnerId == owner
            && options.FamilyId == -1 && options.DocumentAccess == 1 ? options : null;

    /// <summary>The units element selected by Global/Latest for the length unit: as <see cref="OwnDocumentUnitOptions"/> but also for a
    /// family document, whose selected units element names its family (a project's is -1). The owner, uniqueness and
    /// document access checks are the same; <paramref name="issue"/> says which one failed.</summary>
    public TfBlockDeserializer.UnitsElemOptions? OwnDocumentLengthUnitOptions(out string? issue)
    {
        issue = null;
        if (OwnDocumentUnitsElemId is not uint owner) issue = "Global/Latest names no units element";
        else if (!OwnUnitOptions.TryGetValue(owner, out var proof) || proof.BlockCount == 0) issue = $"no decoded UnitsElem block for id {owner}";
        else if (proof.BlockCount != 1) issue = $"UnitsElem {owner} was found in {proof.BlockCount} blocks";
        else if (proof.Options is not { } options || options.OwnerId != owner) issue = $"the UnitsElem block {owner} is malformed";
        else if (options.DocumentAccess != 1) issue = $"the UnitsElem {owner} is not document accessible";
        else return options;
        return null;
    }

    /// <summary>The ids whose element header was read by the framing of the partition streams; the continuous walk leaves them alone.
    /// Empty once the walk is done.</summary>
    internal HashSet<uint> FramedHeaderOwners { get; } = [];

    /// <summary>ElementHeader.m_categroryId of the element records read by the framing or accepted by the continuous walk (see <see cref="ElementHeaderCategory"/>);
    /// a null value marks an id whose records disagree or whose header could not be read.</summary>
    public Dictionary<uint, int?> HeaderCategories { get; private set; } = new();

    // Categories proved by the current project's own framed header and a compatible root.
    internal Dictionary<uint, int?> CurrentFramedCategories { get; } = new();

    /// <summary>ElementHeader.m_designOptionId per element id (null: the records of the id disagree). An id of
    /// <see cref="HeaderCategories"/> that is not here has none (-1), as nearly every element has: read it with
    /// <see cref="HeaderDesignOption"/>.</summary>
    public Dictionary<uint, int?> HeaderDesignOptions { get; private set; } = new();

    /// <summary>The design option the header of the element names, -1 for none, null when no header was read or its records disagree.</summary>
    internal int? HeaderDesignOption(uint id) => HeaderDesignOptions.TryGetValue(id, out int? option) ? option
        : HeaderCategories.ContainsKey(id) ? -1 : null;

    internal void SetHeaderDesignOption(uint id, int? option)
    {
        if (option == -1) HeaderDesignOptions.Remove(id);
        else HeaderDesignOptions[id] = option;
    }

    /// <summary>The axis-aligned outline the ElementHeader of the element's records stores (see <see cref="Parsing.ElementHeaderCategory"/>):
    /// a verdict when the records agree it is there or agree there is none, null when they disagree or no record was read.</summary>
    public Dictionary<uint, Parsing.ElementHeaderBox?> HeaderBoundingBoxes { get; private set; } = new();

    /// <summary>Makes room in the header tables the walk fills for nearly every record. Left to grow by doubling, each would be
    /// up to half empty at the peak of the read. The root-populated tables grow on demand because the number of roots is not
    /// known before the walk.</summary>
    internal void ReserveWalkTables()
    {
        int records = Records.Count;
        HeaderCategories.EnsureCapacity(records);
        HeaderBoundingBoxes.EnsureCapacity(records);
    }

    internal void ReleaseSceneHeaderBoundingBoxes()
    {
        if (!KeepExportProvenance) HeaderBoundingBoxes = new();
    }

    public bool ReadSourceSceneGeometry { get; set; }
    internal bool CollectPrintGraphics { get; init; } = true;

    /// <summary>True when record routing removed the superseded copies of repeated elements from the partition chunks
    /// (<see cref="Parsing.RecordRouting"/>). The per-chunk block walk then no longer stops at a header-like byte run whose element
    /// is not in the ElemTable: with the old copies gone, the current copy of an element can be the first block behind such a run
    /// and the stop would hide it.</summary>
    public bool StaleCopiesRemoved { get; set; }

    /// <summary>Each partition stream read by its framing, or null where the framing does not hold (<see cref="Parsing.PartitionFraming.Framed"/>):
    /// its segments and the records of the project's own block, without the copies record routing marks as not current. In the
    /// <see cref="JsonReadFacts.R22View"/> the segments hold only the records of channels 102 and 103, with the owner of each record narrowed to its document-local key.</summary>
    public IReadOnlyList<Parsing.PartitionFraming.Framed?>? FramedPartitions { get; set; }

    /// <summary>For multi-partition files whose partition headers and increment table decode: maps each multi-partition
    /// element id to the partition number that holds its current copy (populated even when stale-copy pruning is disabled).</summary>
    public IReadOnlyDictionary<ulong, int>? IncrementRoutedPartitions { get; set; }

    /// <summary>For multi-partition files whose element table and document increment table decode: the partition each element
    /// row's last modification routes to. Unlike <see cref="IncrementRoutedPartitions"/>, this map is also filled when a
    /// partition stream cannot be framed and the record census is unavailable; it can prove a framed copy current, and
    /// leaves a framed copy whose partition it does not name unproven.</summary>
    public IReadOnlyDictionary<ulong, int>? TableRoutedPartitions { get; set; }

    /// <summary>How many of the first <see cref="Chunks"/> are the chunks of the partition streams (the chunks of Formats and Global follow).</summary>
    public int PartitionChunkCount { get; set; }
    /// <summary>Names and BIP strings were collected ahead of the chunk scans, from the project's own blocks
    /// (<see cref="Parsing.PartitionFraming.Tags.Unsigned"/>): the scans leave it alone.</summary>
    internal bool ProjectNamesAndBipStringsRead { get; set; }
    /// <summary>True when the streams of a file read by its own layout were let go once its element
    /// records were read, before the blocks were decoded (a read that releases its partitions).</summary>
    internal bool FileStreamsReleasedBeforeBlocks { get; set; }

    /// <summary>True for a file without its own class schema, or in the <see cref="JsonReadFacts.R22View"/>, whose every
    /// partition stream is read by its framing: the readers take the records of the project's own block (<see cref="FramedPartitions"/>)
    /// instead of scanning the partition chunks.</summary>
    internal bool ReadsFramedRecords => (WideSchema == null || R22View) && FramedPartitions is { Count: > 0 } framed && framed.All(f => f is { IdWidth: 4 });

    /// <summary>Elements whose references were found by scanning the record for identifier pairs, not by walking its parent lists.</summary>
    internal HashSet<uint> ScannedReferenceIds { get; } = new();

    /// <summary>Elements the file names no type for: a type identifier they have was picked among their references.</summary>
    internal HashSet<uint> PickedTypes { get; } = new();

    /// <summary>The bars of the reinforcement elements (Rebar, RebarInSystem) by element id, read by <see cref="Parsing.RebarReader"/>.</summary>
    public Dictionary<uint, Parsing.RebarBars> RebarBars { get; } = new();
    internal IReadOnlyDictionary<uint, Parsing.SceneReinforcement>? SceneReinforcement { get; set; }
    public IReadOnlyDictionary<uint, PlanWire>? PlanWires { get; set; }
    internal IReadOnlyDictionary<uint, ElectricalCircuit>? ElectricalCircuits { get; set; }
    internal HomeRunArrowSettings? HomeRunArrows { get; set; }
    public IReadOnlyDictionary<uint, IReadOnlyList<MatchlineSegment>>? Matchlines { get; set; }

    /// <summary>The beam systems (JoistSystem) by element id, read by <see cref="Parsing.RebarReader"/>.</summary>
    public Dictionary<uint, Parsing.JoistSystemData> JoistSystems { get; } = new();

    /// <summary>Schema name of the Element-derived root class per element id, filled only for <see cref="JsonReadFacts.WideSchema"/> files.</summary>
    public Dictionary<uint, string> NativeRootClassNames { get; } = new();
    /// <summary>The element is a RegenSplitterElem of a file read by its own schema: no release declares a name or a type for it.</summary>
    internal bool StoresNoName(uint eid) => ReadsOwnLayout && NativeRootClassNames.GetValueOrDefault(eid) == "RegenSplitterElem";

    /// <summary>Local worksharing username from BasicFileInfo ("Username: ..."); null when not
    /// workshared. Used for the per-category EDITED_BY rule.</summary>
    public string? LocalUsername { get; set; }
    public HashSet<uint> AllKnownIds { get; set; } = new();
    public Dictionary<uint, List<string>> ElemStrings { get; set; } = new();
    public Dictionary<uint, List<string>> ElemScanStrings { get; set; } = new();
    internal Dictionary<uint, string>? SceneFallbackNames { get; set; }
    internal Dictionary<uint, string>? SceneFallbackScanNames { get; set; }
    internal Dictionary<int, string>? SceneParameterNames { get; set; }
    public Dictionary<uint, List<double>> ElemDoubles { get; set; } = new();
    public Dictionary<uint, Dictionary<int, double>> ElemBipDoubles { get; set; } = new();
    public Dictionary<uint, Dictionary<uint, string>> ElemParamStrings { get; set; } = new();
    /// <summary>The distinct texts of <see cref="ElemParamStrings"/> while the blocks are scanned: millions of values of a large
    /// model repeat a few hundred texts.</summary>
    internal HashSet<string> ParamTexts { get; private set; } = new(StringComparer.Ordinal);

    // The value rows already hold their canonical strings. Only the scan still needs the lookup or its capacity.
    internal void ReleaseParamTexts()
    {
        if (ParamTexts.Count > 0) ParamTexts = new(StringComparer.Ordinal);
    }

    public Dictionary<uint, Dictionary<int, int>> ElemBipInts { get; set; } = new();
    internal ElementValueStore<int, double>? StoredBipDoubles { get; private set; }
    private ElementValueStore<int, int>? storedBipInts;
    private ElementValueStore<uint, string>? storedParamStrings;

    internal void ArchiveElementValues()
    {
        if (KeepExportProvenance || PartitionScratch is not { } scratch) return;
        StoredBipDoubles = new(scratch, ElemBipDoubles, static (w, v) => w.Write(v), static (w, v) => w.Write(v),
            static r => r.ReadInt32(), static r => r.ReadDouble());
        ElemBipDoubles = new();
        storedBipInts = new(scratch, ElemBipInts, static (w, v) => w.Write(v), static (w, v) => w.Write(v),
            static r => r.ReadInt32(), static r => r.ReadInt32());
        ElemBipInts = new();
        storedParamStrings = new(scratch, ElemParamStrings, static (w, v) => w.Write(v), NativeParameterStore.WriteString,
            static r => r.ReadUInt32(), NativeParameterStore.ReadString);
        ElemParamStrings = new();
    }

    internal bool TryReadBipDoubles(uint owner, [NotNullWhen(true)] out Dictionary<int, double>? values) =>
        StoredBipDoubles != null ? StoredBipDoubles.TryGetValue(owner, out values) : ElemBipDoubles.TryGetValue(owner, out values);

    internal bool TryReadBipInts(uint owner, [NotNullWhen(true)] out Dictionary<int, int>? values) =>
        storedBipInts != null ? storedBipInts.TryGetValue(owner, out values) : ElemBipInts.TryGetValue(owner, out values);

    internal bool TryReadParamStrings(uint owner, [NotNullWhen(true)] out Dictionary<uint, string>? values) =>
        storedParamStrings != null ? storedParamStrings.TryGetValue(owner, out values) : ElemParamStrings.TryGetValue(owner, out values);

    /// <summary>The ids of the records whose body holds the function of a basic wall type once, as the integer fallback -1,
    /// noted when <see cref="ReleaseRecordWalkTables"/> drops the records. Null while the records are kept.</summary>
    internal HashSet<uint>? WallFunctionBodyFallbacks { get; private set; }

    private double? releasedProjectBasePointElevation;

    /// <summary>The internal Z of the project base point as a source read of the geometry decoded it, where the table of the
    /// base points is not filled. Null when that read did not reach the point.</summary>
    internal double? SourceProjectBasePointElevation { get; set; }

    /// <summary>The decoded internal Z of the project base point, or null when it is unknown.</summary>
    internal double? ProjectBasePointElevation()
    {
        if (releasedProjectBasePointElevation is double elevation) return elevation;
        foreach (var (id, point) in BasePointCoordinates)
            if (Records.TryGetValue(id, out var record) && record.CategoryId == (int)BuiltIns.BuiltInCategory.OST_ProjectBasePoint)
                return point.Internal is { Length: >= 3 } at && double.IsFinite(at[2]) ? at[2] : null;
        return null;
    }

    /// <summary>Drops the tables of the record walk that the finalization does not read: the strings of the records, the
    /// records themselves, and the ids and routes the walk used to choose what to read. The names of the parameter definitions
    /// and the facts the finalization reads from the records are kept. Only for a read that keeps no state after it returns,
    /// once every element is built and when no second finalization follows. <paramref name="wallFunctionFallbacks"/>: the
    /// walls that the records which went before noted.</summary>
    internal void ReleaseRecordWalkTables(HashSet<uint>? wallFunctionFallbacks = null)
    {
        SceneParameterNames ??= Parsing.ElementBuilder.CollectParameterDefinitionNames(this);
        releasedProjectBasePointElevation = ProjectBasePointElevation();
        WallFunctionBodyFallbacks = Parsing.ElementBuilder.WallFunctionBodyFallbacks(this);
        if (wallFunctionFallbacks != null) WallFunctionBodyFallbacks.UnionWith(wallFunctionFallbacks);
        ElemStrings = new();
        ElemScanStrings = new();
        Records = new();
        // The elements hold their placements; the pool only finds equal ones while they are built.
        Placements = new();
        if (RecordsNotReferredTo != null) RecordsNotReferredTo = new();
        TableRoutedPartitions = null;
    }

    /// <summary>A scene asks a dimension only how many points it has: one object without coordinates per count. Null outside a scene read.</summary>
    internal Model.DimensionData?[]? SceneDimensions { get; init; }

    /// <summary>Drops, before the elements are built, the rows of the walk's tables that no later reader can use: these tables
    /// have a row for nearly every record. Only for a read that keeps no state after it returns.</summary>
    internal void ReleaseUnusedWalkRows()
    {
        // The later readers ask for the one root of one of these classes. A row that is not there gives the same answer.
        foreach (var (id, root) in ComputedSymbolTargetClasses)
            if (root is not { BlockCount: 1, ClassId: 361 or 1772 or 1794 or 1829 or 3524 }) ComputedSymbolTargetClasses.Remove(id);
        ComputedSymbolTargetClasses.TrimExcess();
        // Only the one named root of a type gives a name.
        foreach (var (id, type) in CorniceTypeNames)
            if (type.BlockCount != 1 || string.IsNullOrWhiteSpace(type.Name)) CorniceTypeNames.Remove(id);
        CorniceTypeNames.TrimExcess();
        // An instance has its placement in two records and in its geometry block: one array for all when the numbers are the same.
        foreach (var (id, placement) in FamilyInstanceTransforms)
        {
            if (ComputedFamilySymbols.TryGetValue(id, out var computed) && computed.Symbol?.Transform is { } transform
                && System.Runtime.InteropServices.MemoryMarshal.AsBytes(transform.AsSpan()).SequenceEqual(
                    System.Runtime.InteropServices.MemoryMarshal.AsBytes(placement.Trf.AsSpan())))
                placement.Trf = transform;
            GrepBlocks.ShareTransform(id, placement.Trf);
        }
        // KeepKnownScheduleRefs has asked the last question.
        AllKnownIds = new();
    }

    /// <summary>Clears the schedule references of the spaces that name no known id.</summary>
    internal void KeepKnownScheduleRefs()
    {
        int Known(int id) => id > 0 && AllKnownIds.Contains((uint)id) ? id : 0;
        foreach (uint space in HvacScheduleRefs.Keys)
        {
            var (power, occupancy, lighting) = HvacScheduleRefs[space];
            HvacScheduleRefs[space] = (Known(power), Known(occupancy), Known(lighting));
        }
    }

    internal void ReleaseElementBuildInputs()
    {
        SceneFallbackNames = null;
        SceneFallbackScanNames = null;
        HeaderCategories = new();
        HeaderDesignOptions = new();
        ElemBaseFields = new();
        StoredBipDoubles = null;
        storedBipInts = null;
        storedParamStrings = null;
        ElemBipDoubles = new();
        ElemBipInts = new();
        ElemParamStrings = new();
    }

    public Dictionary<uint, BaseElementFields> ElemBaseFields { get; set; } = new();
    public GRepBlockStore GrepBlocks { get; set; } = new();
    /// <summary>With <see cref="RvtReaderOptions.ProjectElementsOnly"/>: the ids that nothing kept refers to so far, of the
    /// records outside the element table and, once the walk has read the family ids, of <see cref="FamilyDocumentElements"/>.
    /// Their geometry blocks are not decoded and no element is built for them. Null when every record is read.</summary>
    public HashSet<uint>? RecordsNotReferredTo { get; set; }
    /// <summary>With <see cref="RvtReaderOptions.ProjectElementsOnly"/>: the elements of the element table that belong to the
    /// document of a loaded family, each with the id of that family: the family id of its own record (m_famId above zero).
    /// They are no elements of the project: like a record outside the table, one is read only when something kept, other
    /// than its family, refers to it. Null until the walk has read the family ids, and when every record is read.</summary>
    public FastMap<uint, int>? FamilyDocumentElements { get; set; }
    /// <summary>The geometry blocks the block scan collected in its two passes, when <see cref="RecordsNotReferredTo"/> is set.
    /// The scan decodes none of them: the walk decodes from here, in their order, the blocks of the owners that do not wait,
    /// and then those of an owner that is referred to after all.</summary>
    public List<Parsing.BlockParser.PendingGRep>[]? CollectedGReps { get; set; }
    /// <summary>The records outside the element table that were built although their geometry had not been decoded: an
    /// element refers to them only through a value that exists once elements are built.</summary>
    public int BuiltWithoutDecodedGeometry { get; set; }
    // Symbol-local faces are read-only to the placement pass. The cache is scoped to model building.
    internal System.Collections.Concurrent.ConcurrentDictionary<GRepData, Lazy<Model.GeometryData?>>? SymbolPlacementGeometry { get; set; }
    // The replay cache owns decoded scratch blocks weakly, so their local faces must not keep those blocks alive.
    internal Func<GRepData, Model.GeometryData?>? ScratchSymbolPlacementGeometry { get; set; }
    internal ElementBuilder.PlacementCornerCache? ScratchPlacementCorners { get; set; }
    internal Dictionary<uint, Model.Parameter.DefinitionData>? ReaderParameterDefinitions { get; set; }
    public Dictionary<uint, PlanFixtureGraphics> PlanFixtureGraphicsBySymbol { get; } = new();
    public Dictionary<int, IReadOnlyList<StyledModelLine>> AnalyticalMemberGraphics { get; } = new();
    public Dictionary<uint, DetailGraphics> DetailGraphicsByElement { get; } = new();
    internal Dictionary<uint, (int BlockCount, IReadOnlyList<PretaggedSymbol>? Symbols)> PretaggedSymbols { get; } = new();
    /// <summary>The graphics of legend components, by the record that holds them.</summary>
    internal Dictionary<uint, DetailGraphics> LegendHolderGraphics { get; } = new();

    /// <summary>Keeps the first detail graphics read for an element, except that a block of lines alone gives way to
    /// a later one with filled faces or a repetition. The first annotation symbol curves are kept beside them, with the
    /// filled faces of the same block; filled faces alone are kept until a block with curves comes.</summary>
    internal void AddDetailGraphics(uint elementId, DetailGraphics graphics)
    {
        if (!DetailGraphicsByElement.TryGetValue(elementId, out var kept))
        {
            DetailGraphicsByElement[elementId] = graphics;
            return;
        }
        var (lines, fills) = kept.SymbolLines != null ? (kept.SymbolLines, kept.SymbolFills)
            : graphics.SymbolLines != null ? (graphics.SymbolLines, graphics.SymbolFills)
            : (null, kept.SymbolFills ?? graphics.SymbolFills);
        if (kept is { Fills: null, Repetition: null }
            && (graphics.Fills != null || graphics.Repetition != null || kept.Lines == null && graphics.Lines != null))
            DetailGraphicsByElement[elementId] = graphics with { SymbolLines = lines, SymbolFills = fills };
        else if (!ReferenceEquals(lines, kept.SymbolLines) || !ReferenceEquals(fills, kept.SymbolFills))
            DetailGraphicsByElement[elementId] = kept with { SymbolLines = lines, SymbolFills = fills };
    }
    public Dictionary<int, IReadOnlyList<ImportedCadGraphic>> ImportedCadGraphics { get; } = new();
    internal Dictionary<uint, (int BlockCount, TfBlockDeserializer.OwnRailingQuantityInput? Input)> RailingQuantityInputs { get; } = new();

    public Dictionary<uint, (int BlockCount, GRepData? Body, string? Failure)> OwnWallPlanarBodies { get; } = new();

    /// <summary>FamilySymbol.m_complexCutGeoms decoded as an exact family-local BRep.
    /// Kept separate from the symbol's visible GRep because it is a void operand.</summary>
    public GRepBlockStore FamilyCutGreps { get; } = new();

    /// <summary>Drops the decoded geometry blocks once every element has its own geometry and the quantity pass has read
    /// them. A caller that reads this state after the read (the Compact JSON export, the command line tool) must not ask for it.</summary>
    internal void ReleaseDecodedGeometry()
    {
        // Emptied in place: a caller's loop variable may still point at a dictionary, and then a replaced one would stay alive.
        GrepBlocks.Clear();
        GrepBlocks.TrimExcess();
        OwnWallPlanarBodies.Clear();
        OwnWallPlanarBodies.TrimExcess();
        FamilyCutGreps.Clear();
        FamilyCutGreps.TrimExcess();
    }
    /// <summary>FamilySymbol InsertableObj cut profiles decoded from m_pCutLoops,
    /// m_cutDirs and m_cutIndices. These are distinct from m_complexCutGeoms.</summary>
    public Dictionary<uint, List<Model.FamilyCutLoopData>> FamilyCutLoops { get; } = new();
    public Dictionary<uint, (int BlockCount, TfBlockDeserializer.OwnFamilyCutSymbol? Symbol,
        List<Model.FamilyCutLoopData>? Loops)> OwnFamilyCutSymbols { get; } = new();
    public Dictionary<uint, (int BlockCount, bool? InPlace)> OwnFamilyInPlace { get; } = new();
    /// <summary>FUNCTION_PARAM of each FamilySymbol root read from its own FamilyParams prefix
    /// (<see cref="TfBlockDeserializer.ExtractFamilySymbolFunctionInput"/>). A repeated root block
    /// clears the value; a root without a decodable stored record has none.</summary>
    public Dictionary<uint, (int BlockCount, int? Function)> FamilySymbolFunctions { get; } = new();
    public Dictionary<uint, (int BlockCount, List<TfBlockDeserializer.OwnWallCutoutStep>? Steps,
        CurveDriverData? Axis, int? CrossSection)>
        OwnWallCutoutSteps { get; } = new();
    public Dictionary<uint, (int[] Instances, CurveDriverData Axis, int CrossSection)> OwnSourceWallPrimaryCuts { get; } = new();
    public Dictionary<uint, double> OwnSourceBasicWallWidths { get; } = new();
    /// <summary>Wall types whose width in <see cref="OwnSourceBasicWallWidths"/> spans a grid with wall sweeps.</summary>
    public HashSet<uint> OwnSourceSweptBasicWallTypes { get; } = new();
    public Dictionary<uint, string> OwnSourceIfcSymbolNames { get; } = new();
    /// <summary>Profile helper cell of each own wall root (<see cref="TfBlockDeserializer.ExtractOwnWallHelperInput"/>);
    /// a repeated root block clears the value.</summary>
    public Dictionary<uint, (int BlockCount, TfBlockDeserializer.OwnWallHelperInput? Input)> OwnWallHelpers { get; } = new();
    /// <summary>Number of InsertableObj.m_pCutLoops entries of each FamilySymbol root,
    /// whether or not the loops themselves decode.</summary>
    public Dictionary<uint, int> FamilySymbolCutLoopCounts { get; } = new();
    /// <summary>Exact host-to-cutter topology decoded from GeomStepList cut-out phases and
    /// WallCutoutGStepBase.m_instId.</summary>
    public Dictionary<uint, List<uint>> HostCuttingElementIds { get; } = new();
    /// <summary>Host-to-host pair steps (PairBaseGStep.m_otherId) of the same cut-out phases, in
    /// queue order; present only for hosts whose every tracked step decoded.</summary>
    public Dictionary<uint, List<(ushort ClassId, int ElementId, bool Cutout)>> HostCutOutSteps { get; } = new();

    /// <summary>Hosts whose <see cref="HostCutOutSteps"/> come from the history-layout search of
    /// <c>ExtractCutOutStepsWithLayoutSearch</c>: used only when every step names an element the host references.</summary>
    public HashSet<uint> HostCutOutStepsFromLayoutSearch { get; } = new();
    public HashSet<uint> BlockOnlyIds { get; set; } = new();
    public Dictionary<uint, (string ForgeId, string? DisplayName)> ForgeParamDefs { get; set; } = new();
    public IReadOnlyList<byte[]> Chunks { get; set; } = [];
    public IReadOnlyList<byte[]> RecordChunks { get; set; } = [];
    public IReadOnlyList<byte[]> NonRecordChunks { get; set; } = [];
    internal Dictionary<PartitionChunks.Chunk, List<(int Start, int End)>>? LegacyRecordRanges { get; set; }
    internal PartitionChunks.Backing? PartitionScratch => (Chunks as PartitionChunks)?.Store;
    public Dictionary<uint, double> WallTypeWidths { get; set; } = new();

    /// <summary>The wall types whose entry in <see cref="WallTypeWidths"/> a wall of the type gave (twice its key reference offset).</summary>
    public HashSet<uint> WallTypeWidthsFromWalls { get; } = new();

    /// <summary>The wall types whose vertical region grid has a boundary left of the origin: the extent of the grid from the origin.
    /// <see cref="BasicWallTypeThicknessFeet"/> holds the extent of the whole grid.</summary>
    internal Dictionary<uint, double> WallTypeLayerGridWidthFeet { get; } = new();

    /// <summary>The extent of the whole vertical region grid of a wall type whose grid has wall sweeps. Its boundaries can be those of the
    /// sweeps, so it is no thickness of the type.</summary>
    internal Dictionary<uint, double> WallTypeSweptGridWidthFeet { get; } = new();

    /// <summary>Wall function enum extracted from classIdx=0x00012100 blocks at offset 0x18.
    /// Values: 0=Interior, 1=Exterior, 2=Foundation, 3=Retaining, 4=Soffit, 5=CoreShaft.</summary>
    public Dictionary<uint, int> WallTypeFunctions { get; set; } = new();

    /// <summary>Exact WallType.m_function values decoded only from class 2559
    /// (NewCurtainWallType) root blocks. Kept separate from compound-structure wall
    /// functions so consumers can require this precise type-side provenance. Every WallType
    /// subclass root counts; duplicate or malformed roots permanently clear Function.</summary>
    public Dictionary<uint, (int BlockCount, int? Function)> NewCurtainWallTypeFunctions { get; } = new();

    /// <summary>Own SymbolInfo names. Acceptance also requires one and only one native
    /// WallType-subclass root in NewCurtainWallTypeFunctions.</summary>
    public Dictionary<uint, string> NewCurtainWallTypeNames { get; } = new();

    /// <summary>Own BasicWallType SymbolInfo names; require unique BasicWallTypeFunctions source.</summary>
    public Dictionary<uint, string> BasicWallTypeNames { get; } = new();

    /// <summary>Member element ids of each group instance, read from its own root block.</summary>
    public Dictionary<uint, int[]> GroupMembers { get; } = new();

    /// <summary>Own WallSweep.m_typeId; every HostObject root counts against uniqueness.</summary>
    public Dictionary<uint, (int BlockCount, int? TypeId)> WallSweepTypeIds { get; } = new();

    /// <summary>Own CorniceAttr SymbolInfo name; every Symbol root counts against uniqueness.</summary>
    public Dictionary<uint, (int BlockCount, string? Name)> CorniceTypeNames { get; } = new();

    /// <summary>Own FamilyInstance symbol link; every FamilyInstance subclass root counts.</summary>
    public Dictionary<uint, (int BlockCount, int? TypeId)> FamilyInstanceSymbolIds { get; } = new();
    /// <summary>Own Instance.m_pInstanceInfo -> InstInfoBase.m_symbolId. All
    /// FamilyInstance subclass roots count, including rejected/duplicate roots.</summary>
    public Dictionary<uint, (int BlockCount, TfBlockDeserializer.ComputedFamilySymbol? Symbol)>
        ComputedFamilySymbols { get; } = new();
    /// <summary>The panel ids of the curtain grids (CurtainGrid.m_panelIds, in stored order) of a wall's own root; every wall
    /// root counts, a wall without a curtain grid or with an undecodable root records no ids.</summary>
    public Dictionary<uint, (int BlockCount, int[]? PanelIds)> CurtainPanelOrders { get; } = new();
    /// <summary>Semantic Element kind/owner prefix, independent of display names
    /// and later subtype fields. Every Element root counts against target uniqueness.</summary>
    public Dictionary<uint, (int BlockCount, ushort? ClassId)> ComputedSymbolTargetClasses { get; } = new();

    /// <summary>Own roof/railing attribute links; all HostObject/BaseRailing roots count.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, int? TypeId)> RoofOrRailingTypeIds { get; } = new();

    /// <summary>Own StairsRunType/StairsLandingType/StairsSupportType SymbolInfo names. SystemTypeRoots
    /// separately counts every Symbol root, including unsupported/conflicting classes.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, string? Name)> StairComponentTypeNames { get; } = new();

    /// <summary>Own circular AbsDuctType SymbolInfo names. SystemTypeRoots separately
    /// counts every Symbol root, including unsupported/conflicting classes.</summary>
    public Dictionary<uint, (int BlockCount, string? Name)> DuctTypeNames { get; } = new();

    /// <summary>Own SymbolInfo names of pipe, flex pipe, pipe insulation and cable tray types (ClassId is the type
    /// root class). SystemTypeRoots separately counts every Symbol root.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, string? Name)> MepTypeNames { get; } = new();

    /// <summary>Own wall/floor/ceiling type link. All HostObj roots count, including
    /// unreadable/unsupported roots; duplicates cannot repair an earlier failure.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, int? TypeId)> SystemOccurrenceTypeIds { get; } = new();

    // Owners whose type came from the unique root read by the file schema.
    internal HashSet<uint> SchemaSystemOccurrenceOwners { get; } = new();

    /// <summary>Own MaterialElem-root Material.m_name source: every root counts; an
    /// unreadable root records null. Duplicates clear the name.</summary>
    public Dictionary<uint, (int BlockCount, string? Name)> MaterialNames { get; } = new();

    /// <summary>Material element id -> the cut and surface fill pattern ids of its Material record (-1 when the
    /// material has no pattern of that kind), for the blocks that decoded exactly once.</summary>
    public Dictionary<uint, (int BlockCount, int CutPatternId, int SurfacePatternId, int? SurfacePatternColor, int? CutPatternColor)> MaterialPatterns { get; } = new();

    public (double BaseFeet, int MaterialId)? SiteCutGraphics { get; set; }
    public int SiteCutGraphicsCount { get; set; }
    public (int Method, int Units)? PropertyBearingFormat { get; set; }
    public int PropertyBearingFormatCount { get; set; }

    /// <summary>GStyleElem (class 2050) -> GStyle.m_materialElemId and the style's category; MaterialId is null when the
    /// block did not decode. A repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, int? MaterialId, int CategoryId)> GraphicsStyles { get; } = new();

    /// <summary>GStyleElem (class 2050) -> the full Object Styles row: category, owner (-1 is the document's own
    /// style for the category), projection/cut type, pen number, color (0xBBGGRR), line pattern id. Null when the
    /// block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, int? CategoryId, int? OwnerId, int? GStyleType, int? PenNumber, int? Color, int? LinePatternId)> GraphicsStylePens { get; } = new();

    /// <summary>PenWidthTableElem (class 2948) -> the Line Weights table: model rows by inverted scale (each 16 pen
    /// widths, feet) and the annotation (draft) pens. Null when the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, Dictionary<int, double[]>? ModelRows, double[]? DraftPens)> PenWidthTables { get; } = new();

    /// <summary>LinePatternElem (class 2325) -> the line pattern: name and segments (data in feet, type 0 dash /
    /// 1 space / 2 dot). Null when the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, string? Name, List<(double Data, int Type)>? Segs)> LinePatterns { get; } = new();

    /// <summary>Fill pattern element id -> its name and line families (angle, origin, shift/offset, dash list),
    /// for the blocks that decoded exactly once.</summary>
    public Dictionary<uint, (int BlockCount, string? Name, List<Parsing.TfBlockDeserializer.PatternGrid>? Grids)> FillPatterns { get; } = new();

    /// <summary>Plan view id -> its view range (five offsets in feet relative to the five level ids), for the
    /// views whose PlanViewRange2 block decoded exactly once.</summary>
    public Dictionary<uint, (int BlockCount, double[]? Offsets, int[]? LevelIds)> PlanViewRanges { get; } = new();

    /// <summary>FamilySymbol (class 1829) of a title block -> its GLine linework in symbol feet. Null when the block
    /// did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, List<Parsing.TfBlockDeserializer.TitleBlockLine>? Lines)> TitleBlockLines { get; } = new();

    /// <summary>FamilySymbol (class 1829) of a title block -> its fixed texts (TextNoteData + RtfData) in symbol
    /// feet. Null when the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, List<Parsing.TfBlockDeserializer.TitleBlockText>? Texts)> TitleBlockTexts { get; } = new();

    /// <summary>FamilySymbol (class 1829) of a title block -> its labels (TagNoteData) in symbol feet. Null when
    /// the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, List<Parsing.TfBlockDeserializer.TitleBlockLabel>? Labels)> TitleBlockLabels { get; } = new();

    /// <summary>ScheduleInstance (class 3532) -> the DBViewSchedule it shows and its top-left origin in sheet feet.
    /// Null when the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.ScheduleInstancePlacement? Placement)> ScheduleInstances { get; } = new();

    /// <summary>DBViewSchedule (class 1012) -> its table definition: visible columns, category and show flags.
    /// Null when the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.ScheduleTableDef? Table)> ScheduleTables { get; } = new();

    /// <summary>Sheet element id (class 995 block) -> the revision ids explicitly present on it. Null when the
    /// block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, List<int>? RevisionIds)> SheetRevisions { get; } = new();

    /// <summary>Section annotation element id (class 3545 block) -> its parent view and coarsest scale. Null when
    /// the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.SectionViewdata? Viewdata)> SectionViews { get; } = new();

    /// <summary>CategoryElem (class 632) -> Category.m_name; every root counts, an unreadable root records null and a
    /// repeated block clears the name.</summary>
    public Dictionary<uint, (int BlockCount, string? Name)> CategoryNames { get; } = new();

    /// <summary>Own wall-root (SWall/ArcWall) top-attachment source: every root counts;
    /// an unreadable root records null. Duplicates clear the value.</summary>
    public Dictionary<uint, (int BlockCount, bool? JoinedToTop, int[]? Targets, bool? JoinedToBase)> WallJoinedToTop { get; } = new();

    /// <summary>Control joins of each wall's own driver
    /// (<see cref="Parsing.TfBlockDeserializer.ExtractWallEndJoins"/>); null when the block is
    /// not read exactly, and a second block for the same id clears the value.</summary>
    public Dictionary<uint, (int BlockCount, List<Parsing.TfBlockDeserializer.WallEndJoin>? Joins)> WallEndJoins { get; } = new();

    /// <summary>Diagnostics: why wall blocks yielded no end joins, by reason.</summary>
    public Dictionary<string, int> WallEndJoinFailures { get; } = new();

    /// <summary>Own class-512 root source; duplicates and malformed roots clear Function.</summary>
    public Dictionary<uint, (int BlockCount, int? Function)> BasicWallTypeFunctions { get; } = new();

    /// <summary>Own complete StackedWallType roots. Acceptance also requires exactly one
    /// WallType-subclass root in BasicWallTypeFunctions, including malformed duplicates.</summary>
    public HashSet<uint> StackedWallTypeOwners { get; } = new();

    /// <summary>Own FamilyInstance root counts and direct curtain membership. Duplicate
    /// or malformed roots clear membership permanently for this parse.</summary>
    public Dictionary<uint, (int BlockCount, TfBlockDeserializer.CurtainFamilyHost? Host)>
        CurtainFamilyHostSource { get; } = new();

    /// <summary>CompoundStructure layers extracted from 0xFFFF0200/0xFFFF1026 blocks.
    /// Per layer: thickness (ft), material function, material element ID.</summary>
    public Dictionary<uint, List<CompoundLayer>> CompoundLayers { get; set; } = new();

    // Named m_variableLayerIdx from the roof or floor type's unambiguous compound structure.
    public Dictionary<uint, int> HostTypeVariableLayerIndices { get; } = new();
    public Dictionary<uint, (int Exterior, int Interior)> HostTypeShellLayers { get; } = new();

    // Named fields of a host type and its compound structure (coarse-scale fill, wrapping, analytical properties).
    public Dictionary<uint, HostTypeFields> HostTypeFields { get; } = new();
    // Independent of the fill metadata; a validated empty structure still has a Scene thickness.
    internal Dictionary<uint, double?> SceneCeilingTypeThicknessFeet { get; } = new();

    /// <summary>Exact name source from an element's own 0xFFFF0200 block.
    /// The continuous stream walk records every such block so consumers can require a
    /// unique owner block instead of losing provenance in the aggregate ElemStrings bag.</summary>
    public Dictionary<uint, (int BlockCount, string? TerminalName)>
        CompoundStructureTypeNameSource { get; set; } = new();

    /// <summary>Exact name source from an element's own 0xFFFF077B Floor type block.
    /// Kept separate because its validated name is valid only for existing slab-opening
    /// Reference attachments, not for the main floor product name.</summary>
    public Dictionary<uint, (int BlockCount, string? TerminalName)>
        FloorTypeNameSource { get; set; } = new();

    /// <summary>Exact name source from an element's own 0xFFFF0286 Ceiling type block.</summary>
    public Dictionary<uint, (int BlockCount, string? TerminalName)>
        CeilingTypeNameSource { get; set; } = new();

    /// <summary>Exact named layer records from an element's own unique
    /// 0xFFFF0286 CompoundCeilingType block. A malformed or duplicate owner block
    /// retains its count but clears Layers, so later consumers can fail closed.</summary>
    public Dictionary<uint, (int BlockCount, RawCompoundStructureLayer[]? Layers)>
        CeilingCompoundStructureLayerSource { get; set; } = new();

    /// <summary>Own bounded class-646 CEILING_THICKNESS getter result in internal feet.
    /// HostTypeCompoundStructures and SystemTypeRoots retain all ambiguity counts.</summary>
    public Dictionary<uint, double?> CompoundCeilingTypeThicknessFeet { get; } = new();

    internal Dictionary<uint, double?> BasicWallTypeThicknessFeet { get; } = new();

    /// <summary>CurveDriver location data extracted from 0xFFFF blocks (wall location curves).
    /// Multiple candidates may be stored per wall - ElementBuilder picks the best one.</summary>
    public Dictionary<uint, List<CurveDriverData>> CurveDriverCandidates { get; set; } = new();

    /// <summary>Drive curves read from the exact root block of a wall that has one record in the partition streams
    /// (<see cref="Parsing.BlockParser.ExtractCurveDriverFromBlock"/> over the block the schema walk found). Used only where record routing
    /// removed superseded copies (<see cref="StaleCopiesRemoved"/>) and the per-chunk block scan found no candidate: the scan
    /// reached the old copy of such a wall, which routing removed, and may miss the current one.</summary>
    internal Dictionary<uint, List<CurveDriverData>> ExactCurveDrivers { get; } = new();

    // Exact owned driver fallback where the legacy block scan found no location candidate.
    internal Dictionary<uint, CurveDriverData> OwnWallLocationLines { get; } = new();

    /// <summary>FamilyInstance transforms extracted from 0x0702 blocks (Trf at offset 344).</summary>
    public Dictionary<uint, FamilyInstanceData> FamilyInstanceTransforms { get; set; } = new();

    /// <summary>Base-point coordinates keyed by element id. The survey point carries
    /// both its project-internal position and its transformed shared-coordinate position.</summary>
    public Dictionary<uint, (double[] Internal, double[] Shared)> BasePointCoordinates { get; } = new();

    /// <summary>The volume at the Medium detail level of the framing members and columns that have their own geometry there,
    /// null where unknown, and whether that geometry is a placed symbol.</summary>
    public Dictionary<int, (double? Volume, bool PlacedSymbol)> MediumMemberVolumes { get; } = new();

    /// <summary>Project locations (GeoLocation, class 2070) by element id: row-major Trf matrix,
    /// Trf origin (feet) and the id of the GeoSite symbol. A later block of an element replaces an earlier one.</summary>
    internal Dictionary<uint, (double[] Rotation, double[] Origin, int SymbolId)> GeoLocations { get; } = new();

    /// <summary>GeoSite (class 2071) latitude and longitude in radians by element id; the last block wins.</summary>
    internal Dictionary<uint, (double Latitude, double Longitude)> GeoSites { get; } = new();
    internal Dictionary<uint, double> GeoSiteTimeZones { get; } = new();

    /// <summary>GeoSite (class 2071) m_placeName by element id; the last block wins.</summary>
    internal Dictionary<uint, string> GeoSitePlaceNames { get; } = new();

    /// <summary>ActiveGeoLocationTrackingElement (class 131) id -> id of the active GeoLocation; the last block wins.</summary>
    internal Dictionary<uint, uint> ActiveGeoLocations { get; } = new();

    /// <summary>Dimension / constraint geometry decoded from 0x091F blocks.
    /// Key = element ID; Value = ordered reference points + measured segment lengths.</summary>
    public Dictionary<uint, Model.DimensionData> Dimensions { get; set; } = new();

    /// <summary>Sketch-line curves (Line/Arc) decoded from 0x0346 blocks (OST_SketchLines).
    /// Key = element ID; Value = the curve as a LocationCurve (start/end or center/radius).</summary>
    public Dictionary<uint, Model.LocationCurve> SketchCurves { get; set; } = new();
    /// <summary>The elements <see cref="Parsing.ElementBuilder.DropCurvesOfOtherClasses"/> took out of <see cref="SketchCurves"/>.</summary>
    public HashSet<int> DroppedSketchCurves { get; } = [];

    /// <summary>Authored datum geometry from Grid (0x083C) / DatumPlane (0x041C):
    /// the serialized datum text, free end, bubble end and cut vector. The element-level
    /// name remains authoritative for the grid mark because datum text may name its head type.</summary>
    public Dictionary<uint, GridDatumData> GridDatums { get; } = new();
    public Dictionary<uint, Model.GridPlaneData> LevelPlanes { get; } = new();
    public Dictionary<uint, AreaSketchPlane> AreaReinforcementPlanes { get; } = new();
    public Dictionary<uint, bool> WireframePlans { get; } = new();
    public Dictionary<uint, ViewModelDisplay> ThreeDimensionalDisplay { get; } = new();
    public IReadOnlyDictionary<uint, ViewModelDisplay>? SectionDisplays { get; set; }
    public IReadOnlySet<int>? ViewsWithoutAnalyticalModels { get; set; }

    public IReadOnlySet<int>? ConnectedMembers { get; set; }
    public IReadOnlyDictionary<int, GraphicalColumnSchedule>? GraphicalColumnSchedules { get; set; }
    public IReadOnlyDictionary<int, GraphicalColumnPlacement>? GraphicalColumnPlacements { get; set; }
    public (List<Model.GridAxis> Paths, HashSet<int> Members)? GridAxes { get; set; }

    /// <summary>The straight grids a source-schema read found, which gets no datum from the byte walk.</summary>
    public IReadOnlyDictionary<int, (string Name, double[] Start, double[] End)>? SourceGridLines { get; set; }

    /// <summary>Datum plane of a Level block (class 2299): envelope, origin and X / Y vectors (feet).
    /// Null when the block did not decode; a repeated block clears it.</summary>
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.LevelDatum? Datum)> LevelDatums { get; } = new();

    public Dictionary<int, (int BlockCount, Parsing.TfBlockDeserializer.ViewDatumExtents Extents)> DatumExtents { get; } = new();
    public Dictionary<int, (int BlockCount, IReadOnlyDictionary<int, (double Head, double Tail)> Ends)> SectionViewEnds { get; } = new();
    public Dictionary<int, Parsing.TfBlockDeserializer.DatumHead?> DatumHeads { get; } = new();

    /// <summary>GridAttributes block (class 2109) -> the center-segment category id whose projection
    /// graphics style inks the grid's center line. Null when the block did not decode; a repeated
    /// block clears it.</summary>
    public Dictionary<uint, (int BlockCount, int? CategoryId)> GridCenterCategories { get; } = new();

    /// <summary>Line-style element id for 0x0346 curves whose GStyleElemId was a real id
    /// (not -1): these are detail/model lines, keyed by owner eid.</summary>
    public Dictionary<uint, int> DetailCurveStyles { get; set; } = new();

    /// <summary>All eids that own a 0x0346 curve block (detail arcs store geometry in a
    /// sub-structure the GInfoBlob scan can't decode, so DetailCurveStyles misses them).</summary>
    public HashSet<uint> CurveBlockOwners { get; set; } = new();

    /// <summary>eids owning a 0x0884 analytical Hub-node block -> OST_AnalyticalNodes.</summary>
    public HashSet<uint> AnalyticalNodeOwners { get; set; } = new();

    /// <summary>Curve line style + length from the full CurveElem schema walk (handles
    /// detail arcs the GInfoBlob pattern scan can't reach).</summary>
    public Dictionary<uint, (int GStyle, double Length, (double X, double Y, double Radius)? Circle, Model.LocationCurve? Arc)> CurveGeometry { get; set; } = new();
    internal Dictionary<uint, double>? SourceCurveLengths { get; set; }

    /// <summary>Elements whose NativeParams came from a block of their own ElemTable class (the element root).</summary>
    public HashSet<uint> NativeParamsFromRootClass { get; } = new();

    /// <summary>RoomElem ROOM_NAME from an owned root and complete native stores.
    /// Duplicate or malformed owner blocks permanently clear the retained name.</summary>
    public Dictionary<uint, (int BlockCount, string? Name)> RoomNameSource { get; } = new();

    public Dictionary<uint, int> ExactRoomPhaseIds { get; } = new();
    public Dictionary<uint, bool> ExactRoomLocationless { get; } = new();
    /// <summary>RoomElem.m_cachedCircuitId of rooms with a single valid owner block.</summary>
    public Dictionary<uint, int> ExactRoomCircuitIds { get; } = new();
    /// <summary>The topology of each LevelRoomPlan (class 2306); duplicate or malformed owner blocks clear the plan.</summary>
    public Dictionary<uint, (int BlockCount, TfBlockDeserializer.RoomPlanTopology? Plan)> RoomPlanSource { get; } = new();
    public (int BlockCount, int[]? PhaseIds) ProjectPhaseOrderSource { get; set; }

    // Separate from physical GrepBlocks: suppressed RoomElem boundary caches are
    // spatial geometry, never drawable product geometry. Count every targeted block.
    public Dictionary<uint, (int BlockCount, GRepData? Boundary)> SpaceBoundarySource { get; } = new();

    /// <summary>The same cache read literally (GRepParserV2.ParseLiteralPlanarSpaceBoundary), for an owner with a single block that reads that way.</summary>
    public Dictionary<uint, GRepData> SpaceLiteralBoundaries { get; } = new();

    /// <summary>Exact class-3681 StairsElement root source. Every low-16 class match is
    /// counted; malformed or duplicate owner blocks retain their count and clear Root so
    /// downstream consumers cannot select a block by stream order.</summary>
    public Dictionary<uint, ExactTfRootSource> StairElementRootSource { get; } = new();

    /// <summary>Exact class-3742 StairsType root source used only to validate the named
    /// StairsElement.m_typeId relationship. It never rewrites the public type graph.</summary>
    public Dictionary<uint, ExactTfRootSource> StairTypeRootSource { get; } = new();

    public Dictionary<uint, int>? ElemRecOwningElementIds { get; set; }
    public Dictionary<uint, StairComponentSource.MembershipRoot> StairMembershipRoots { get; } = new();
    /// <summary>Set when a partition could not be counted for stair roots, so a competing root may be missing and
    /// the stairs keep no copies on their levels.</summary>
    internal bool StairRootCountIncomplete { get; set; }
    /// <summary>Owners with a root of an unknown class, such as one a failed Revit 2022 rewrite leaves. Such a root is not
    /// counted and may compete with the root of a stair or of one of its parts, so the copies of that stair are withheld.</summary>
    internal HashSet<uint> UncountedRootOwners { get; } = [];
    public Dictionary<uint, StairComponentSource.ElementClassRoot> OwnedElementClassRoots { get; } = new();
    /// <summary>Stair membership roots and class roots the source-schema walk seeded, and the partition of the one root it read
    /// of each of those elements (null in a stream read without framing). The later framed walk counts that frame once; any other
    /// root of the element counts beside it.</summary>
    internal HashSet<uint> SourceSchemaStairMembershipOwners { get; } = [];
    internal Dictionary<uint, int?> SourceSchemaClassRootPartitions { get; } = [];

    /// <summary>Root counts taken only from framed records in the project's own block.
    /// Unlike <see cref="OwnedElementClassRoots"/>, this table does not contain seeds from the native schema index.</summary>
    public Dictionary<uint, StairComponentSource.ElementClassRoot> WalkedElementClassRoots { get; } = new();

    /// <summary>The framed root count when available, otherwise the native schema seed.</summary>
    internal StairComponentSource.ElementClassRoot? StairClassRoot(uint id) =>
        WalkedElementClassRoots.TryGetValue(id, out var walked) ? walked
        : OwnedElementClassRoots.TryGetValue(id, out var seeded) ? seeded : (StairComponentSource.ElementClassRoot?)null;
    internal bool IsParameterElement(uint id) => OwnedElementClassRoots.TryGetValue(id, out var root)
        && root.BlockCount == 1 && root.ClassId is ushort cls && TfBlockDeserializer.IsSubclassOf(cls, 2870);
    public Dictionary<uint, (int BlockCount, int? StairId)> RailingStairHostRoots { get; } = new();
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.StairRunInput? Input)> StairRunInputRoots { get; } = new();
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.StairLandingInput? Input)> StairLandingInputRoots { get; } = new();
    public Dictionary<uint, (int Count, TfBlockDeserializer.LegacyStairRoot? Root)> LegacyStairRoots { get; } = new();
    public Dictionary<uint, (int Count, TfBlockDeserializer.LegacyStairSymbol? Symbol)> LegacyStairSymbols { get; } = new();
    public Dictionary<uint, (int BlockCount, Parsing.TfBlockDeserializer.StairNameParameters? Input)> StairNameParameterRoots { get; } = new();
    public Dictionary<uint, (int BlockCount, string? Name)> StairNamingDefinitionRoots { get; } = new();

    /// <summary>Material shading appearance decoded from 0x09B6 blocks (OST_Materials).
    /// Key = material element ID; Value = (Name, Revit 0x00BBGGRR Color.IntegerValue,
    /// Shininess, Transparency, Smoothness).</summary>
    public Dictionary<uint, MaterialAppearance> MaterialAppearances { get; set; } = new();

    /// <summary>Transparency and smoothness (integer percent) of the materials whose 0x09B6 block holds them but no
    /// shading entry (the colour of those comes from the holder vote). Key = material element ID.</summary>
    public Dictionary<uint, (int Transparency, int Smoothness)> MaterialFinishes { get; } = new();

    /// <summary>The colour (Revit 0x00BBGGRR) of the appearance asset of a material, read from the main colour property of its
    /// schema in the 0x09B6 block. Key = material element ID. A material whose asset colour is a texture has no entry.</summary>
    public Dictionary<uint, int> MaterialAssetColors { get; } = new();

    /// <summary>HVAC space-type load parameters decoded from 0x085A blocks (HVACLoadSpaceType).
    /// Key = space-type element ID; Value = (BIP id -> value) for the ~14 heat-gain / load /
    /// air / set-point doubles stored at fixed offsets.</summary>
    public Dictionary<uint, Dictionary<int, double>> HvacSpaceTypeParams { get; set; } = new();

    /// <summary>BIP-keyed strings found in elements' own blocks: signature
    /// [bipId:i32 (negative BIP)][len:u32][UTF-16 value]. Carries per-element string
    /// parameters (marks, descriptions, comments, keynotes...).
    /// Key = element id -> (BIP id -> value), first occurrence wins.</summary>
    public Dictionary<uint, Dictionary<int, string>> BipKeyedStrings { get; set; } = new();

    /// <summary>View display names extracted from the element's own block via the
    /// [FFFFFFFF][tag 0x0BB5][u32=1][holderId][u32=0][len][UTF-16] name-field signature.
    /// Applied to ViewCategories elements as VIEW_NAME.</summary>
    public Dictionary<uint, string> ViewNames { get; set; } = new();

    /// <summary>Level-elevation candidates from the block signature
    /// [elevation:f64][-0.0][-1.0] (the level line record). Applied only to elements whose
    /// category is OST_Levels - the marker itself also occurs in non-level blocks.</summary>
    public Dictionary<uint, double> LevelElevCandidates { get; set; } = new();

    /// <summary>HVAC schedule references from 0x085A/0x0857 blocks at fixed offsets
    /// (0xC3 = power, 0xC7 = occupancy, 0xCB = lighting schedule element id).</summary>
    public Dictionary<uint, (int Power, int Occupancy, int Lighting)> HvacScheduleRefs { get; set; } = new();

    /// <summary>The view scale of a viewport decoded from its own record (the reciprocal is stored in the block).
    /// Key = viewport element id.</summary>
    public Dictionary<uint, int> ViewportScales { get; } = new();

    /// <summary>The pixel size of an image symbol decoded from its block (class 0x089A: two u32 at data+0x80).
    /// Key = element id.</summary>
    public Dictionary<uint, (int Width, int Height)> ImageSizes { get; set; } = new();

    /// <summary>The plane of a view decoded from the view's own block: the origin, the horizontal and vertical axes of the
    /// view plane and the direction it looks at (m_origin, m_horzDir, m_vertDir, m_viewDir). Key = view element id.</summary>
    public Dictionary<uint, (double[] Origin, double[] Horiz, double[] Vert, double[] ViewDir)> ViewPlanes { get; set; } = new();

    /// <summary>The same plane read by the fields of the view block of a file read by its own schema; it wins over the scan.</summary>
    public Dictionary<uint, (double[] Origin, double[] Horiz, double[] Vert, double[] ViewDir)> SchemaViewPlanes { get; } = new();

    /// <summary>The placement of a viewport decoded from its 0x07C6 block: the view it displays and the offset of the
    /// view on the sheet in feet. Key = viewport element id.</summary>
    public Dictionary<uint, (int ViewId, double X, double Y, double Z)> ViewportPlacements { get; set; } = new();

    /// <summary>The view-title label of a viewport decoded from its 0x07C6 block: the origin of the title's
    /// extension line on the sheet in feet and the line's length in feet (m_labelOrigin, m_labelLength).
    /// Key = viewport element id.</summary>
    public Dictionary<uint, (double[] Origin, double Length)> ViewportLabels { get; } = new();

    /// <summary>The crop box of a viewer decoded from its record: the origin, the three basis rows (right, up,
    /// looking), the six m_boundOffset values ([max, min] per axis) with the six m_boundActive flags, and the
    /// viewed element id stored after the box. Key = the viewer record's element id.</summary>
    public Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)> ViewCropBlocks { get; } = new();

    /// <summary>As <see cref="ViewCropBlocks"/>, from the viewer records the walk of a file's own layout framed. The
    /// search of the chunks can lose the frame of a record there.</summary>
    public Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)> FramedViewCrops { get; } = new();

    /// <summary>Plain text of the text notes decoded from their RTF string (class 0x0F83 block), with the position the
    /// block stores in feet and the font size the RTF declares in points. Key = element id.</summary>
    public Dictionary<uint, (string Text, double X, double Y, double? FontSizePoints)> TextNotes { get; set; } = new();

    /// <summary>Sheet info decoded from 0x03E3 view-info blocks: element id -> (sheet number,
    /// issue date). Signature: [8 zero bytes][len-prefixed short ASCII string][len-prefixed date].
    /// Applied only to OST_Sheets elements (other view classes share the block layout).</summary>
    public Dictionary<uint, (string Number, string? IssueDate)> SheetInfo { get; set; } = new();

    /// <summary>All shading entries found in chunk data: holder element id -> (color, shininess)
    /// vote counts. Fallback source for materials whose own 0x09B6 block is not decodable  - 
    /// the material's record references contain its shading-holder id.</summary>
    public Dictionary<uint, Dictionary<(int Color, int Shininess), int>> ShadingEntries { get; set; } = new();

    /// <summary>Element names extracted natively from 0xFFFF blocks (SymbolInfo.Name equivalent).</summary>
    public Dictionary<uint, string> NativeElementNames { get; set; } = new();

    /// <summary>Name-holder element -> named element. The holder is the small companion
    /// element that owns the name-table block (often targetId+1).</summary>
    public Dictionary<uint, uint> NameHolderTarget { get; set; } = new();

    /// <summary>Named element -> trailing id of its name entry. For family SYMBOLS this is
    /// the name holder of the parent FAMILY (symbol -> family chain). For families the
    /// trailing bytes are a GUID, so the value here is garbage - always resolve through
    /// NameHolderTarget to validate.</summary>
    public Dictionary<uint, uint> NameEntryParentHolder { get; set; } = new();

    /// <summary>Category id stored in the name-table entry for the named element.</summary>
    public Dictionary<uint, int> NameEntryCategory { get; set; } = new();

    /// <summary>Element names extracted from an external element dump - verification use only, not production.</summary>
    public Dictionary<uint, string> MeshElementNames { get; set; } = new();

    /// <summary>Episode (CreationDate) numbers, for per-element UniqueId. Populated from an external element dump only
    /// (the element -> episode index is not read from the RVT itself; see
    /// EpisodeGuids for the table this indexes into).</summary>
    public Dictionary<uint, int> ElemEpisodeNumbers { get; set; } = new();

    /// <summary>Episode table: slot index -> GUID string. Used with ElemEpisodeNumbers to
    /// construct UniqueId. Parsed from the RVT's own Global/History stream in the ordinary
    /// parsing path (RvtFileReader.ParseEpisodeGuids), so no dump is required. ExternalDumpParser
    /// overwrites this from a dump's own episode list when one is supplied, and clears it
    /// when the dump instead populated ElemEpisodeNumbers without one - the two indexings
    /// differ, so a table from one source must never be looked up
    /// with indices from the other.</summary>
    public List<string> EpisodeGuids { get; set; } = new();

    /// <summary>X: the count field of the episode list, read as the u32 immediately
    /// preceding the episode-GUID record array in Global/History (null when no valid table was
    /// found). Not wired into ElemEpisodeNumbers; the exact export ids use it together with
    /// <see cref="HistoryEpisodeGuids"/>.</summary>
    public uint? EpisodeTableX { get; set; }

    /// <summary>The episode list read from this file's Global/History. Kept apart from
    /// <see cref="EpisodeGuids"/>, which an external dump may replace.</summary>
    public IReadOnlyList<string> HistoryEpisodeGuids { get; set; } = [];

    /// <summary>DocumentHistory.m_detachGUID of Global/History
    /// (<see cref="RvtFileReader.EpisodeTableParseResult.DetachGuid"/>).</summary>
    public Guid? DocumentDetachGuid { get; set; }

    /// <summary>Exact ElemRec histories of Global/ElemTable
    /// (<c>ElementExportIds.ParseElemTable</c>); null when the stream does not
    /// decode exactly or does not have the R22 record layout.</summary>
    public Dictionary<uint, Parsing.ElemRecHistory>? ElemRecHistories { get; set; }

    // Level elevation (classIdx=0x0E17 blocks at offset 0xF4, the LEVEL_ELEV BIP key -1007102) is
    // injected directly into ElemBipDoubles during block parsing - no separate dictionary needed.

    /// <summary>Tf class schema registry parsed from Formats/Latest.
    /// Maps class name -> field definitions. Used for dynamic Tf block parsing.</summary>
    public Dictionary<string, TfClassRegistry.TfClassDef> TfClassSchemas { get; set; } = new();

    /// <summary>Block classIdx inventory: classIdx -> (count, totalBytes, sampleElemIds, sampleData).</summary>
    public Dictionary<uint, BlockClassStats> BlockClassInventory { get; set; } = new();
    internal bool CollectBlockClassInventory { get; init; } = true;

    /// <summary>ForgeTypeId Spec Registry extracted from 0x0FBD blocks.
    /// Maps spec URN -> (symbolURN, unitURN, conversionFactor).</summary>
    public Dictionary<string, ForgeSpecEntry> ForgeSpecRegistry { get; set; } = new();

    /// <summary>Maps ForgeId parameter URN -> spec type URN, extracted from 0x0B3A blocks.
    /// E.g., "autodesk.parameter.aec.revit.family:3016976-1.0.0" -> "autodesk.spec.aec:length-2.0.0"</summary>
    public Dictionary<string, string> ForgeParamSpecs { get; set; } = new();

    /// <summary>Binary GUID for shared parameter definition elements.
    /// Extracted from 0x0B39 blocks and Global/Latest GUID tables.</summary>
    public Dictionary<uint, Guid> ParamDefGuids { get; set; } = new();

    /// <summary>Per-family-symbol mapping from binary param key (stored in instance 0x702 blocks)
    /// to the actual project param def ID. Extracted from the family symbol's 0x725 block.
    /// Key = family symbol element ID (a TypeId); Value = (binKey -> projParamId).
    /// The 0x725 block contains a table of 30-byte entries; entries with marker u32 at offset 12 == 1
    /// form a linked list where bin paramKey of entry N maps to bin paramKey of entry N+1.</summary>
    public Dictionary<uint, Dictionary<uint, uint>> FamilyParamMaps { get; set; } = new();

    /// <summary>Per-family-symbol type-level user parameter VALUES extracted from the 0x725
    /// block's chain entries. Some chain entries carry a string (slen&gt;0) or a trailing
    /// double - these are the type-level defaults that apply to all instances of the family.
    /// Key = symbol element ID; Value = (projParamId -> string or double).</summary>
    public Dictionary<uint, Dictionary<uint, object>> FamilyTypeValues { get; set; } = new();

    /// <summary>Per-family-symbol type-level parameter values discovered by scanning 0xFFFF
    /// data blocks for the pattern `[8-byte value][FFFFFFFF sentinel][projParamId:4]`. This is
    /// how Revit family-doc default values for user parameters are stored on the family symbol.
    /// Key = symbol element ID; Value = (projParamId -> double).</summary>
    public Dictionary<uint, Dictionary<uint, double>> FamilySymbolBlockDoubles { get; set; } = new();

    /// <summary>Per-family-symbol type-level string parameter values. Pattern:
    /// `[slen:u32][string:slen*2][14 bytes pad][FFFFFFFF][projParamId:4]`.
    /// Key = symbol element ID; Value = (projParamId -> string).</summary>
    public Dictionary<uint, Dictionary<int, string>> FamilySymbolBlockStrings { get; set; } = new();

    /// <summary>Per-family-symbol type-level integer parameter values. Pattern:
    /// `[FFFFFFFF][projParamId:4][value:i32][marker:u32=1]`.
    /// Key = symbol element ID; Value = (projParamId -> int value).</summary>
    public Dictionary<uint, Dictionary<int, int>> FamilySymbolBlockInts { get; set; } = new();

    /// <summary>Per-family-symbol ElementId-valued type-level parameters scanned from 0x0725.
    /// Pattern: `[zeros>=8][elemId:4][projKey:4][zeros>=4][FFFFFFFF]` - pairs an actual project
    /// element ID (e.g. Material 267879) with the project param def key (e.g. 289055).
    /// Key = symbol element ID; Value = (projKey -> elementIdValue).</summary>
    public Dictionary<uint, Dictionary<int, int>> FamilySymbolBlockElemIds { get; set; } = new();
}

internal sealed record ExactTfRootSource(
    int BlockCount, TfBlockDeserializer.NativeParams? Root);

/// <summary>Material shading appearance: the simple-graphics color and surface finish
/// (distinct from the rendering appearance asset). Color is a 24-bit RGB int
/// (R | G&lt;&lt;8 | B&lt;&lt;16); Transparency/Smoothness are 0-100; Shininess 0-128.</summary>
internal record MaterialAppearance(string? Name, int Color, int Shininess, int Transparency, int Smoothness,
    float TransparencyFraction = -1f);

internal record GridDatumData(string Name, double[] StartPoint, double[] EndPoint, double[] CutVector, double[]? LevelInterval = null,
    double[]? XVector = null, double[]? Envelope = null, double[]? Origin = null, double[]? YVector = null);

internal record ForgeSpecEntry(string Symbol, string Unit, double Factor)
{
    /// <summary>Short symbol name extracted from URN (e.g., "mm" from "autodesk.unit.symbol:mm-1.0.1").</summary>
    public string ShortSymbol => ExtractShortName(Symbol);
    /// <summary>Short unit name extracted from URN (e.g., "millimeters" from "autodesk.unit.unit:millimeters-1.0.1").</summary>
    public string ShortUnit => ExtractShortName(Unit);

    private static string ExtractShortName(string urn)
    {
        int colon = urn.LastIndexOf(':');
        if (colon < 0) return urn;
        string name = urn[(colon + 1)..];
        int dash = name.IndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }
}

internal class BlockClassStats
{
    public int Count;
    public long TotalBytes;
    public int MinSize = int.MaxValue;
    public int MaxSize;
    public List<uint> SampleElemIds = new();
    public byte[]? SampleData;
    /// <summary>Tracks how many blocks of each TypeId exist for this classIdx (typeId -> count).</summary>
    public Dictionary<uint, int> TypeIdCounts = new();
}
