using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using RvtIO.Internal;
using RvtIO.Lookup;
using RvtIO.Model;
using static RvtIO.Parsing.StringScanner;

namespace RvtIO.Parsing;

internal static class BlockParser
{
    private static readonly string? DumpGrepEnvironment = Environment.GetEnvironmentVariable("RVTIO_DUMP_GREP");

    /// <summary>A GRep block collected for decoding after the walk of one or several chunks.</summary>
    internal readonly record struct PendingGRep(byte[] Chunk, uint Eid, int Start, uint Size, bool IsFamilyCut)
    {
        internal PartitionChunks.Block? Stored { get; init; }
    }
    internal readonly record struct GRepRange(byte[] Chunk, int Start, uint Size);

    // Scoped to one walk with fixed decode options. A failed candidate never rules out
    // another block of the same owner or a longer view of the same bytes.
    internal sealed class RejectedStoredGReps
    {
        private readonly HashSet<PartitionChunks.StoredRange> ranges = [];

        internal void Add(PartitionChunks.Block block, uint size)
        {
            if (block.SingleChunkRange() is { } range && range.Length == (long)size + 16) ranges.Add(range);
        }

        internal bool Contains(PartitionChunks.Block block, uint size) =>
            ranges.Count != 0 && block.SingleChunkRange() is { } range
            && range.Length == (long)size + 16 && ranges.Contains(range);
    }

    internal const int PendingGRepBatchSize = 8192;

    internal static void SkipRepeatedFirstGReps(List<PendingGRep> firstPass, List<PendingGRep> secondPass)
    {
        var soleBlockByOwner = new Dictionary<uint, PendingGRep>();
        foreach (var job in firstPass)
            if (!job.IsFamilyCut && !soleBlockByOwner.TryAdd(job.Eid, job))
                soleBlockByOwner[job.Eid] = default;

        // Reapplying an owner's sole block is idempotent before any other block for that
        // owner. Keep all later candidates, since their merge can depend on arrival order.
        secondPass.RemoveAll(job => !job.IsFamilyCut
            && soleBlockByOwner.Remove(job.Eid, out var first) && job == first);
    }

    /// <summary>Decodes collected blocks, then applies them in their original order.</summary>
    internal static void ApplyPendingGReps(ParsingState state, List<PendingGRep> pending,
        HashSet<GRepRange>? unreadable = null, Func<uint, bool>? ofOwner = null, Action<int, int>? progress = null,
        BrowserSourceGeometry.IQueue? workerQueue = null, RejectedStoredGReps? rejected = null)
    {
        // The blocks of one owner keep their order, and the merge of an owner reads no other owner.
        if (ofOwner != null || rejected != null)
            pending = pending.Where(job => (ofOwner == null || ofOwner(job.Eid))
                && (rejected == null || job.Stored is not { } stored || !rejected.Contains(stored, job.Size))).ToList();
        if (pending.Count == 0) return;
        var clock = progress == null ? null : System.Diagnostics.Stopwatch.StartNew();
        progress?.Invoke(0, pending.Count);
        var dispatch = TfBlockDeserializer.FileViewActive ? null : BrowserPendingGeometry.WorkerDecoder; // a worker knows the shipped layout alone
        if (OperatingSystem.IsBrowser() && state.PartitionScratch != null && !GRepParserV2.IsDecodeTracingEnabled()
            && !state.FineCircularEdges && !state.KeepSurfaces && !state.CollectPrintGraphics
            && (workerQueue != null || dispatch != null))
        {
            BrowserPendingGeometry.Decode(pending, dispatch, Skip, job => Decode(job).Geometry,
                (index, geometry, encoded) => Apply(index, geometry, null, null, encoded), workerQueue,
                (job, geometry, shared) => PrepareWorkerGeometry(state, job, geometry, collected: true, shared),
                sceneMeshFactsOnly: state.ShareEqualVertices && state.GrepBlocks.SceneMeshFactsOnly,
                canDefer: rank => !state.KeepBlockSources || state.UndrawnFaces?.AtDecode is not { } rule
                    || rank.FaceCount < rule.MinFaces || rank.Mapped);
            return;
        }
        int batchSize = OperatingSystem.IsBrowser() || TfBlockDeserializer.RequiresOrderedIdReads ? 1 : PendingGRepBatchSize;
        var decoded = new (GRepData? Geometry, PlanFixtureGraphics? Fixtures, DetailGraphics? Details)[Math.Min(batchSize, pending.Count)];
        for (int offset = 0; offset < pending.Count;)
        {
            int count = Math.Min(decoded.Length, pending.Count - offset);
            if (count == 1) decoded[0] = Decode(pending[offset]);
            else Parallel.For(0, count, index => decoded[index] = Decode(pending[offset + index]));
            for (int index = 0; index < count; index++)
            {
                var (geometry, fixtures, details) = decoded[index];
                decoded[index] = default;
                Apply(offset + index, geometry, fixtures, details);
            }
            offset += count;
        }

        bool Skip(PendingGRep job) => job.Stored == null && unreadable?.Contains(new(job.Chunk, job.Start, job.Size)) == true;

        (GRepData? Geometry, PlanFixtureGraphics? Fixtures, DetailGraphics? Details) Decode(PendingGRep job)
        {
            if (Skip(job)) return default;
            var (data, start) = job.Stored?.Read() ?? (job.Chunk, job.Start);
            bool collectGraphics = state.CollectPrintGraphics && !job.IsFamilyCut;
            PlanFixtureGraphics? fixtures = null;
            DetailGraphics? details = null;
            var geometry = GRepParserV2.Parse(data, start, job.Size, shareEqualVertices: state.ShareEqualVertices,
                keepSource: state.KeepBlockSources && !job.IsFamilyCut, fineCircularEdges: state.FineCircularEdges, keepSurfaces: state.KeepSurfaces,
                collectPlanFixtures: collectGraphics ? graphics => fixtures = graphics : null,
                collectDetailGraphics: collectGraphics ? graphics => details = graphics : null);
            if (geometry != null && !job.IsFamilyCut)
                ElementBuilder.LeaveBlockAtDecode(state, job.Eid, geometry, data, start, job.Size);
            return (geometry, fixtures, details);
        }

        void Apply(int index, GRepData? geometry, PlanFixtureGraphics? fixtures, DetailGraphics? details,
            GRepBlockStore.PendingBody encoded = default)
        {
            var job = pending[index];
            if (geometry == null)
            {
                if (job.Stored is { } stored) rejected?.Add(stored, job.Size);
                else unreadable?.Add(new(job.Chunk, job.Start, job.Size));
            }
            ApplyPendingGRep(state, job, geometry, fixtures, details, encoded);
            int completed = index + 1;
            if (clock != null && (completed == pending.Count || clock.ElapsedMilliseconds >= 500))
            {
                progress!(completed, pending.Count);
                clock.Restart();
            }
        }
    }

    internal static void PrepareWorkerGeometry(ParsingState state, PendingGRep job, GRepData geometry, bool collected,
        bool shared = false)
    {
        if (state.ShareEqualVertices && !shared) GRepParserV2.ShareEqualVertices(geometry);
        if (!state.KeepBlockSources || job.IsFamilyCut) return;

        // Only resident blocks use Source in ChooseUndrawnFaces. Scratch-backed blocks
        // keep their range, unless a collected block gives up its faces right here.
        bool resident = state.PartitionScratch == null;
        if (!resident && (!collected || state.UndrawnFaces?.AtDecode is not { } rule
            || geometry.FaceCount == 0 || geometry.FaceCount < rule.MinFaces)) return;

        var (data, start) = job.Stored?.Read() ?? (job.Chunk, job.Start);
        if (resident) geometry.Source = (data, start, job.Size);
        if (collected) ElementBuilder.LeaveBlockAtDecode(state, job.Eid, geometry, data, start, job.Size);
    }

    internal static void ApplyPendingGRep(ParsingState state, PendingGRep job, GRepData? geometry,
        PlanFixtureGraphics? planFixtures = null, DetailGraphics? detailGraphics = null,
        GRepBlockStore.PendingBody encoded = default)
    {
        // A block of curves alone has no geometry, and still gives its owner the strokes a view draws.
        if (!job.IsFamilyCut)
        {
            ReadCurveOnlyDisplayGraphics(state, job.Eid, job.Size, job.Stored, job.Chunk, job.Start);
            if (planFixtures != null) state.PlanFixtureGraphicsBySymbol.TryAdd(job.Eid, planFixtures);
            if (detailGraphics != null) state.AddDetailGraphics(job.Eid, detailGraphics);
        }
        if (geometry == null) return;
        var stored = job.Stored;
        if (stored == null && state.PartitionScratch is { } backing)
            stored = new PartitionChunks.Block(job.Chunk, job.Start, checked((int)job.Size + 16), backing);
        if (job.IsFamilyCut)
        {
            if (!state.FamilyCutGreps.ContainsKey(job.Eid) && IsAuthoredFamilyComplexCutter(geometry))
                state.FamilyCutGreps.Set(job.Eid, geometry, stored, job.Size);
        }
        else
        {
            ApplyGRepBlock(state.GrepBlocks, job.Eid, geometry, stored, job.Size, encoded: encoded.Bytes,
                deferredSceneRank: encoded.DeferredRank, references: encoded.References);
        }
    }

    internal static void ReadCurveOnlyDisplayGraphics(ParsingState state, uint owner, byte[] bytes, int start, uint size) =>
        ReadCurveOnlyDisplayGraphics(state, owner, size, null, bytes, start);

    internal static void ReadCurveOnlyDisplayGraphics(ParsingState state, uint owner, uint size,
        PartitionChunks.Block? stored, byte[]? resident = null, int offset = 0)
    {
        if (!state.CollectPrintGraphics) return;
        string? root = state.NativeRootClassNames.GetValueOrDefault(owner)
            ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(owner));
        if (root is "MasterImportSymbol" or "SlaveImportSymbol" && !state.ImportedCadGraphics.ContainsKey((int)owner))
        {
            var (bytes, start) = stored?.Read() ?? (resident!, offset);
            if (BlockHeader.Narrow.ClassTag(bytes, start) == 2007
                && GRepParserV2.ReadImportedCadGraphics(bytes, start, size) is { } graphics)
                state.ImportedCadGraphics.Add((int)owner, graphics);
        }
        else if (root is "AnalyticalModelBeam" or "AnalyticalModelColumn" or "AnalyticalModelBrace"
            && !state.AnalyticalMemberGraphics.ContainsKey((int)owner))
        {
            var (bytes, start) = stored?.Read() ?? (resident!, offset);
            if (GRepParserV2.ReadAnalyticalMemberGraphics(bytes, start, size) is { } lines)
                state.AnalyticalMemberGraphics.Add((int)owner, lines);
        }
    }

    /// <summary>Decodes <paramref name="count"/> blocks and applies each result on the calling thread in index order.
    /// A browser and reads that can allocate wide keys decode and apply one block at a time; elsewhere decoding is parallel.</summary>
    internal static void DecodeGRepBlocksInOrder(int count, Func<int, GRepData?> decode, Action<int, GRepData?> apply,
        Action<int, int>? progress = null) =>
        DecodeGRepBlocksInOrder(count, decode, apply,
            OperatingSystem.IsBrowser() || TfBlockDeserializer.RequiresOrderedIdReads, progress);

    /// <summary>The seam of the overload above: <paramref name="sequential"/> selects the one-block-at-a-time path of a
    /// browser.</summary>
    internal static void DecodeGRepBlocksInOrder(
        int count, Func<int, GRepData?> decode, Action<int, GRepData?> apply, bool sequential,
        Action<int, int>? progress = null)
    {
        if (count == 0) return;
        var clock = progress == null ? null : System.Diagnostics.Stopwatch.StartNew();
        progress?.Invoke(0, count);

        void Apply(int index, GRepData? geometry)
        {
            apply(index, geometry);
            int completed = index + 1;
            if (clock != null && (completed == count || clock.ElapsedMilliseconds >= 500))
            {
                progress!(completed, count);
                clock.Restart();
            }
        }

        if (sequential)
        {
            // A browser has a bounded WebAssembly heap: release each unused result before decoding the next block.
            for (int index = 0; index < count; index++)
                Apply(index, decode(index));
            return;
        }

        // One Parallel.For over the whole pass: decoding in bounded batches left the other cores idle behind the slowest
        // block of each batch, and holding results back saves little here because most applied results stay in the state.
        var decoded = new GRepData?[count];
        Parallel.For(0, count, index => decoded[index] = decode(index));
        for (int index = 0; index < count; index++)
        {
            Apply(index, decoded[index]);
            decoded[index] = null;
        }
    }

    /// <summary>The largest block data the scan of a chunk reads (a larger block is not parsed); the geometry of a framed record over it is not
    /// decoded.</summary>
    internal const uint MaxBlockSize = 1_000_000;

    /// <summary>The largest data of a framed record whose geometry is decoded. A file read by its own layout can store its identifiers in eight
    /// bytes instead of four, so a block takes at most twice the bytes the limit was set for.</summary>
    internal static uint MaxFramedGeometrySize => TfBlockDeserializer.FileIdBytes == 8 ? 2 * MaxBlockSize : MaxBlockSize;

    public static bool ParseChunk(byte[] chunk, ParsingState state, bool collectBlockOnlyIds = false,
        List<PendingGRep>? deferred = null, bool recoverPartitionBlocks = true,
        IReadOnlyList<(int Start, int End)>? recordRanges = null)
    {
        // Block format: [elemId:4][hash:4][dataSize:4][classIdx:4][data: dataSize bytes]
        var header = BlockHeader.Narrow;
        int pos = 0;
        int blockCount = 0;
        // GRep decoding is a pure function of the block bytes: the blocks are collected in stored order, decoded in
        // parallel after the walk and applied in that same order (the merge rules depend on arrival order).
        var pendingAll = deferred ?? new List<PendingGRep>();
        while (pos + header.MinimumLength <= chunk.Length)
        {
            uint eid = LittleEndianBytes.U32(chunk, pos);

            // Skip R22/R20 records (format: [elemId:4][bodySize:4][0x053C:2][subclass:2][body])
            if (pos + 12 <= chunk.Length)
            {
                uint rBodySize = LittleEndianBytes.U32(chunk, pos + 4);
                ushort rMagic = LittleEndianBytes.U16(chunk, pos + 8);
                if (TfBlockDeserializer.IsRecordMagic(rMagic)
                    && ElementIdEncoding.IsSupported(eid) && rBodySize > 0 && rBodySize < 500_000
                    && pos + 12 + (int)rBodySize <= chunk.Length)
                {
                    pos += 12 + (int)rBodySize;
                    continue;
                }
            }
            // Skip R25 records (format: [elemId:4][zero:4][hash:4][bodySize:4][body][bodySize:4])
            if (pos + 20 <= chunk.Length && ElementIdEncoding.IsSupported(eid))
            {
                uint rZero = LittleEndianBytes.U32(chunk, pos + 4);
                uint rBodySize = LittleEndianBytes.U32(chunk, pos + 12);
                if (rZero == 0 && rBodySize > 2 && rBodySize < 500_000
                    && pos + 16 + (int)rBodySize + 4 <= chunk.Length
                    && LittleEndianBytes.U32(chunk, pos + 16 + (int)rBodySize) == rBodySize)
                {
                    pos += 16 + (int)rBodySize + 4;
                    continue;
                }
            }

            uint dataSize = LittleEndianBytes.U32(chunk, pos + header.SizeOffset);

            // Skip blocks with implausible dataSize (check before bounds to avoid int overflow)
            if (dataSize > MaxBlockSize) { pos++; continue; }
            // Skip zero-elemId entries (padding/terminators) in 4-byte strides
            if (eid == 0) { pos += 4; continue; }
            if (dataSize == 0) { pos++; continue; }
            if (dataSize > chunk.Length - pos - 16)
            {
                bool listed = state.AllKnownIds.Contains(eid);
                if (!listed && !recoverPartitionBlocks && state.StaleCopiesRemoved) { pos++; continue; }
                // A listed owner's block may genuinely continue in the next chunk.
                // Don't treat its payload as more frames. An unlisted overrun has
                // neither owner nor footer evidence: recover only framed blocks.
                if (recoverPartitionBlocks && !listed)
                    blockCount += RecoverFramedBlocks(chunk, pos + 1, state, collectBlockOnlyIds, pendingAll, recordRanges);
                break;
            }

            // A block owner is authoritative when it is present in ElemTable or when the
            // block's on-disk footer repeats dataSize. This exact format signature rejects
            // byte-aligned false positives in family-document regions.
            bool knownOwner = state.AllKnownIds.Contains(eid);
            bool hasSizeFooter = dataSize >= 4
                && LittleEndianBytes.U32(chunk, (int)header.FieldsEnd(pos, dataSize)) == dataSize;
            if (!knownOwner && !hasSizeFooter) { pos++; continue; }

            blockCount++;
            if (!ParseBlock(chunk, pos, eid, dataSize, knownOwner, state, collectBlockOnlyIds, pendingAll)) { pos++; continue; }
            pos = (int)header.End(pos, dataSize);
        }
        if (deferred == null) ApplyPendingGReps(state, pendingAll);
        return blockCount > 0;
    }

    private static int RecoverFramedBlocks(byte[] chunk, int start, ParsingState state,
        bool collectBlockOnlyIds, List<PendingGRep> pending, IReadOnlyList<(int Start, int End)>? recordRanges)
    {
        // A complete frame corroborates the next boundary. Require a listed owner
        // again if the walk loses alignment.
        int count = 0;
        bool atBoundary = false;
        int recordIndex = 0;
        for (int pos = start; pos <= chunk.Length - 20;)
        {
            int limit = chunk.Length;
            if (recordRanges != null)
            {
                while (recordIndex < recordRanges.Count && recordRanges[recordIndex].End <= pos) recordIndex++;
                if (recordIndex < recordRanges.Count)
                {
                    var record = recordRanges[recordIndex];
                    // Only extents accepted by the separate record walk can exclude bytes.
                    if (pos >= record.Start)
                    {
                        pos = record.End;
                        atBoundary = true;
                        continue;
                    }
                    limit = record.Start;
                }
            }
            uint owner = LittleEndianBytes.U32(chunk, pos);
            if (atBoundary && owner == 0 && limit - pos >= 4)
            {
                pos += 4;
                continue;
            }
            uint size = LittleEndianBytes.U32(chunk, pos + 8);
            int remaining = chunk.Length - pos - 16;
            // Without a boundary, require a known class as well as a listed owner
            // before treating the rest of the chunk as a split block's payload.
            if (limit - pos >= 16 && size <= MaxBlockSize && size > remaining
                && state.AllKnownIds.Contains(owner))
            {
                ushort cls = BlockHeader.Narrow.ClassTag(chunk, pos);
                if (atBoundary || cls != 0 && TfBlockDeserializer.HasClass(cls))
                    break;
            }
            if (limit - pos >= 16 && size is >= 4 and <= MaxBlockSize && size <= remaining
                && LittleEndianBytes.U32(chunk, pos + 12 + (int)size) == size)
            {
                int end = pos + 16 + (int)size;
                ushort cls = BlockHeader.Narrow.ClassTag(chunk, pos);
                bool knownOwner = state.AllKnownIds.Contains(owner);
                bool knownClass = cls != 0 && TfBlockDeserializer.HasClass(cls);
                if (ElementIdEncoding.IsSupported(owner) && cls != 0 && (atBoundary || knownOwner && knownClass))
                {
                    // A record starting in this frame's body is a lookalike, even if
                    // its size extends past the frame. Do not use its end as a stride.
                    while (recordRanges != null && recordIndex < recordRanges.Count
                        && recordRanges[recordIndex].Start < end)
                        recordIndex++;
                    // A frame accepted here is read whatever its class, as the main loop reads it: the owner and the category of a frame
                    // at an established boundary do not depend on a schema for its body. Unaligned bytes still need a known class
                    // (the enclosing condition).
                    if (ParseBlock(chunk, pos, owner, size, knownOwner, state, collectBlockOnlyIds, pending))
                        count++;
                    pos = end;
                    atBoundary = true;
                    continue;
                }
            }
            atBoundary = false;
            pos++;
        }
        return count;
    }

    /// <summary>Reads one block [elemId:4][hash:4][dataSize:4][classIdx:4][data] whose header the caller accepted: the block inventory, the
    /// category of its owner and every fact the block parser takes from a block. False when the class is 0 (no block).</summary>
    internal static bool ParseBlock(byte[] chunk, int pos, uint eid, uint dataSize, bool knownOwner, ParsingState state,
        bool collectBlockOnlyIds, List<PendingGRep> pendingAll, bool repeatForKnownOwner = false)
    {
        int dataStart = pos + 16;
        int dataEnd = dataStart + (int)dataSize;
        uint classIdx = LittleEndianBytes.U32(chunk, pos + BlockHeader.Narrow.ClassOffset);
        // A block read by its file's own layout names its class by the file's number.
        classIdx = (classIdx & 0xFFFF0000u) | TfBlockDeserializer.CanonicalTag((ushort)classIdx);

        if (!knownOwner)
        {
            if (collectBlockOnlyIds)
                state.BlockOnlyIds.Add(eid);
        }

        // Collect block classIdx inventory (low 16 bits = class type, high 16 varies per block)
        uint classKey = classIdx & 0xFFFF;
        // classKey=0 is never a valid class - these are false positives from scanner misalignment
        if (classKey == 0) return false;
        if (state.CollectBlockClassInventory && ElementIdEncoding.IsSupported(eid))
        {
            if (!state.BlockClassInventory.TryGetValue(classKey, out var bcs))
                state.BlockClassInventory[classKey] = bcs = new BlockClassStats();
            bcs.Count++;
            bcs.TotalBytes += dataSize;
            if (dataSize < bcs.MinSize) bcs.MinSize = (int)dataSize;
            if (dataSize > bcs.MaxSize) bcs.MaxSize = (int)dataSize;
            if (bcs.SampleElemIds.Count < 5) bcs.SampleElemIds.Add(eid);
            if (bcs.SampleData == null)
            {
                int sampleLen = Math.Min(32, (int)dataSize);
                bcs.SampleData = new byte[sampleLen];
                Array.Copy(chunk, dataStart, bcs.SampleData, 0, sampleLen);
            }
            if (state.ElemTable.TryGetValue(eid, out uint typeId) && typeId != 0)
            {
                bcs.TypeIdCounts.TryGetValue(typeId, out int tc);
                bcs.TypeIdCounts[typeId] = tc + 1;
            }
        }

        // Assign the category from the Tf classIdx mapping (if the element has none yet):
        // first the id registry, then the R22 def table (id -> class name)
        // joined with the name -> category map.
        ushort tfClassId = (ushort)(classIdx & 0xFFFF);
        // Bytes of a table can look like the header of a block. The index of a file read by its own layout knows the class of the
        // element's own block, and a block of another class says nothing about its category.
        bool strayBlock = TfBlockDeserializer.FileViewActive
            && (dataSize == 1 || state.NativeRootClassNames.ContainsKey(eid) && state.ElemClassIdx.TryGetValue(eid, out ushort ownClass) && ownClass != tfClassId);
        if (tfClassId > 0 && !strayBlock && state.Records.TryGetValue(eid, out var recForCat) && !recForCat.CategoryId.HasValue)
        {
            if (TfClassRegistry.R22TfClassIdToCategory.TryGetValue(tfClassId, out int catId))
                recForCat.CategoryId = catId;
            // NOTE: an automatic fallback via R22ClassDefs.Names -> NameToCategory is not used:
            // early categorization changes downstream pass behavior and needs per-row validation first.
        }

        if (tfClassId == 4065 && !state.SceneOnly && !state.FilledRegionSketches.ContainsKey(eid)
            && TfBlockDeserializer.ReadFilledRegionSketch(chunk, pos, dataSize) is { } sketch)
            state.FilledRegionSketches.Add(eid, sketch);

        if (tfClassId == 480 && !state.BasePointCoordinates.ContainsKey(eid))
        {
            var coordinates = TfBlockDeserializer.ExtractBasePointCoordinates(
                chunk, pos, dataSize, tfClassId);
            if (coordinates is { } bp) state.BasePointCoordinates[eid] = bp;
        }

        // Project Level blocks are small and may live in structurally recovered chunks
        // that the continuous anchored walk cannot enter. Decode them directly here so
        // DatumPlane.m_text and m_isBuildingStory are not lost.
        if (tfClassId == 2299)
        {
            var np = TfBlockDeserializer.ExtractParams(chunk, pos, dataSize, tfClassId)
                ?? new TfBlockDeserializer.NativeParams();
            np.Fields["__isLevel"] = 1;
            var levelName = TfBlockDeserializer.ExtractLevelName(
                chunk, pos, dataSize, tfClassId);
            if (!string.IsNullOrWhiteSpace(levelName))
                np.StringFields["m_text"] = levelName;
            if (TfBlockDeserializer.ExtractLevelElevation(
                chunk, pos, dataSize, tfClassId) is double levelElevation)
                np.DoubleFields["__levelElevation"] = levelElevation;
            state.NativeParams[eid] = np.Stored(state.NativeFieldLayouts);
        }

        // An image symbol's own block (class 0x089A) holds the pixel size of the image: two u32 at data+0x80.
        // The 13 identifiers ahead of the size are wider in a file of 64-bit identifiers.
        int idShift = 13 * (TfBlockDeserializer.FileIdBytes - 4);
        if ((classIdx & 0xFFFF) == 0x089A && dataSize >= 0x88 + idShift && !state.ImageSizes.ContainsKey(eid))
        {
            int width = LittleEndianBytes.I32(chunk, dataStart + 0x80 + idShift);
            int height = LittleEndianBytes.I32(chunk, dataStart + 0x84 + idShift);
            if (width is > 0 and < 20000 && height is > 0 and < 20000)
                state.ImageSizes[eid] = (width, height);
        }

        // A viewer's own block (class 0x05BF) holds the basis of the view it belongs to; the chunk-level collector
        // below finds those blocks, which the walk of the project's own block does not always reach.

        // A viewport's own block (class 0x07C6) holds the view it displays and the offset of that view on the sheet:
        // m_offset = three doubles at payload+0x47, m_dbViewId = a u32 at payload+0x8F.
        if ((classIdx & 0xFFFF) == 0x07C6 && !state.ViewportPlacements.ContainsKey(eid))
        {
            // A file with its own layout stores the fields where its own schema says; the fixed offsets are the 2022 ones.
            if (TfBlockDeserializer.FileViewActive)
                ExtractViewportFields(TfBlockDeserializer.ExtractParams(chunk, pos, dataSize, 0x07C6), eid, state);
            else if (dataSize >= 0x93)
                ExtractViewport(chunk, dataStart, eid, state);
        }

        // A text note's own block holds its text and position. The note can be an element the block walk discovered
        // after the element table, so the block is read here and not under the known-id guard below.
        if ((classIdx & 0xFFFF) == 0x0F83 && !state.TextNotes.ContainsKey(eid))
            ExtractTextNote(chunk, dataStart, dataEnd, eid, state);

        if (state.AllKnownIds.Contains(eid))
        {
            if (!repeatForKnownOwner)
                ExtractBlockStrings(chunk, dataStart, dataEnd, eid, state.ElemStrings);

            // Blocks with high classIdx word = 0xFFFF contain BIP key->double pairs at stride 12
            if ((classIdx >> 16) == 0xFFFF)
            {
                ExtractBipDoublesFromBlock(chunk, dataStart, dataEnd, eid, state.ElemBipDoubles, state.AllKnownIds);
                ExtractBaseFieldsFromBlock(chunk, dataStart, dataEnd, eid, state.ElemBaseFields);
                ExtractWallIntBipsFromBlock(chunk, dataStart, dataEnd, eid, state.ElemBipInts, state.Records);
                ExtractHostObjBipsFromBlock(chunk, dataStart, dataEnd, eid, state.ElemBipInts);
                ExtractCurveDriverFromBlock(chunk, dataStart, dataEnd, eid, state.CurveDriverCandidates, state.Records);
                // Only extract names from proper Tf-serialized SymbolInfo blocks (not render material blocks = 0xFFFFFFFF)
                if (classIdx != 0xFFFFFFFF)
                    ExtractNameFromBlock(chunk, dataStart, dataEnd, eid, state.NativeElementNames);
            }

            // classIdx=0x702 blocks contain user param values (strings + doubles) and BIP ElementId values
            if ((classIdx & 0xFFFF) == 0x0702)
            {
                ExtractParamValuesFrom0702Block(chunk, dataStart, dataEnd, eid, state.ElemParamStrings, state.ElemBipDoubles, state.ParamTexts);
                ExtractBipIntsFrom0702Block(chunk, dataStart, dataEnd, eid, state.AllKnownIds, state.ElemBipInts, state.Records);
                // Placement validation uses the owner's record references, unchanged when AllKnownIds grows.
                if (!repeatForKnownOwner)
                    ExtractFamilyInstanceTransform(chunk, dataStart, dataEnd, eid, state.FamilyInstanceTransforms, state.Records);
                ExtractInsertSillFrom0702Block(chunk, dataStart, dataEnd, eid, state.ElemBipDoubles);
            }

            // Dimension / constraint reference geometry. Two block families share the
            // same payload layout ([self elemId @0x24][null refs][FCFFFFFF marker]
            // [u32 point count @marker+7][reference-point (x,y,z) f64 triples @marker+11]):
            //   0x091F - dimensions (OST_Dimensions / OST_WeakDims / OST_Constraints)
            //   0x009D - constraints (OST_Constraints; coincident points = alignment/lock)
            if (((classIdx & 0xFFFF) == 0x091F || (classIdx & 0xFFFF) == 0x009D)
                && !state.Dimensions.ContainsKey(eid))
                ExtractDimensionData(chunk, dataStart, dataEnd, eid, state.Dimensions, state.SceneDimensions);

            // classIdx=0x0346 blocks: OST_SketchLines - the 2D profile curves of sketches.
            // The curve is stored in the same GInfoBlob GLine/GArc form as wall location
            // curves (Flags 0x01080004), decoded into a LocationCurve.
            if ((classIdx & 0xFFFF) == 0x0346)
            {
                state.CurveBlockOwners.Add(eid);
                if (!state.SketchCurves.ContainsKey(eid))
                    ExtractSketchCurve(chunk, dataStart, dataEnd, eid, state.SketchCurves, state.DetailCurveStyles, state.Directions);
            }

            // Native parameter stores are extracted by the continuous-stream walker
            // (TfStreamWalker in RvtFileReader) - blocks cross chunk boundaries, so the
            // per-chunk walk here sees only ~8% of them.

            // classIdx=0x09B6 blocks: OST_Materials - the material's shading appearance
            // (name + simple-graphics color, shininess, transparency, smoothness).
            if ((classIdx & 0xFFFF) == 0x09B6 && !state.MaterialAppearances.ContainsKey(eid))
            {
                // A file with its own layout stores the material by its own schema; the signatures below are those of the 2022 layout.
                if (TfBlockDeserializer.FileViewActive)
                    ExtractMaterialFields(TfBlockDeserializer.ExtractParams(chunk, pos, dataSize, 0x09B6), eid, state);
                else
                    ExtractMaterialAppearance(chunk, dataStart, dataEnd, eid, state.MaterialAppearances, state.MaterialFinishes);
            }
            if ((classIdx & 0xFFFF) == 0x09B6 && !state.MaterialAssetColors.ContainsKey(eid)
                && TryReadMaterialAssetColor(chunk, dataStart, dataEnd, out int assetColor))
                state.MaterialAssetColors[eid] = assetColor;

            // HVAC load energy defaults (heat gains, lighting/power loads, air changes, set
            // points) at fixed offsets. 0x085A = HVACLoadSpaceType, 0x0857 = HVACLoadBuildingType
            // (same field layout).
            if (((classIdx & 0xFFFF) == 0x085A || (classIdx & 0xFFFF) == 0x0857)
                && !state.HvacSpaceTypeParams.ContainsKey(eid))
            {
                if (TfBlockDeserializer.FileViewActive)
                    ExtractHvacFields(TfBlockDeserializer.ExtractParams(chunk, pos, dataSize, (ushort)(classIdx & 0xFFFF)), eid, state);
                else
                    ExtractHvacSpaceType(chunk, dataStart, dataEnd, eid,
                        state.HvacSpaceTypeParams, state.HvacScheduleRefs);
            }

            // classIdx=0x0884 blocks: analytical model Hub nodes - own-block signature
            // used to categorize the (otherwise uncategorized) node as OST_AnalyticalNodes.
            if ((classIdx & 0xFFFF) == 0x0884)
                state.AnalyticalNodeOwners.Add(eid);

            // classIdx=0x03E3 blocks: view/sheet info. For ViewSheet elements the block
            // carries [8 zero bytes][len-prefixed sheet number][len-prefixed issue date].
            if ((classIdx & 0xFFFF) == 0x03E3 && !state.SheetInfo.ContainsKey(eid))
                ExtractSheetInfo(chunk, dataStart, dataEnd, eid, state.SheetInfo);

            // View display name: name-field signature in the element's own block.
            if (!repeatForKnownOwner && !state.ViewNames.ContainsKey(eid))
                ExtractViewName(chunk, dataStart, dataEnd, eid, state.ViewNames);

            // classIdx=0x0E17 blocks (R22): Level class-specific data.
            // Offset 0xF4 contains the level elevation as a double (in feet). A file with its own schema lays the block out
            // differently there (the offset holds other fields); its field walk reads the origin of the plane instead.
            if ((classIdx & 0xFFFF) == 0x0E17 && dataSize >= 0xFC && !state.ReadsOwnLayout)
            {
                double elev = LittleEndianBytes.F64(chunk, dataStart + 0xF4);
                if (!double.IsNaN(elev) && !double.IsInfinity(elev) && Math.Abs(elev) < 100_000)
                {
                    if (!state.ElemBipDoubles.TryGetValue(eid, out var bipMap))
                        state.ElemBipDoubles[eid] = bipMap = new Dictionary<int, double>();
                    bipMap[-1007102] = elev; // LEVEL_ELEV
                }
            }

            // classIdx=0x00012100 blocks: CompoundStructure data for wall types.
            // Offset 0x18 contains the wall function enum (0=Interior..5=CoreShaft).
            if (classIdx == 0x00012100 && dataSize >= 0x1C)
            {
                int funcVal = LittleEndianBytes.I32(chunk, dataStart + 0x18);
                if (funcVal >= 0 && funcVal <= 5)
                    state.WallTypeFunctions[eid] = funcVal;
            }

            // 0xFFFF0200 / 0xFFFF1026 blocks: CompoundStructure with layer data.
            // Scan for marker 0x1003 followed by layer count + 29-byte layer entries.
            if ((classIdx >> 16) == 0xFFFF && dataSize > 100 && !state.CompoundLayers.ContainsKey(eid))
            {
                ExtractCompoundLayers(chunk, dataStart, dataEnd, eid, state.CompoundLayers);
            }

            // classIdx=0x0FBD blocks: ForgeTypeId Spec Registry - unit format definitions
            if ((classIdx & 0xFFFF) == 0x0FBD && state.ForgeSpecRegistry.Count == 0)
            {
                ExtractForgeSpecRegistry(chunk, dataStart, dataEnd, state.ForgeSpecRegistry);
            }

            // classIdx=0x0B3A blocks: Family Parameter Definitions - ForgeId -> spec type mapping
            if ((classIdx & 0xFFFF) == 0x0B3A)
            {
                ExtractForgeParamSpec(chunk, dataStart, dataEnd, state.ForgeParamSpecs);
            }

            // 0x0725 blocks: FamilyType/Symbol definitions - extract element name
            // The first valid string after the Tf header (~offset 400+) is the type name
            if ((classIdx & 0xFFFF) == 0x0725 && dataSize > 400 && !state.NativeElementNames.ContainsKey(eid))
            {
                ExtractNameFrom0725Block(chunk, dataStart, dataEnd, eid, state.NativeElementNames);
            }

            // 0x0725 blocks of family symbols ALSO contain type-level param value entries
            // (after the chain table) shaped as `[type:4][marker:u16=1][zeros:8][double:8]
            // [FFFFFFFF][paramKey:4]`. These are family-doc defaults that apply to all
            // instances unless overridden by the instance's 0x0702 block.
            if ((classIdx & 0xFFFF) == 0x0725 && dataSize > 400)
            {
                // Each default keeps the first value for its key. Replaying the same frame cannot add another.
                if (!repeatForKnownOwner)
                {
                    ExtractFamilySymbolDoubles(chunk, dataStart, dataEnd, eid, state.FamilySymbolBlockDoubles);
                    ExtractFamilySymbolStrings(chunk, dataStart, dataEnd, eid, state.FamilySymbolBlockStrings);
                    ExtractFamilySymbolInts(chunk, dataStart, dataEnd, eid, state.FamilySymbolBlockInts);
                    ExtractFamilySymbolElemIdPairs(chunk, dataStart, dataEnd, eid, state.FamilySymbolBlockElemIds);
                }

                if (!state.FamilyCutGreps.ContainsKey(eid))
                    pendingAll.Add(new PendingGRep(chunk, eid, dataStart - 16, dataSize, true));
            }

            // 0x0725 blocks also contain the family param mapping table.
            // Each entry is 30 bytes: [FFFFFFFF:4][binKey:4][zeros:4][marker:u32 at offset 12][14 bytes].
            // Entries with marker == 1 form a linked list: bin paramKey of entry N maps to
            // bin paramKey of entry N+1 (the actual project param def ID).
            if ((classIdx & 0xFFFF) == 0x0725 && dataSize > 400 && !state.FamilyParamMaps.ContainsKey(eid))
            {
                var (map, typeValues) = ExtractFamilyParamMapAndValues(chunk, dataStart, dataEnd);
                if (map.Count > 0)
                    state.FamilyParamMaps[eid] = map;
                if (typeValues.Count > 0)
                    state.FamilyTypeValues[eid] = typeValues;
            }

            // GRep blocks (classIdx & 0xFFFF == 0x07D7 R22, 0x07D6 R20): geometry representation
            // Some elements have multiple GRep blocks - prefer the one with world-coordinate
            // face directions (non-axis-aligned XVectors indicate world coordinates).
            if ((classIdx & 0xFFFF) is 0x07D7 or 0x07D6)
            {
                // Diagnostic: RVTIO_DUMP_GREP=<eid> dumps the raw GRep block.
                if (DumpGrepEnvironment is { } dge
                    && dge.Split(',').Any(x => uint.TryParse(x, out uint dgeId) && dgeId == eid))
                {
                    try
                    {
                        int hdr = dataStart - 16;
                        int dlen = Math.Min(dataEnd - hdr, chunk.Length - hdr);
                        var dbuf = new byte[dlen];
                        Array.Copy(chunk, hdr, dbuf, 0, dlen);
                        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), $"grep7d7_{eid}_{classIdx:X8}_{hdr}.bin"), dbuf);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        DiagnosticSink.WriteLine($"Block dump failed: {ex.Message}");
                    }
                }
                // Production geometry is decoded only through the declared Tf schema:
                // a pattern scan cannot confirm field ownership.
                pendingAll.Add(new PendingGRep(chunk, eid, dataStart - 16, dataSize, false));
            }
        }

        return true;
    }

    /// <summary>Merges one decoded GRep block into the element's geometry (arrival-order rules).</summary>
    internal static void ApplyGRepBlock(GRepBlockStore blocks, uint eid, GRepData candidate,
        PartitionChunks.Block? stored, uint size, GRepBlockStore.SourceRecord? source = null,
        ReadOnlyMemory<byte> encoded = default, GRepBlockStore.Rank? deferredSceneRank = null,
        GRepBlockStore.ProjectReferences? references = null)
    {
        void Store() => blocks.Set(eid, candidate, stored, size, source: source, encoded: encoded,
            deferredSceneRank: deferredSceneRank, references: references);

        MergeGRepInstances(candidate, candidate.Instances);
        if (!blocks.TryGetRank(eid, out var existing))
        {
            Store();
            return;
        }

        var rank = deferredSceneRank ?? GRepBlockStore.Rank.From(candidate);
        // An explicit mapped representation is authoritative over a resolved display mesh.
        if (existing.Mapped != rank.Mapped)
        {
            if (rank.Mapped)
                Store();
            return;
        }

        if (rank.VertexCount > existing.VertexCount + 2
            || existing.FaceCount == 0 && rank.FaceCount > 0
            || rank.Transformed && !existing.Transformed
            || rank.Angled && !existing.Angled)
        {
            MergeGRepInstances(candidate, blocks.Instances(eid));
            Store();
        }
        else blocks.MergeInstances(eid, candidate.Instances);
    }

    /// <summary>A partial family cutter needs its serialized dummy-host closure plane.
    /// A complete cutter does not, but is accepted only when it belongs to the exact
    /// FamilySymbol.m_complexCutGeoms branch and owns a serialized closed solid.</summary>
    internal static bool IsAuthoredFamilyComplexCutter(GRepData geometry)
    {
        if (!geometry.IsFamilyComplexCut || geometry.Faces.Count == 0) return false;
        bool hasClosurePlane = geometry.FamilyClosurePlaneOrigin is { Length: 3 }
            && geometry.FamilyClosurePlaneNormal is { Length: 3 };
        return hasClosurePlane || geometry.Solids.Any(solid => solid.IsClosed);
    }

    internal static void MergeGRepInstances(GRepData target, IReadOnlyList<GRepInstance> source)
    {
        MergeGRepInstances(target.Instances, source);
        if (target.Instances.Count == 0) return;
        target.SymbolElemId = target.Instances[0].SymbolElemId;
        target.InstanceTransform = target.Instances[0].Transform;
    }

    internal static void MergeGRepInstances(List<GRepInstance> target, IReadOnlyList<GRepInstance> source)
    {
        if (ReferenceEquals(target, source)) return;
        foreach (var instance in source)
            if (!target.Any(x => x.SymbolElemId == instance.SymbolElemId
                && x.Transform.SequenceEqual(instance.Transform)))
                target.Add(new GRepInstance
                {
                    SymbolElemId = instance.SymbolElemId,
                    Transform = (double[])instance.Transform.Clone(),
                });
    }

    /// <summary>Position of the ElementParents class tag in the body of an element record, or -1 (see <see cref="RecordParser"/>).</summary>
    private static int FindParentsMarkerInBody(ElementRecord rec)
    {
        Span<byte> tag = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(tag, TfBlockDeserializer.SignatureTag(0x0548));
        int start = RecordParser.ParentsSearchStart(rec), at = rec.Body.Span[start..].IndexOf(tag);
        return at < 0 ? -1 : start + at;
    }

    private const int MaxBlockStrings = 20;
    private const int MaxBlockStringLength = 500;

    public static void ExtractBlockStrings(ReadOnlySpan<byte> d, int start, int end, uint eid, Dictionary<uint, List<string>> elemStrings)
        => ExtractBlockStrings(d, start, end, eid, elemStrings, ByteSearch.ByWords);

    internal static void ExtractBlockStrings(ReadOnlySpan<byte> d, int start, int end, uint eid,
        Dictionary<uint, List<string>> elemStrings, bool byWords)
    {
        elemStrings.TryGetValue(eid, out var strings);
        if (strings?.Count >= MaxBlockStrings || end - start < 8) return;
        Span<char> chars = stackalloc char[MaxBlockStringLength];
        int position = start, limit = end - 7;
        if (start >= 0 && end <= d.Length && byWords)
        {
            ref byte data = ref MemoryMarshal.GetReference(d);
            for (; position <= limit - 8; position += 8)
            {
                // The upper two bytes of a length up to 500 are zero, and the second is zero or one.
                ulong candidates = ByteSearch.ZeroBytes((ByteSearch.Word(ref data, position + 1) & 0xFEFEFEFEFEFEFEFE)
                    | ByteSearch.Word(ref data, position + 2) | ByteSearch.Word(ref data, position + 3));
                for (; candidates != 0; candidates &= candidates - 1)
                {
                    int offset = position + BitOperations.TrailingZeroCount(candidates) / 8;
                    int length = BlockStringLength(d, offset, end);
                    if (length != 0 && AppendBlockString(d, offset + 4, length, eid, elemStrings, chars, ref strings)) return;
                }
            }
        }
        else if (start >= 0 && end <= d.Length && BitConverter.IsLittleEndian && Vector256.IsHardwareAccelerated)
        {
            ref byte data = ref MemoryMarshal.GetReference(d);
            int width = Vector256<byte>.Count;
            for (; position <= limit - width; position += width)
            {
                // The 32-bit length is 2..500. Skip bytes that cannot start that length.
                var low = Vector256.LoadUnsafe(ref data, (nuint)position);
                var second = Vector256.LoadUnsafe(ref data, (nuint)(position + 1));
                var high = Vector256.LoadUnsafe(ref data, (nuint)(position + 2))
                    | Vector256.LoadUnsafe(ref data, (nuint)(position + 3));
                var shortLengths = Vector256.Equals(second, Vector256<byte>.Zero)
                    & Vector256.GreaterThan(low, Vector256.Create((byte)1));
                var longLengths = Vector256.Equals(second, Vector256.Create((byte)1))
                    & Vector256.LessThanOrEqual(low, Vector256.Create((byte)(MaxBlockStringLength - 256)));
                uint candidates = ((shortLengths | longLengths) & Vector256.Equals(high, Vector256<byte>.Zero))
                    .ExtractMostSignificantBits();
                while (candidates != 0)
                {
                    int offset = position + BitOperations.TrailingZeroCount(candidates);
                    int length = BlockStringLength(d, offset, end);
                    if (length != 0 && AppendBlockString(d, offset + 4, length, eid, elemStrings, chars, ref strings)) return;
                    candidates &= candidates - 1;
                }
            }
        }
        else if (start >= 0 && end <= d.Length && BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated)
        {
            ref byte data = ref MemoryMarshal.GetReference(d);
            int width = Vector128<byte>.Count;
            for (; position <= limit - width; position += width)
            {
                // The 32-bit length is 2..500. Skip bytes that cannot start that length.
                var low = Vector128.LoadUnsafe(ref data, (nuint)position);
                var second = Vector128.LoadUnsafe(ref data, (nuint)(position + 1));
                var high = Vector128.LoadUnsafe(ref data, (nuint)(position + 2))
                    | Vector128.LoadUnsafe(ref data, (nuint)(position + 3));
                var shortLengths = Vector128.Equals(second, Vector128<byte>.Zero)
                    & Vector128.GreaterThan(low, Vector128.Create((byte)1));
                var longLengths = Vector128.Equals(second, Vector128.Create((byte)1))
                    & Vector128.LessThanOrEqual(low, Vector128.Create((byte)(MaxBlockStringLength - 256)));
                uint candidates = ((shortLengths | longLengths) & Vector128.Equals(high, Vector128<byte>.Zero))
                    .ExtractMostSignificantBits();
                while (candidates != 0)
                {
                    int offset = position + BitOperations.TrailingZeroCount(candidates);
                    int length = BlockStringLength(d, offset, end);
                    if (length != 0 && AppendBlockString(d, offset + 4, length, eid, elemStrings, chars, ref strings)) return;
                    candidates &= candidates - 1;
                }
            }
        }
        for (; position < limit; position++)
        {
            int length = BlockStringLength(d, position, end);
            if (length != 0 && AppendBlockString(d, position + 4, length, eid, elemStrings, chars, ref strings)) return;
        }
    }

    private static int BlockStringLength(ReadOnlySpan<byte> data, int offset, int end)
    {
        uint length = BitConverter.ToUInt32(data[offset..]);
        return length >= 2 && length <= MaxBlockStringLength && offset + 4 + length * 2 <= end ? (int)length : 0;
    }

    /// <summary>In a file read by its own layout: whether most characters of the UTF-16 <paramref name="text"/> have a high byte no name
    /// has. The bytes of a double (1/3 is 55 55 55 ...) line up as such a string after a small count.</summary>
    private static bool HoldsBytesOfNumbers(ReadOnlySpan<byte> text)
    {
        if (!TfBlockDeserializer.FileViewActive) return false;
        int strange = 0;
        for (int at = 1; at < text.Length; at += 2)
            if (text[at] is not (0x00 or 0x04 or 0xF7 or 0x1B)) strange++;
        return 4 * strange > text.Length;
    }

    private static bool AppendBlockString(ReadOnlySpan<byte> data, int payload, int length, uint eid,
        Dictionary<uint, List<string>> elemStrings, Span<char> chars, ref List<string>? strings)
    {
        int printable = 0;
        for (int index = 0; index < length; index++)
        {
            byte lo = data[payload + index * 2], hi = data[payload + index * 2 + 1];
            // A damaged high byte can still carry printable ASCII.
            if (hi != 0x00 && hi != 0x04 && hi != 0xF7 && hi != 0x1B && (lo < 0x20 || lo > 0x7E)) return false;
            char c = DecodeUtf16Char(lo, hi);
            if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') return false;
            chars[index] = c;
            UnicodeCategory category = char.GetUnicodeCategory(c);
            if (category is <= UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
                or >= UnicodeCategory.ConnectorPunctuation and <= UnicodeCategory.OtherSymbol) printable++;
        }
        if (printable < length * 0.6 || HoldsBytesOfNumbers(data.Slice(payload, 2 * length))) return false;

        ReadOnlySpan<char> value = chars[..length].Trim();
        if (value.Length < 2) return false;
        if (strings == null) elemStrings[eid] = strings = new List<string>();
        foreach (string previous in CollectionsMarshal.AsSpan(strings))
            if (value.SequenceEqual(previous.AsSpan())) return false;
        strings.Add(value.ToString());
        return strings.Count == MaxBlockStrings;
    }

    /// <summary>
    /// Extract the stored sill height of a hosted insert (window/door) from its 0x0702 block.
    /// The block body is a Tf class chain; the 0x08BE segment holds the insert placement:
    /// `[FFFFFFFF][classId:u16=0x08BE][00 x4][sillHeight:double][?:double][hostId:u32]`.
    /// </summary>
    private static void ExtractInsertSillFrom0702Block(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, double>> elemBipDoubles)
    {
        for (int i = start; (i = FindParamSentinel(d, i, end - 30)) >= 0; i++)
        {
            if (LittleEndianBytes.U16(d, i + 4) != TfBlockDeserializer.SignatureTag(0x08BE)) continue;
            if (d[i + 6] != 0 || d[i + 7] != 0 || d[i + 8] != 0 || d[i + 9] != 0) continue;
            double sill = LittleEndianBytes.F64(d, i + 10);
            if (double.IsNaN(sill) || double.IsInfinity(sill) || Math.Abs(sill) > 100_000) continue;
            if (!elemBipDoubles.TryGetValue(eid, out var map))
                elemBipDoubles[eid] = map = new Dictionary<int, double>();
            if (!map.ContainsKey(-1001361))
                map[-1001361] = sill; // INSTANCE_SILL_HEIGHT_PARAM
            return;
        }
    }

    // Extract base element fields from 0xFFFF blocks using elemId as anchor.
    // Layout after elemId: [AssocLevelId:4][FamId:4][UnplacedOwnerId:4][OwnerDBViewId:4]
    //                      [CreatedPhaseId:4][DemolishedPhaseId:4][BaseDesignOptionId:4]
    internal static void ExtractBaseFieldsFromBlock(byte[] d, int start, int end, uint eid,
        Dictionary<uint, BaseElementFields> baseFields)
    {
        if (baseFields.ContainsKey(eid)) return;
        int width = TfBlockDeserializer.FileIdBytes; // of an identifier in the file
        long ownerId = width == 8 ? TfBlockDeserializer.FileSourceId(unchecked((int)eid)) : eid;
        for (int i = start; i + 8 * width <= end; i += 2)
        {
            long storedOwner = width == 8 ? LittleEndianBytes.I64(d, i) : LittleEndianBytes.U32(d, i);
            if (storedOwner != ownerId) continue;
            // A candidate must not allocate keys; the two owner fields must be unset.
            if (!TfBlockDeserializer.TryPeekIdAt(d, i + 3 * width, out int un) || un != -1
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 4 * width, out int ow) || ow != -1
                || !TfBlockDeserializer.TryPeekIdAt(d, i + width, out int lvl)) continue;
            // A large number is no level unless a file of 64-bit identifiers names an element so.
            if (lvl != -1 && (lvl <= 0 || lvl >= 1_000_000 && (width != 8 || !TfBlockDeserializer.IsNamedKey(lvl)))) continue;
            if (!TfBlockDeserializer.TryPeekIdAt(d, i + 2 * width, out int fam)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 5 * width, out int created)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 6 * width, out int demolished)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 7 * width, out int designOption)) continue;
            baseFields[eid] = new BaseElementFields
            {
                AssocLevelId = lvl,
                FamId = fam,
                CreatedPhaseId = created,
                DemolishedPhaseId = demolished,
                BaseDesignOptionId = designOption
            };
            return;
        }
    }

    // Extract wall-specific integer BIP values from 0xFFFF blocks.
    // Uses Tf-serialized field layout: after the anchor pattern
    // [WallAttrId:4][UpToLevelId:4][AnalSurfId:4][AnalTop:4][AnalBot:4][ContFooting:4]
    // the integer BIP fields are at fixed offsets:
    // +24: MullionTdFlags, +28: Version, +32: SubWallGridIdInType,
    // +36: WallStructuralUsage, +40: WallKeyRef, +44: WallCrossSection,
    // +48: IsFlipped(bool), +49: IsStructuralSignificant(bool)
    internal static void ExtractWallIntBipsFromBlock(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, int>> elemBipInts,
        FastMap<uint, ElementRecord> records)
    {
        if (!records.TryGetValue(eid, out var rec) || rec.CategoryId != -2000011) return;

        // The wall of an older release has no cross section: the two flags follow the key reference there.
        bool hasCrossSection = !TfBlockDeserializer.FileViewActive
            || TfBlockDeserializer.SerializationFields(362)?.Any(field => field.Name == "m_wallCrossSection") != false;

        // Search for the anchor pattern:
        // [positive elemId:4][positive elemId or -1:4][-9:4][-12:4][-12:4][-1:4]
        // This is WallAttrId, UpToLevelId, AnalyticalProjectionSurfaceId(-9), AnalyticalTopPlane(-12), AnalyticalBottomPlane(-12), ContFootingId(-1)
        // The six identifiers of the anchor are 8 bytes each in a file of 64-bit identifiers; the fields behind them keep their width.
        int idWidth = TfBlockDeserializer.FileIdBytes;
        int anchorLength = 6 * idWidth;
        for (int i = start; i + 28 + anchorLength <= end; i += 2)
        {
            // Every position of the block is tried, so most of these are no identifiers: one the file has no key for is none of the anchor.
            if (!TfBlockDeserializer.TryPeekIdAt(d, i, out int wallAttrId)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + idWidth, out int upToLevelId)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 2 * idWidth, out int analSurf)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 3 * idWidth, out int analTop)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 4 * idWidth, out int analBot)
                || !TfBlockDeserializer.TryPeekIdAt(d, i + 5 * idWidth, out int contFooting)) continue;

            // Validate anchor: WallAttrId must be a positive element ID,
            // UpToLevelId positive or -1, analytical fields small negatives or -1, ContFooting = -1
            if (wallAttrId <= 0) continue;
            if (upToLevelId == 0) continue;
            // Analytical fields: either -9/-12/-12 (with analytical model) or -1/-1/-1 (without)
            bool analPattern1 = analSurf == -9 && (analTop >= -100 && analTop <= 0) && (analBot >= -100 && analBot <= 0);
            bool analPattern2 = analSurf == -1 && analTop == -1 && analBot == -1;
            if (!analPattern1 && !analPattern2) continue;
            if (contFooting != -1) continue;

            // VWall integer BIP fields are at fixed offsets from the anchor
            int baseOff = i;
            if (baseOff + 26 + anchorLength > end) continue; // need 26 bytes behind the anchor

            int version = LittleEndianBytes.I32(d, baseOff + anchorLength + 4);
            int subWallGridId = LittleEndianBytes.I32(d, baseOff + anchorLength + 8);
            int wallStructUsage = LittleEndianBytes.I32(d, baseOff + anchorLength + 12);
            int wallKeyRef = LittleEndianBytes.I32(d, baseOff + anchorLength + 16);
            int wallCrossSection = hasCrossSection ? LittleEndianBytes.I32(d, baseOff + anchorLength + 20) : 0;
            int flags = baseOff + anchorLength + (hasCrossSection ? 24 : 20);
            bool isFlipped = d[flags] != 0;
            bool isStructSignificant = d[flags + 1] != 0;

            if (wallStructUsage < 0 || wallStructUsage > 10) continue;
            if (wallKeyRef < -1 || wallKeyRef > 20) continue;
            if (wallCrossSection < 0 || wallCrossSection > 10) continue;

            if (!elemBipInts.TryGetValue(eid, out var dict))
                elemBipInts[eid] = dict = new Dictionary<int, int>();

            // WALL_STRUCTURAL_USAGE_PARAM = -1001119
            dict[-1001119] = wallStructUsage;
            // WALL_KEY_REF_PARAM = -1001122
            dict[-1001122] = wallKeyRef;
            // WALL_CROSS_SECTION = -1019100
            if (hasCrossSection) dict[-1019100] = wallCrossSection;
            // WALL_STRUCTURAL_SIGNIFICANT = -1001596
            dict[-1001596] = isStructSignificant ? 1 : 0;

            return;
        }
    }

    // Extract m_roomBounding from HostObj section of 0xFFFF blocks.
    // HostObj fields: m_hostObjMiscData (ref), m_oGeomToElemMap (ref), m_roomBounding (bool)
    // When both refs are null, the pattern is:
    //   [FFFFFFFF:4][0826:2][FFFFFFFF:4][0827:2][roomBounding:1]
    // Class tags: 0x0826 = HostObjMiscData, 0x0827 = GeomToElemMap
    private static void ExtractHostObjBipsFromBlock(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, int>> elemBipInts)
    {
        // ROOM_BOUNDING BIP = -1001007
        const int BIP_ROOM_BOUNDING = -1001007;

        if (elemBipInts.TryGetValue(eid, out var existing) && existing.ContainsKey(BIP_ROOM_BOUNDING))
            return;

        // Scan for the null-ref pattern: FFFFFFFF 2608 FFFFFFFF 2708
        for (int i = start; i + 13 <= end; i++)
        {
            if (LittleEndianBytes.U32(d, i) != 0xFFFFFFFF) continue;
            if (LittleEndianBytes.U16(d, i + 4) != TfBlockDeserializer.SignatureTag(0x0826)) continue;
            if (i + 12 > end) break;
            if (LittleEndianBytes.U32(d, i + 6) != 0xFFFFFFFF) continue;
            if (LittleEndianBytes.U16(d, i + 10) != TfBlockDeserializer.SignatureTag(0x0827)) continue;

            // m_roomBounding is the byte right after the two null refs
            byte roomBounding = d[i + 12];
            if (roomBounding > 1) continue;

            if (!elemBipInts.TryGetValue(eid, out var dict))
                elemBipInts[eid] = dict = new Dictionary<int, int>();
            dict[BIP_ROOM_BOUNDING] = roomBounding;
            return;
        }
    }

    /// <summary>
    /// Extract FamilyInstance transform (Trf) by scanning for a 3x4 matrix pattern.
    /// Trf: 12 doubles column-major [Col0(3d), Col1(3d), Col2(3d), Translation(3d)].
    /// After matrix: SymbolId(i32, positive, valid element ID).
    /// Validation: rotation columns must be orthonormal unit vectors.
    /// </summary>
    public static void ExtractFamilyInstanceTransform(ReadOnlySpan<byte> d, int start, int end, uint eid,
        Dictionary<uint, FamilyInstanceData> familyInstanceTransforms,
        FastMap<uint, ElementRecord>? records = null)
    {
        if (familyInstanceTransforms.ContainsKey(eid)) return;

        const int TRF_BYTES = 96; // 12 doubles
        if (end - start < TRF_BYTES + 4) return;

        // Scan backwards from end - InstanceInfo is near end of record body.
        // Use 2-byte alignment (variable-length fields can cause misalignment).
        int lastStart = end - TRF_BYTES - 4;
        lastStart -= (lastStart - start) % 2;
        for (int i = lastStart; i >= start; i -= 2)
        {
            // Check each column in place. Most offsets fail before the translation
            // is needed. Positive range checks also reject NaNs in any component.
            var trf = MemoryMarshal.Cast<byte, double>(d.Slice(i, TRF_BYTES));
            if (!(Math.Abs(trf[0]) <= 1.01)) continue;

            bool colsOk = true;
            for (int col = 0; col < 3; col++)
            {
                double x = trf[col * 3], y = trf[col * 3 + 1], z = trf[col * 3 + 2];
                double len2 = x * x + y * y + z * z;
                if (!(len2 >= 0.81 && len2 <= 1.21)) { colsOk = false; break; } // ~ 0.9^2 to 1.1^2
            }
            if (!colsOk) continue;

            double dot01 = trf[0] * trf[3] + trf[1] * trf[4] + trf[2] * trf[5];
            double dot02 = trf[0] * trf[6] + trf[1] * trf[7] + trf[2] * trf[8];
            double dot12 = trf[3] * trf[6] + trf[4] * trf[7] + trf[5] * trf[8];
            if (Math.Abs(dot01) > 0.01 || Math.Abs(dot02) > 0.01 || Math.Abs(dot12) > 0.01) continue;

            double tx = trf[9], ty = trf[10], tz = trf[11];
            if (!(Math.Abs(tx) <= 1e6 && Math.Abs(ty) <= 1e6 && Math.Abs(tz) <= 1e6)) continue;

            // Try two layouts:
            // Layout A (column-major 3x4): SymbolId is int32 right after 12 doubles (96 bytes)
            // Layout B (row-major 4x4): 4th row [0,0,0,1] after 12 doubles, then SymbolId after 16 doubles (128 bytes)
            int symbolId = -1;
            bool rowMajor = false;

            // Check Layout B first: see if doubles 12-15 are [0, 0, 0, 1]
            if (i + 128 + 4 <= end)
            {
                double r30 = BitConverter.ToDouble(d[(i + 96)..]);
                double r31 = BitConverter.ToDouble(d[(i + 104)..]);
                double r32 = BitConverter.ToDouble(d[(i + 112)..]);
                double r33 = BitConverter.ToDouble(d[(i + 120)..]);
                if (Math.Abs(r30) < 1e-10 && Math.Abs(r31) < 1e-10 && Math.Abs(r32) < 1e-10 && Math.Abs(r33 - 1.0) < 1e-10)
                {
                    int sid = BitConverter.ToInt32(d[(i + 128)..]);
                    if (sid > 0)
                    {
                        symbolId = sid;
                        rowMajor = true;
                    }
                }
            }

            if (symbolId <= 0 && i + TRF_BYTES + 4 <= end)
            {
                int sid = BitConverter.ToInt32(d[(i + TRF_BYTES)..]);
                if (sid > 0)
                    symbolId = sid;
            }

            if (symbolId <= 0) continue;

            // Validate: SymbolId should be in the element's reference list (if available)
            if (records != null && records.TryGetValue(eid, out var rec) && rec.ReferenceIds is { Length: > 0 } references)
            {
                bool found = false;
                foreach (var r in references)
                    if (r == (uint)symbolId) { found = true; break; }
                if (!found) continue;
            }

            familyInstanceTransforms[eid] = new FamilyInstanceData
            {
                // Convert row-major 4x4 to column-major 3x4 only for the accepted candidate.
                Trf = rowMajor
                    ? [trf[0], trf[4], trf[8], trf[1], trf[5], trf[9],
                        trf[2], trf[6], trf[10], trf[3], trf[7], trf[11]]
                    : trf.ToArray(),
                SymbolId = symbolId,
            };
            return;
        }
    }

    // Extract CurveDriver (wall location curve) from 0xFFFF blocks.
    // The VWallDriver contains a GLine or GArc curve with:
    //   GInfoBlob (16 bytes in Revit 2022; the file's own GInfo layout is used): [Tag:4][ControlCommand:4=0][GStyleElemId:4=-1][Flags:4=0x01080004]
    //   Tag=0 -> GLine, Tag=1 -> GArc
    //   EndParams: [doublex2] (no count field - always exactly 2 for wall curves)
    //   GLine: OriginPoint(3d) + DirectionVector(3d)
    //   GArc:  XDirection(3d) + YDirection(3d) + Radius(double) + Center(3d) + IsFilled(bool)
    internal static void ExtractCurveDriverFromBlock(byte[] d, int start, int end, uint eid,
        Dictionary<uint, List<CurveDriverData>> curveDriverCandidates,
        FastMap<uint, ElementRecord> records)
    {
        if (!records.TryGetValue(eid, out var rec) || rec.CategoryId != -2000011) return;

        // Search for GInfoBlob pattern: Tag=0|1, CtrlCmd=0, GStyleElemId=-1, Flags=0x01080004 (at the offsets the file's GInfo has)
        var gInfo = TfBlockDeserializer.GInfoLayout;
        for (int i = start; i + 64 + gInfo.Size <= end; i++)
        {
            int tag = LittleEndianBytes.I32(d, i + gInfo.Tag);
            if (tag != 0 && tag != 1) continue;
            if (LittleEndianBytes.I32(d, i + gInfo.Control) != 0) continue;
            if (TfBlockDeserializer.ReadIdAt(d, i + gInfo.Category) != -1) continue;

            uint flags = LittleEndianBytes.U32(d, i + gInfo.Flags);
            if (flags != 0x01080004) continue;

            bool isLine = tag == 0;
            bool isArc = tag == 1;

            // EndParams: 2 doubles directly after GInfoBlob (no count field)
            int pos = i + gInfo.Size;
            if (pos + 16 > end) continue;
            double ep0 = LittleEndianBytes.F64(d, pos);
            double ep1 = LittleEndianBytes.F64(d, pos + 8);
            pos += 16;

            if (double.IsNaN(ep0) || double.IsNaN(ep1)) continue;
            if (Math.Abs(ep0) > 1e6 || Math.Abs(ep1) > 1e6) continue;
            if (ep1 <= ep0) continue;

            var cd = new CurveDriverData { EndParams = [ep0, ep1] };

            if (isLine)
            {
                if (pos + 48 > end) continue;
                double ox = LittleEndianBytes.F64(d, pos);
                double oy = LittleEndianBytes.F64(d, pos + 8);
                double oz = LittleEndianBytes.F64(d, pos + 16);
                double dx = LittleEndianBytes.F64(d, pos + 24);
                double dy = LittleEndianBytes.F64(d, pos + 32);
                double dz = LittleEndianBytes.F64(d, pos + 40);

                if (double.IsNaN(ox) || double.IsNaN(oy) || double.IsNaN(oz)) continue;
                if (Math.Abs(ox) > 1e6 || Math.Abs(oy) > 1e6 || Math.Abs(oz) > 1e6) continue;
                double dirLen = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dirLen < 0.9 || dirLen > 1.1) continue;

                cd.IsArc = false;
                cd.OriginPoint = [ox, oy, oz];
                cd.DirectionVector = [dx, dy, dz];
            }
            else
            {
                // XDirection: 3 doubles, YDirection: 3 doubles, Radius: 1 double, Center: 3 doubles, IsFilled: 1 byte
                if (pos + 81 > end) continue;
                double xdx = LittleEndianBytes.F64(d, pos);
                double xdy = LittleEndianBytes.F64(d, pos + 8);
                double xdz = LittleEndianBytes.F64(d, pos + 16);
                double ydx = LittleEndianBytes.F64(d, pos + 24);
                double ydy = LittleEndianBytes.F64(d, pos + 32);
                double ydz = LittleEndianBytes.F64(d, pos + 40);
                double radius = LittleEndianBytes.F64(d, pos + 48);
                double cx = LittleEndianBytes.F64(d, pos + 56);
                double cy = LittleEndianBytes.F64(d, pos + 64);
                double cz = LittleEndianBytes.F64(d, pos + 72);

                double xdLen = Math.Sqrt(xdx * xdx + xdy * xdy + xdz * xdz);
                double ydLen = Math.Sqrt(ydx * ydx + ydy * ydy + ydz * ydz);
                if (xdLen < 0.9 || xdLen > 1.1) continue;
                if (ydLen < 0.9 || ydLen > 1.1) continue;
                if (double.IsNaN(radius) || radius < 0.01 || radius > 1e6) continue;
                if (double.IsNaN(cx) || Math.Abs(cx) > 1e6) continue;
                if (double.IsNaN(cy) || Math.Abs(cy) > 1e6) continue;
                if (double.IsNaN(cz) || Math.Abs(cz) > 1e6) continue;

                cd.IsArc = true;
                cd.XDirection = [xdx, xdy, xdz];
                cd.YDirection = [ydx, ydy, ydz];
                cd.Radius = radius;
                cd.CenterPoint = [cx, cy, cz];
                // For arc, OriginPoint = Center, DirectionVector = XDirection (for compatibility)
                cd.OriginPoint = [cx, cy, cz];
                cd.DirectionVector = [xdx, xdy, xdz];
            }

            if (!curveDriverCandidates.TryGetValue(eid, out var list))
                curveDriverCandidates[eid] = list = new List<CurveDriverData>();
            list.Add(cd);
        }
    }

    // Extract the element name from 0x0725 FamilyType blocks.
    // The first non-autodesk string after the Tf header region (~400 bytes) is the type name.
    private static void ExtractNameFrom0725Block(byte[] d, int start, int end, uint eid,
        Dictionary<uint, string> nativeNames)
    {
        if (nativeNames.ContainsKey(eid)) return;
        // Skip Tf header: first ~400 bytes are class hierarchy fields
        int scanStart = start + Math.Min(400, (end - start) / 3);
        for (int j = scanStart; j + 6 <= end; j++)
        {
            uint sLen = LittleEndianBytes.U32(d, j);
            if (sLen < 2 || sLen > 200 || j + 4 + (int)sLen * 2 > end) continue;
            bool valid = true;
            int printable = 0;
            for (int k = 0; k < (int)sLen && valid; k++)
            {
                byte lo = d[j + 4 + k * 2], hi = d[j + 4 + k * 2 + 1];
                if (hi != 0x00 && hi != 0x04 && hi != 0xF7 && hi != 0x1B && (lo < 0x20 || lo > 0x7E))
                { valid = false; break; }
                char c = StringScanner.DecodeUtf16Char(lo, hi);
                if (c < 0x20 && c != '\t') { valid = false; break; }
                if (char.IsLetterOrDigit(c) || char.IsPunctuation(c) || char.IsSymbol(c)) printable++;
            }
            if (!valid || printable < sLen * 0.6 || HoldsBytesOfNumbers(d.AsSpan(j + 4, (int)sLen * 2))) continue;
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < (int)sLen; k++)
                sb.Append(StringScanner.DecodeUtf16Char(d[j + 4 + k * 2], d[j + 4 + k * 2 + 1]));
            string str = sb.ToString().Trim();
            if (str.StartsWith("autodesk.")) continue; // skip ForgeTypeId strings
            if (!StringScanner.IsValidElementName(str)) continue;
            nativeNames[eid] = str;
            return;
        }
    }

    /// <summary>Scan a 0xFFFF block for family-symbol type-level param value entries.
    /// Pattern: `[type=4:u32][marker=1:u16][zeros:8][double:8][FFFFFFFF:4][paramKey:4]`.
    /// A relaxed scan is used: find every `FFFFFFFF` followed by a plausible paramKey, then
    /// read the 8 bytes just before the sentinel as a double. Garbage is filtered out by requiring
    /// the double to be a finite real number in a sensible range.</summary>
    private static void ExtractFamilySymbolDoubles(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<uint, double>> resultByEid)
    {
        for (int i = start; (i = FindParamSentinel(d, i, end - 8)) >= 0; i++)
        {
            uint paramKey = LittleEndianBytes.U32(d, i + 4);
            // Plausible project param def ID range
            if (paramKey < 200 || paramKey > int.MaxValue) continue;
            // BIP (negative) values would have all 4 high bytes 0xFF - exclude
            if ((paramKey & 0xFF000000) == 0xFF000000) continue;
            if (i < start + 8) continue;
            double dv = LittleEndianBytes.F64(d, i - 8);
            if (double.IsNaN(dv) || double.IsInfinity(dv)) continue;
            double ad = Math.Abs(dv);
            if (ad != 0 && (ad < 1e-12 || ad > 1e9)) continue;
            // Skip values that look like packed int data - high u32 must be a reasonable double sign/exponent
            if (ad == 0)
            {
                // For zero values, require explicit "all zeros" preceding 8 bytes
                bool allZero = true;
                for (int k = 0; k < 8; k++) if (d[i-8+k] != 0) { allZero = false; break; }
                if (!allZero) continue;
            }

            if (!resultByEid.TryGetValue(eid, out var map))
                resultByEid[eid] = map = new Dictionary<uint, double>();
            // Prefer first occurrence per (eid, paramKey)
            map.TryAdd(paramKey, dv);
        }
    }

    /// <summary>Scan a 0x0725 family-symbol block for ElementId-valued type-level params.
    /// Pattern in a family symbol block:
    ///   `[zeros>=8][elemId:4][projKey:4][zeros>=12][FFFFFFFF][marker:4]`
    /// where elemId is a real project element (Material, FamilyType, Level) and projKey is
    /// the project param def ID that should receive that ElementId as its value.</summary>
    private static void ExtractFamilySymbolElemIdPairs(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, int>> resultByEid)
    {
        // Walk 4-byte aligned positions; check for two consecutive uint32s, each plausibly
        // a project elem-id, preceded by >=8 zero bytes and followed by >=12 zero bytes + FFFFFFFF.
        for (int i = start + 8; i + 24 <= end; i += 2)
        {
            if (LittleEndianBytes.U64(d, i - 8) != 0) continue;

            int v1 = LittleEndianBytes.I32(d, i);
            int v2 = LittleEndianBytes.I32(d, i + 4);
            if (v1 < 200) continue;
            if (v2 < 200) continue;
            if (v2 < 100_000) continue;

            if (LittleEndianBytes.U64(d, i + 8) != 0
                || FindParamSentinel(d, i + 16, Math.Min(i + 27, end - 4)) < 0) continue;

            if (!resultByEid.TryGetValue(eid, out var map))
                resultByEid[eid] = map = new Dictionary<int, int>();
            map.TryAdd(v2, v1);
        }
    }

    /// <summary>Scan a 0x0725 family-symbol block for type-level INTEGER parameter entries.
    /// Pattern: `[FFFFFFFF][paramKey:i32][value:i32][marker:u32=1][padding][FFFFFFFF][typeMarker:2]`.
    /// The value is the 4 bytes AFTER the param key (unlike doubles where value is BEFORE
    /// the sentinel). The next FFFFFFFF marks the end of the entry.</summary>
    private static void ExtractFamilySymbolInts(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, int>> resultByEid)
    {
        for (int i = start; (i = FindParamSentinel(d, i, end - 18)) >= 0; i++)
        {
            int paramKey = LittleEndianBytes.I32(d, i + 4);
            // Require LARGER threshold than for strings/doubles to avoid matching the inner sentinel
            // of string entries (where i+4 is the "typeMarker" like 0x0EB6 = 3766).
            bool isPositive = paramKey > 100_000;
            bool isBip = paramKey > -2_000_000 && paramKey < -100;
            if (!isPositive && !isBip) continue;

            // Value at i+8, marker u32 = 1 at i+12. Verify marker.
            uint marker = LittleEndianBytes.U32(d, i + 12);
            if (marker != 1) continue;

            int value = LittleEndianBytes.I32(d, i + 8);
            if (Math.Abs(value) > 100_000_000) continue;
            if (d[i+16] != 0 || d[i+17] != 0) continue;

            if (!resultByEid.TryGetValue(eid, out var map))
                resultByEid[eid] = map = new Dictionary<int, int>();
            map.TryAdd(paramKey, value);
        }
    }

    /// <summary>Scan a 0x0725 family-symbol block for type-level string parameter entries.
    /// Pattern of R22 family params:
    ///   `[slen:u32][string:slen*2 UTF-16LE][FFFFFFFF][typeMarker:4 = 0x0EB6][zeros:6+][FFFFFFFF][paramKey:4]`
    /// The string is followed by an inner sentinel + type-marker (0x0EB6 for strings) and trailing
    /// zeros before the outer FFFFFFFF + paramKey. We accept the outer sentinel and walk back through
    /// the typeMarker region to find the slen-prefixed string.</summary>
    internal static void ExtractFamilySymbolStrings(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, string>> resultByEid)
    {
        for (int i = start; (i = FindParamSentinel(d, i, end - 8)) >= 0; i++)
        {
            int paramKey = LittleEndianBytes.I32(d, i + 4);
            // Plausible param key: positive user param or a built-in one. Other negative numbers here
            // head data type ids (autodesk.spec...), not values.
            bool isPositive = paramKey > 200;
            bool isBip = paramKey < -100 && Lookup.BipNames.Lookup.ContainsKey(paramKey);
            if (!isPositive && !isBip) continue;

            // Walk back looking for the inner FFFFFFFF that separates the string from the outer
            // sentinel. Search within 30 bytes back (typical type-marker + zeros = 14 bytes).
            // The -1 of a 64-bit file has eight bytes, and its first half is not another one.
            int innerSentinel = FindParamSentinel(d, Math.Max(start, i - 30), TfBlockDeserializer.FileIdBytes == 8 ? i - 12 : i - 4);
            if (innerSentinel < 0) continue;
            int strEnd = innerSentinel;
            // Try slen values; require slen u32 at (strEnd - slen*2 - 4)
            for (int slen = 1; slen <= 300; slen++)
            {
                int strStart = strEnd - slen * 2;
                int slenPos = strStart - 4;
                if (slenPos < start) break;
                if (LittleEndianBytes.U32(d, slenPos) != (uint)slen) continue;
                bool valid = true;
                for (int k = 0; k < slen && valid; k++)
                {
                    byte lo = d[strStart + k * 2], hi = d[strStart + k * 2 + 1];
                    if (hi != 0x00 && hi != 0x04 && hi != 0xF7 && hi != 0x1B && (lo < 0x20 || lo > 0x7E))
                    { valid = false; break; }
                    char c = DecodeUtf16Char(lo, hi);
                    if (c < 0x20 && c != '\t' && c != '\r' && c != '\n') { valid = false; break; }
                }
                if (!valid) continue;
                // Reject empty strings; not useful as type defaults
                if (slen == 0) continue;

                var sb = new StringBuilder();
                for (int k = 0; k < slen; k++)
                    sb.Append(DecodeUtf16Char(d[strStart + k * 2], d[strStart + k * 2 + 1]));
                string s = sb.ToString();
                if (!resultByEid.TryGetValue(eid, out var map))
                    resultByEid[eid] = map = new Dictionary<int, string>();
                map.TryAdd(paramKey, s);
                break;
            }
        }
    }

    /// <summary>Extract the family parameter mapping table AND type-level values from a 0x0725
    /// (FamilyType) block.
    ///
    /// The block contains chains of entries laid out as:
    ///   [FFFFFFFF:4][binKey:4][zeros:4][marker:u16 at +12][slen:u16 at +14][padding to 18]
    ///   [string:slen*2 bytes if slen>0]
    ///   trailing bytes - may contain a trailing 8-byte double right before the next sentinel
    /// Each entry is normally 30 bytes when slen=0; with a string it's larger.
    /// Entries with marker == 1 are user parameter slots.
    ///
    /// Returns:
    ///   * map: binKey -> projParamId (next-entry chain rule)
    ///   * typeValues: projParamId -> string or double (the entry's payload, if any)</summary>
    private static (Dictionary<uint, uint> map, Dictionary<uint, object> typeValues)
        ExtractFamilyParamMapAndValues(byte[] d, int start, int end)
    {
        var map = new Dictionary<uint, uint>();
        var typeValues = new Dictionary<uint, object>();
        var allEntries = new List<(int offset, int entryLen, uint binKey, ushort marker, ushort slen, string? str)>();

        int pos = start;
        while ((pos = FindParamSentinel(d, pos, end - 18)) >= 0)
        {
            // Validate basic shape: 4 zeros at +8-11
            bool zerosOk = true;
            for (int z = 0; z < 4 && zerosOk; z++) if (d[pos + 8 + z] != 0) zerosOk = false;
            if (!zerosOk) { pos++; continue; }
            int chainStart = pos;
            int chainStartIndex = allEntries.Count;
            int chainLen = 0;
            while (pos + 18 <= end && LittleEndianBytes.U32(d, pos) == 0xFFFFFFFF)
            {
                uint binKey = LittleEndianBytes.U32(d, pos + 4);
                bool zo = true;
                for (int z = 0; z < 4 && zo; z++) if (d[pos + 8 + z] != 0) zo = false;
                if (!zo) break;
                ushort marker = LittleEndianBytes.U16(d, pos + 12);
                ushort slen = LittleEndianBytes.U16(d, pos + 14);
                int strBytes = slen > 0 && slen < 2000 && pos + 18 + slen * 2 <= end ? slen * 2 : 0;
                string? str = null;
                if (strBytes > 0)
                {
                    var sb = new StringBuilder();
                    bool valid = true;
                    for (int k = 0; k < slen; k++)
                    {
                        byte lo = d[pos + 18 + k * 2], hi = d[pos + 18 + k * 2 + 1];
                        if (hi != 0x00 && hi != 0x04 && hi != 0xF7 && hi != 0x1B && (lo < 0x20 || lo > 0x7E))
                        { valid = false; break; }
                        sb.Append(DecodeUtf16Char(lo, hi));
                    }
                    if (valid) str = sb.ToString();
                }
                // Entry length: at least 30 bytes (slen=0 case), else 18 + strBytes rounded up to 30 minimum
                int entryLen = Math.Max(30, 18 + strBytes);
                allEntries.Add((pos, entryLen, binKey, marker, slen, str));
                pos += entryLen;
                chainLen++;
                while (pos < end && d[pos] == 0) pos++;
            }
            if (chainLen < 3)
            {
                // False-positive chain - roll back
                allEntries.RemoveRange(chainStartIndex, chainLen);
                pos = chainStart + 1;
            }
        }

        var filtered = allEntries.Where(e => e.marker == 1).ToList();
        for (int i = 0; i < filtered.Count - 1; i++)
        {
            uint binKey = filtered[i].binKey;
            uint projKey = filtered[i + 1].binKey;
            if (binKey > 0 && projKey > 0
                && !map.ContainsKey(binKey))
            {
                map[binKey] = projKey;
            }

            // The value is associated with the entry's own binKey, which itself maps via the chain to the project key;
            // the chain rule for 0x725 values differs from 0x702. Here the value is stored under binKey and
            // resolved to projKey when propagating to instances.
            object? value = null;
            if (!string.IsNullOrEmpty(filtered[i].str))
                value = filtered[i].str!;
            else
            {
                int nextOff = (i + 1 < filtered.Count) ? filtered[i + 1].offset : -1;
                if (nextOff >= 8)
                {
                    double dv = LittleEndianBytes.F64(d, nextOff - 8);
                    if (dv != 0 && !double.IsNaN(dv) && !double.IsInfinity(dv)
                        && Math.Abs(dv) < 1e12 && Math.Abs(dv) > 1e-20)
                        value = dv;
                }
            }
            if (value != null && !typeValues.ContainsKey(binKey))
                typeValues[binKey] = value;
        }
        return (map, typeValues);
    }

    /// <summary>Returns the last structurally valid length-prefixed element name in one
    /// block payload. Callers must retain the owning block's provenance separately; the
    /// aggregate ElemStrings collection cannot confirm which block supplied a string.</summary>
    internal static string? ExtractTerminalElementName(
        byte[] data, int start, int end)
    {
        string? terminalName = null;
        for (int offset = start; offset + 6 <= end; offset++)
        {
            if (TryReadElementName(
                data, offset, end, out string? name,
                allowHostObjectTypeName: true))
                terminalName = name;
        }
        return terminalName;
    }

    // In the block data, scan for the first string that passes IsValidElementName.
    private static void ExtractNameFromBlock(byte[] d, int start, int end, uint eid,
        Dictionary<uint, string> nativeNames)
    {
        if (nativeNames.ContainsKey(eid)) return;
        for (int j = start; j + 6 <= end; j++)
        {
            if (!TryReadElementName(d, j, end, out string? name)) continue;
            nativeNames[eid] = name;
            return;
        }
    }

    private static bool TryReadElementName(
        byte[] data, int offset, int end, out string name,
        bool allowHostObjectTypeName = false)
    {
        name = string.Empty;
        uint stringLength = LittleEndianBytes.U32(data, offset);
        if (stringLength < 3 || stringLength > 300
            || offset + 4L + stringLength * 2L > end)
            return false;

        bool valid = true;
        int printable = 0;
        for (int index = 0; index < (int)stringLength && valid; index++)
        {
            byte low = data[offset + 4 + index * 2];
            byte high = data[offset + 4 + index * 2 + 1];
            if (high != 0x00 && high != 0x04
                && high != 0xF7 && high != 0x1B
                && (low < 0x20 || low > 0x7E))
            {
                valid = false;
                break;
            }
            char character = StringScanner.DecodeUtf16Char(low, high);
            if (character < 0x20 && character != '\t')
            {
                valid = false;
                break;
            }
            if (char.IsLetterOrDigit(character)
                || char.IsPunctuation(character)
                || char.IsSymbol(character))
                printable++;
        }
        if (!valid || printable < stringLength * 0.6
            || HoldsBytesOfNumbers(data.AsSpan(offset + 4, (int)stringLength * 2)))
            return false;

        var builder = new System.Text.StringBuilder((int)stringLength);
        for (int index = 0; index < (int)stringLength; index++)
            builder.Append(StringScanner.DecodeUtf16Char(
                data[offset + 4 + index * 2],
                data[offset + 4 + index * 2 + 1]));
        string candidate = builder.ToString().Trim();
        if (!(allowHostObjectTypeName
                ? StringScanner.IsValidHostObjectTypeName(candidate)
                : StringScanner.IsValidElementName(candidate)))
            return false;
        name = candidate;
        return true;
    }

    // Extract key->double pairs from blocks with classIdx high word = 0xFFFF.
    // Format: [double:8][key:i32] at stride 12 -- value PRECEDES the key.
    // Starting at first known negative BIP key, read value from 8 bytes before each key.
    private static void ExtractBipDoublesFromBlock(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, double>> bipDoubles, HashSet<uint>? knownIds = null)
    {
        for (int i = start; i + 4 <= end; i += 2) // scan at 2-byte alignment (Tf data may not be 4-aligned)
        {
            int key = LittleEndianBytes.I32(d, i);
            // Valid BIP range: negative, not -1, within known BIP range
            if (key >= -1 || key < -2_000_000 || !BipHelpers.IsPossibleBipKey(key)) continue;

            if (!bipDoubles.TryGetValue(eid, out var dict))
                bipDoubles[eid] = dict = new Dictionary<int, double>();

            for (int p = i; p + 4 <= end; p += 12)
            {
                int k = LittleEndianBytes.I32(d, p);
                if (k == 0 || k == -1) break;
                // Value is 8 bytes BEFORE the key
                if (p - 8 >= start)
                {
                    double v = LittleEndianBytes.F64(d, p - 8);
                    if (!double.IsNaN(v) && !double.IsInfinity(v)
                        && (v == 0 || (Math.Abs(v) >= 1e-15 && Math.Abs(v) <= 1e9)))
                    {
                        if (k < 0 && BipHelpers.IsPossibleBipKey(k))
                            dict[k] = v;
                        else if (k > 100 && knownIds != null && knownIds.Contains((uint)k))
                            dict[k] = v; // user param double
                    }
                }
            }
            break;
        }
    }

    // 0x702 block: user param values (strings + doubles)
    // Mixed entry types, all preceded by [FF FF FF FF:4][paramDefId:4]:
    //   String: [FF FF FF FF:4][paramDefId:4][zeros:6][slen:2][zeros:2][string:slen*2 UTF-16LE]
    //   Double: [double:8][FF FF FF FF:4][paramDefId:4] (value BEFORE sentinel, 8 bytes back)
    //   Null:   [zeros:8][FF FF FF FF:4][paramDefId:4]
    private static void ExtractParamValuesFrom0702Block(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<uint, string>> elemParamStrings,
        Dictionary<uint, Dictionary<int, double>> elemParamDoubles,
        HashSet<string> texts)
    {
        // Each entry is laid out as:
        //   [FFFFFFFF:4][binParamKey:4][zeros:4][marker:u16][slen:u16][padding][string:slen*2]
        // The 8 bytes just BEFORE an entry's sentinel are the trailing double value for THAT
        // entry (slen=0 case). I.e. the entry's "tail" doubles are stored at the boundary
        // overlapping with the previous entry's padding.
        for (int i = start; (i = FindParamSentinel(d, i, end - 18)) >= 0; i++)
        {
            uint paramDefId = LittleEndianBytes.U32(d, i + 4);
            // Structural validation: paramKey followed by 6 zeros, then 2-byte slen, then padding.
            // (The 0x702 block does NOT carry the 0x725-style marker byte - these 6 bytes are zero.)
            if (paramDefId == 0 || paramDefId == 0xFFFFFFFF || paramDefId > 100_000_000) continue;
            bool headerValid = true;
            for (int z = 0; z < 6 && headerValid; z++) if (d[i + 8 + z] != 0) headerValid = false;
            if (!headerValid) continue;

            // Trailing double for THIS entry: 8 bytes just before the sentinel
            if (i >= start + 8)
            {
                double dv = LittleEndianBytes.F64(d, i - 8);
                if (dv != 0 && !double.IsNaN(dv) && !double.IsInfinity(dv)
                    && Math.Abs(dv) < 1e12 && Math.Abs(dv) > 1e-20)
                {
                    if (!elemParamDoubles.TryGetValue(eid, out var dblDict))
                        elemParamDoubles[eid] = dblDict = new Dictionary<int, double>();
                    dblDict[(int)paramDefId] = dv;
                }
            }

            ushort slen = LittleEndianBytes.U16(d, i + 14);
            if (slen > 0 && slen < 2000 && i + 18 + slen * 2 <= end)
            {
                var sb = new StringBuilder();
                bool valid = true;
                for (int k = 0; k < slen; k++)
                {
                    byte lo = d[i + 18 + k * 2], hi = d[i + 18 + k * 2 + 1];
                    if (hi != 0x00 && hi != 0x04 && hi != 0xF7 && hi != 0x1B && (lo < 0x20 || lo > 0x7E))
                    { valid = false; break; }
                    sb.Append(DecodeUtf16Char(lo, hi));
                }
                if (valid && sb.Length > 0)
                {
                    if (!elemParamStrings.TryGetValue(eid, out var strDict))
                        elemParamStrings[eid] = strDict = new Dictionary<uint, string>();
                    string text = sb.ToString();
                    if (texts.TryGetValue(text, out string? known)) text = known;
                    else texts.Add(text);
                    strDict[paramDefId] = text;
                }
                i += 17 + slen * 2;
                continue;
            }
            // slen=0 entries are NOT added here - Revit may interpret them as 0 (Integer/Bool/Double)
            // depending on the param def's spec, not "". Let PropagateChainPlaceholders add them
            // later with type inference (it has access to ForgeParamDefs by then).
            i += 7;
        }
    }

    private static int FindParamSentinel(byte[] data, int start, int lastStart)
    {
        if (start > lastStart) return -1;
        int offset = data.AsSpan(start, lastStart - start + 4).IndexOf((ReadOnlySpan<byte>)[0xFF, 0xFF, 0xFF, 0xFF]);
        return offset < 0 ? -1 : start + offset;
    }

    // Extract BIP ElementId values from 0x702 block's BIP section.
    // The BIP section precedes user param entries. It contains sentinel-delimited entries.
    // Key patterns:
    //   - [FFFFFFFF][elemId:4][20+ xFF] = ELEM_TYPE_PARAM (unique long FF gap)
    //   - Earlier sentinels contain other ElementId BIP values in order matching body entries
    private static void ExtractBipIntsFrom0702Block(byte[] d, int start, int end, uint eid,
        HashSet<uint> elemSet,
        Dictionary<uint, Dictionary<int, int>> elemBipInts,
        FastMap<uint, ElementRecord> records)
    {
        if (!records.TryGetValue(eid, out var rec)) return;
        var body = rec.Body.Span;
        int mp = FindParentsMarkerInBody(rec);
        if (mp < 0) return;

        // Collect ElementId BIP keys from body entries (ft=4, negative key, ElementId storage type)
        var elementIdBips = new List<int>();
        for (int p = 2; p + 14 <= mp; p += 14)
        {
            int k = BitConverter.ToInt32(body.Slice(p + 4));
            ushort ft = BitConverter.ToUInt16(body.Slice(p + 8));
            if (ft != 4 || k >= -1 || k < -2_000_000) continue;
            if (!BipNames.Lookup.TryGetValue(k, out string? nm)) continue;
            if (BipHelpers.BipStorageType(nm) == StorageType.ElementId)
                elementIdBips.Add(k);
        }
        if (elementIdBips.Count == 0) return;

        if (!elemBipInts.TryGetValue(eid, out var intDict))
            elemBipInts[eid] = intDict = new Dictionary<int, int>();

        // Extract sentinel values from BIP section (scan until long FF gap = ELEM_TYPE_PARAM)
        // Sentinel pattern: [FFFFFFFF+][value:4] -- the value after each FF run
        var sentinelValues = new List<(int val, bool inElemSet)>();
        for (int i = start; (i = FindParamSentinel(d, i, end - 9)) >= 0; i++)
        {
            int ffEnd = i + 4;
            while (ffEnd < end && d[ffEnd] == 0xFF) ffEnd++;
            if (ffEnd + 4 > end) break;
            uint val = LittleEndianBytes.U32(d, ffEnd);

            if (val > 0)
            {
                int afterVal = ffEnd + 4;
                int ffCount = 0;
                while (afterVal + ffCount < end && d[afterVal + ffCount] == 0xFF)
                    ffCount++;
                if (ffCount >= 20 && elemSet.Contains(val))
                {
                    // Long FF gap after value -> ELEM_TYPE_PARAM
                    intDict[-1002050] = (int)val;
                    break;
                }
                sentinelValues.Add(((int)val, elemSet.Contains(val)));
            }
            i = ffEnd - 1;
        }

        // Map sentinel values to BIPs where we can identify them:
        // - FAMILY_LEVEL_PARAM: sentinel value that is a known Level element
        // - ELEM_FAMILY_AND_TYPE_PARAM: same as ELEM_TYPE_PARAM for most elements
        // - Other sentinels: store as-is if they're valid element IDs
        bool hasFamilyLevel = elementIdBips.Contains(-1001352);
        if (hasFamilyLevel)
        {
            // FAMILY_LEVEL_PARAM: among the sentinel values in elemSet, the one that is not a link/file reference
            // and has a small id (levels are typically created early) is taken as the level.
            foreach (var (sv, inSet) in sentinelValues)
            {
                if (!inSet) continue;
                if (sv < 10000 && !intDict.ContainsKey(-1001352))
                    intDict[-1001352] = sv;
            }
        }

        // ELEM_FAMILY_AND_TYPE_PARAM is typically same as ELEM_TYPE_PARAM
        if (intDict.ContainsKey(-1002050) && elementIdBips.Contains(-1002052))
            intDict[-1002052] = intDict[-1002050];
    }

    /// <summary>Extract ForgeId -> spec type mapping from 0x0B3A family parameter definition blocks.
    /// Each block contains a "autodesk.parameter.*" ForgeId and a "autodesk.spec.*" spec type.</summary>
    private static void ExtractForgeParamSpec(byte[] d, int start, int end, Dictionary<string, string> paramSpecs)
    {
        string? forgeId = null, specType = null;
        for (int j = start; j + 6 <= end; j++)
        {
            uint sLen = LittleEndianBytes.U32(d, j);
            if (sLen < 10 || sLen > 300 || j + 4 + (int)sLen * 2 > end) continue;
            bool valid = true;
            for (int k = 0; k < (int)sLen && valid; k++)
            {
                byte hi = d[j + 4 + k * 2 + 1];
                if (hi > 0x04 && hi != 0xF7) valid = false;
            }
            if (!valid) continue;
            string s = Encoding.Unicode.GetString(d, j + 4, (int)sLen * 2);
            if (s.StartsWith("autodesk.parameter."))
                forgeId = s;
            else if (s.StartsWith("autodesk.spec."))
                specType = s;
            if (forgeId != null && specType != null)
            {
                paramSpecs.TryAdd(forgeId, specType);
                break;
            }
            j += 3 + (int)sLen * 2;
        }
    }

    /// <summary>Extract ForgeTypeId Spec Registry from 0x0FBD blocks.
    /// Scans for consecutive UTF-16LE strings grouped as (spec, symbol, unit) triples
    /// with a conversion factor double after each unit string.</summary>
    private static void ExtractForgeSpecRegistry(byte[] d, int start, int end, Dictionary<string, ForgeSpecEntry> registry)
    {
        // Scan for length-prefixed UTF-16LE strings containing dots (ForgeTypeId URNs)
        var allStrings = new List<(int offset, string value)>();
        for (int j = start; j + 6 <= end; j++)
        {
            uint sLen = LittleEndianBytes.U32(d, j);
            if (sLen < 3 || sLen > 500 || j + 4 + (int)sLen * 2 > end) continue;
            bool valid = true;
            for (int k = 0; k < (int)sLen && valid; k++)
            {
                byte lo = d[j + 4 + k * 2], hi = d[j + 4 + k * 2 + 1];
                if (hi > 0x04 && hi != 0xF7) valid = false;
                if (hi == 0 && lo < 0x20 && lo != 0x09) valid = false;
            }
            if (!valid) continue;
            string s = Encoding.Unicode.GetString(d, j + 4, (int)sLen * 2);
            if (s.Length >= 3 && s.Contains('.'))
            {
                allStrings.Add((j, s));
                j += 3 + (int)sLen * 2;
            }
        }

        // Group into triples: spec -> symbol -> unit, with re-sync on misalignment
        for (int i = 0; i < allStrings.Count - 2; i += 3)
        {
            var (off0, spec) = allStrings[i];
            var (_, symbol) = allStrings[i + 1];
            var (off2, unit) = allStrings[i + 2];

            if (!spec.StartsWith("autodesk."))
                continue;
            // Re-sync if grouping is off
            if (spec.Contains("unit.symbol:") || spec.Contains("unit.unit:"))
            { i -= 2; continue; }

            // Validate triple: symbol must be unit.symbol:*, unit must be unit.unit:*
            if (!symbol.Contains("unit.symbol:") || !unit.Contains("unit.unit:"))
                continue; // Malformed triple (missing symbol or unit), skip

            double factor = 0;
            int afterUnit = off2 + 4 + unit.Length * 2;
            if (afterUnit + 8 <= end)
                factor = LittleEndianBytes.F64(d, afterUnit);

            registry.TryAdd(spec, new ForgeSpecEntry(symbol, unit, factor));
        }
    }

    internal const int MaxDimensionPoints = 64;

    /// <summary>
    /// Decode a dimension/constraint reference block (0x091F or 0x009D) into ordered
    /// reference points. The element id is embedded at data offset 0x24, followed by null
    /// references, then a 0xFFFFFFFC (-4) marker. A u32 point count sits 7 bytes after the
    /// marker; the reference-point list (that many consecutive [x,y,z] f64 triples in feet,
    /// world coords) begins at marker+11. Consecutive points form measured segments;
    /// coincident points (zero-length segments) indicate alignment/lock constraints.
    /// With <paramref name="shared"/> the dimensions of a count share one object without coordinates.
    /// </summary>
    internal static void ExtractDimensionData(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Model.DimensionData> dims, Model.DimensionData?[]? shared = null)
    {
        int len = end - start;
        if (len < 0x30) return;

        // Locate the -4 (0xFFFFFFFC) marker that precedes the point list.
        int mk = -1;
        for (int i = start + 0x24; i + 4 <= end; i++)
        {
            if (d[i] == 0xFC && d[i + 1] == 0xFF && d[i + 2] == 0xFF && d[i + 3] == 0xFF) { mk = i; break; }
        }
        // The marker is an element id (-1 minus 3), as wide as the file's identifiers; three bytes and the count follow it.
        int idBytes = TfBlockDeserializer.IdWidthOfFile;
        if (mk < 0 || mk + 7 + idBytes > end) return;

        uint count = LittleEndianBytes.U32(d, mk + 3 + idBytes);
        if (count < 2 || count > MaxDimensionPoints) return;

        int o = mk + 7 + idBytes; // point list begins 11 bytes after the marker (15 for 64-bit identifiers)
        var pts = new List<double[]>();
        for (int i = 0; i < count && o + 24 <= end; i++, o += 24)
        {
            double x = LittleEndianBytes.F64(d, o);
            double y = LittleEndianBytes.F64(d, o + 8);
            double z = LittleEndianBytes.F64(d, o + 16);
            bool valid = !double.IsNaN(x) && !double.IsNaN(y) && !double.IsNaN(z)
                && Math.Abs(x) < 1e4 && Math.Abs(y) < 1e4 && Math.Abs(z) < 1e4;
            if (!valid) break;
            pts.Add(new[] { x, y, z });
        }
        if (pts.Count < 2) return;
        if (shared != null)
        {
            dims[eid] = shared[pts.Count] ??= new()
            {
                Points = [.. pts.Select(_ => new double[3])], Segments = [.. pts.Skip(1).Select(_ => 0.0)],
            };
            return;
        }

        var data = new Model.DimensionData { Points = pts };
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i][0] - pts[i - 1][0];
            double dy = pts[i][1] - pts[i - 1][1];
            double dz = pts[i][2] - pts[i - 1][2];
            data.Segments.Add(Math.Sqrt(dx * dx + dy * dy + dz * dz));
        }
        data.Value = data.Segments.Count > 0 ? data.Segments[0] : 0;
        dims[eid] = data;
    }

    private static readonly byte[] SketchCurveFlags = BitConverter.GetBytes(0x01080004u);

    // Target markers can describe overlapping ranges. Keep one bounded window and
    // borrow its bytes only until the next visit. Each decoder still gets its own end.
    internal sealed class CurveWindow
    {
        private byte[] buffer = [];
        private PartitionChunks.WindowSource? source;
        private long start;
        private int filled;
        private bool hasFlags;

        internal (byte[] Data, int Offset, bool MayHaveSketch) Read(PartitionChunks.WindowSource input, long position, int length)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(length, PartitionChunks.Backing.CacheLimit);
            if (input != source || position < start || position > start + filled || position - start > buffer.Length - length)
            {
                if (buffer.Length < length)
                    buffer = new byte[BitOperations.RoundUpToPowerOf2((uint)length)];
                source = input;
                start = position;
                filled = 0;
                hasFlags = false;
            }
            int offset = (int)(position - start);
            int end = offset + length;
            if (end > filled)
            {
                input.Read(start + filled, buffer.AsSpan(filled, end - filled));
                // A flag can straddle the old end. Its absence rules out only the
                // sketch, never the independent schema-based curve.
                int from = Math.Max(0, filled - (SketchCurveFlags.Length - 1));
                if (!hasFlags) hasFlags = buffer.AsSpan(from, end - from).IndexOf(SketchCurveFlags) >= 0;
                filled = end;
            }
            return (buffer, offset, hasFlags);
        }
    }

    /// <summary>
    /// Decode an OST_SketchLines (0x0346) curve. Sketch lines store their geometry in the
    /// same GInfoBlob form as wall location curves: a 16-byte header
    /// [Tag:i32 (0=GLine, 1=GArc)][CtrlCmd:i32=0][GStyleElemId:i32=-1][Flags:u32=0x01080004],
    /// then 2 endParam doubles, then GLine = origin(3 f64) + unit direction(3 f64), or
    /// GArc = xDir(3) + yDir(3) + radius(1) + center(3). Coordinates are world feet.
    /// Result is stored as a <see cref="Model.LocationCurve"/> (start/end for lines,
    /// center/radius/endpoints for arcs).
    /// </summary>
    internal static void ExtractSketchCurve(byte[] d, int start, int end, uint eid,
        Dictionary<uint, Model.LocationCurve> sketchCurves,
        Dictionary<uint, int>? detailStyles = null, DirectionVector.Pool? directions = null)
    {
        var gInfo = TfBlockDeserializer.GInfoLayout;
        for (int i = start; i + gInfo.Size <= end; i++)
        {
            int skip = d.AsSpan(i + gInfo.Flags, end - i - gInfo.Flags).IndexOf(SketchCurveFlags);
            if (skip < 0) return;
            i += skip;
            if (i + gInfo.Size > end) return;
            int tag = LittleEndianBytes.I32(d, i + gInfo.Tag);
            if (tag != 0 && tag != 1) continue;
            if (LittleEndianBytes.I32(d, i + gInfo.Control) != 0) continue;             // CtrlCmd
            // GStyleElemId: -1 for sketch curves; a real line-style element id for
            // detail/model lines (which reuse the same GInfoBlob encoding).
            int gStyle = TfBlockDeserializer.ReadIdAt(d, i + gInfo.Category);
            if (gStyle != -1 && (gStyle <= 0 || gStyle >= 0x01400000)) continue;

            int pos = i + gInfo.Size;
            if (pos + 16 > end) return;
            double ep0 = LittleEndianBytes.F64(d, pos);
            double ep1 = LittleEndianBytes.F64(d, pos + 8);
            pos += 16;
            if (double.IsNaN(ep0) || double.IsNaN(ep1) || Math.Abs(ep0) > 1e6 || Math.Abs(ep1) > 1e6) return;

            if (tag == 0) // GLine
            {
                if (pos + 48 > end) return;
                double ox = LittleEndianBytes.F64(d, pos), oy = LittleEndianBytes.F64(d, pos + 8), oz = LittleEndianBytes.F64(d, pos + 16);
                double dx = LittleEndianBytes.F64(d, pos + 24), dy = LittleEndianBytes.F64(d, pos + 32), dz = LittleEndianBytes.F64(d, pos + 40);
                double dl = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dl < 0.9 || dl > 1.1) return;                  // direction must be unit
                if (Math.Abs(ep1 - ep0) < 1e-6) return;            // non-degenerate segment
                if (Math.Abs(ox) > 1e6 || Math.Abs(oy) > 1e6 || Math.Abs(oz) > 1e6) return;

                sketchCurves[eid] = new Model.LocationCurve
                {
                    CurveType = "Line",
                    StartPoint = [ox + dx * ep0, oy + dy * ep0, oz + dz * ep0],
                    EndPoint = [ox + dx * ep1, oy + dy * ep1, oz + dz * ep1],
                    Direction = directions?.Share(dx, dy, dz) ?? new DirectionVector(dx, dy, dz),
                    Length = Math.Abs(ep1 - ep0),
                };
                if (gStyle > 0 && detailStyles != null) detailStyles[eid] = gStyle;
                return;
            }
            else // GArc
            {
                if (pos + 80 > end) return;
                double xdx = LittleEndianBytes.F64(d, pos), xdy = LittleEndianBytes.F64(d, pos + 8), xdz = LittleEndianBytes.F64(d, pos + 16);
                double ydx = LittleEndianBytes.F64(d, pos + 24), ydy = LittleEndianBytes.F64(d, pos + 32), ydz = LittleEndianBytes.F64(d, pos + 40);
                double radius = LittleEndianBytes.F64(d, pos + 48);
                double cx = LittleEndianBytes.F64(d, pos + 56), cy = LittleEndianBytes.F64(d, pos + 64), cz = LittleEndianBytes.F64(d, pos + 72);

                double xl = Math.Sqrt(xdx * xdx + xdy * xdy + xdz * xdz);
                double yl = Math.Sqrt(ydx * ydx + ydy * ydy + ydz * ydz);
                if (xl < 0.9 || xl > 1.1 || yl < 0.9 || yl > 1.1) return;   // axes must be unit
                if (double.IsNaN(radius) || radius < 0.01 || radius > 1e6) return;
                if (Math.Abs(cx) > 1e6 || Math.Abs(cy) > 1e6 || Math.Abs(cz) > 1e6) return;
                if (Math.Abs(ep1 - ep0) < 1e-6) return;

                // Arc endpoints: center + radius*(cos(t)*xDir + sin(t)*yDir).
                double[] At(double t) =>
                [
                    cx + radius * (Math.Cos(t) * xdx + Math.Sin(t) * ydx),
                    cy + radius * (Math.Cos(t) * xdy + Math.Sin(t) * ydy),
                    cz + radius * (Math.Cos(t) * xdz + Math.Sin(t) * ydz),
                ];
                sketchCurves[eid] = new Model.LocationCurve
                {
                    CurveType = "Arc",
                    StartPoint = At(ep0),
                    EndPoint = At(ep1),
                    ArcCenter = [cx, cy, cz],
                    ArcRadius = radius,
                    Length = Math.Abs(ep1 - ep0) * radius,
                };
                if (gStyle > 0 && detailStyles != null) detailStyles[eid] = gStyle;
                return;
            }
        }
    }

    // Decode an OST_Materials (0x09B6) block into the material's shading appearance.
    // Every material owns a 0x09B6 block (small ~775 B for standalone definitions, large
    // ~6 KB for system/loaded materials). Layout: header, then the material NAME (first
    // length-prefixed UTF-16 string). After the name: [8 zero bytes][transparency f32]
    // [smoothness f32], and further on the shading entry
    // [FFFFFFFF][00000000][color u32 = 0x00RRGGBB][shininess u32][holderId][FFFFFFFF].
    // (0, 0) color/shininess pairs are placeholder noise and skipped; the trailing holder id
    // plus FFFFFFFF is required, which makes the signature strong enough to scan without a
    // name anchor when the name is missing.
    /// <summary>Length-prefixed keyed-string signatures that precede the material's DISPLAY
    /// name inside its 0x09B6 block (the first string of the large layout is the
    /// appearance-asset name, not the material name).</summary>
    private static readonly byte[] MatNameTagA = [0x0D, 0xB9, 0xF0, 0xFF, 0x00, 0x00, 0x00, 0x00];
    private static byte[] MatNameTagB => [0xFF, 0xFF, 0xFF, 0xFF, (byte)TfBlockDeserializer.SignatureTag(0x01F0), (byte)(TfBlockDeserializer.SignatureTag(0x01F0) >> 8)];
    /// <summary>Tag A with the object reference [01 00 00 00][FFFFFFFF][tag 0x05C3] some large layouts (the XS_ and XT_
    /// insulation materials) put between the tag and the length of the name. Used for the position of the finish only.</summary>
    private static byte[] MatNameTagC => [0x0D, 0xB9, 0xF0, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, (byte)TfBlockDeserializer.SignatureTag(0x05C3), (byte)(TfBlockDeserializer.SignatureTag(0x05C3) >> 8)];

    internal static void ExtractMaterialAppearance(byte[] d, int start, int end, uint eid,
        Dictionary<uint, MaterialAppearance> mats, Dictionary<uint, (int Transparency, int Smoothness)> finishes)
    {
        // Anchor string = first valid length-prefixed UTF-16 string after the header.
        // In the SMALL layout this is the material name and anchors transparency/smoothness;
        // in the LARGE layout it is the appearance-asset name / texture path.
        string? anchor = null;
        int nameEnd = -1;
        for (int j = start + 0x26; j + 6 <= end && j < start + 0x100; j++)
        {
            uint sl = LittleEndianBytes.U32(d, j);
            if (sl < 1 || sl > 100 || j + 4 + (int)sl * 2 > end) continue;
            bool ok = true; bool alpha = false;
            for (int k = 0; k < (int)sl && ok; k++)
            {
                byte hi = d[j + 4 + k * 2 + 1], lo = d[j + 4 + k * 2];
                if (hi != 0 && hi != 0x04) { ok = false; break; }
                if (hi == 0 && (lo < 0x20 || lo > 0x7E)) { ok = false; break; }
                if (char.IsLetter((char)(lo | (hi << 8)))) alpha = true;
            }
            if (!ok || !alpha) continue;
            anchor = System.Text.Encoding.Unicode.GetString(d, j + 4, (int)sl * 2);
            nameEnd = j + 4 + (int)sl * 2;
            break;
        }

        // Display name: keyed-string tags take priority; the anchor
        // string is a fallback accepted only when it does not look like a texture path/keynote.
        string? taggedNameA = FindTaggedString(d, start, end, MatNameTagA, out int taggedNameEndA);
        string? taggedNameB = FindTaggedString(d, start, end, MatNameTagB, out int taggedNameEndB);
        string? name = taggedNameA
                    ?? taggedNameB
                    ?? (IsCleanMaterialName(anchor) ? anchor : null);

        // Transparency / smoothness follow the display name, not necessarily the first
        // appearance-asset string. The tagged display-name end is therefore the authoritative
        // schema position whenever that field is present.
        int taggedNameEndC = -1;
        string? taggedNameC = taggedNameA == null ? FindTaggedString(d, start, end, MatNameTagC, out taggedNameEndC) : null;
        int finishNameEnd = taggedNameA != null ? taggedNameEndA
            : taggedNameC != null ? taggedNameEndC
            : taggedNameB != null ? taggedNameEndB : nameEnd;
        int transparency = -1, smoothness = 0;
        float transparencyFraction = -1f;
        bool finishDecoded = finishNameEnd > 0
            && TryDecodeMaterialFinish(d, finishNameEnd, end, out transparency, out smoothness, out transparencyFraction);
        if (!finishDecoded)
            TryFindMaterialFinish(d, start, end, out transparency, out smoothness, out transparencyFraction);

        // Shading entry: [FFFFFFFF][00000000][color][shininess][holderId][FFFFFFFF],
        // skipping placeholder (0,0) pairs. Scan from the name if found, else the block start.
        int color = -1, shininess = 0;
        for (int j = nameEnd > 0 ? nameEnd : start; j + 28 <= end; j++)
        {
            if (LittleEndianBytes.U32(d, j) != 0xFFFFFFFF || LittleEndianBytes.U32(d, j + 4) != 0) continue;
            uint c = LittleEndianBytes.U32(d, j + 8);
            uint s = LittleEndianBytes.U32(d, j + 12);
            uint hid = LittleEndianBytes.U32(d, j + 16);
            if (c == 0xFFFFFFFF || (c >> 24) != 0 || s > 255) continue;
            if (c == 0 && s == 0) continue;                       // placeholder noise
            if (!ElementIdEncoding.IsSupported(hid)) continue;    // must reference a holder
            if (LittleEndianBytes.U32(d, j + 20) != 0xFFFFFFFF) continue;
            color = (int)c; shininess = (int)s;
            break;
        }
        if (color < 0)
        {
            // No shading entry in this block: the colour comes from the holder vote, the finish is still the material's own.
            if (transparency >= 0) finishes.TryAdd(eid, (transparency, smoothness));
            return;
        }

        mats[eid] = new MaterialAppearance(name, color, shininess, transparency, smoothness, transparencyFraction);
    }

    /// <summary>Decode the schema-defined material transparency/smoothness layouts.
    /// Returned values use the integer-percent storage type of the Revit API.</summary>
    internal static bool TryDecodeMaterialFinish(byte[] data, int nameEnd, int end,
        out int transparency, out int smoothness)
        => TryDecodeMaterialFinish(data, nameEnd, end, out transparency, out smoothness, out _);

    /// <summary>The finish of a material whose display name could not be located (a name longer than the 100 characters the tagged
    /// strings allow, a first string that is a texture path): the text fields of the material (name, description, comments, keynote,
    /// asset name) are length-prefixed UTF-16 strings and the finish follows the last of them, before the header of the appearance
    /// asset. The first string end before that header that one of the layouts of <see cref="TryDecodeMaterialFinish(byte[], int, int, out int, out int, out float)"/>
    /// accepts is the finish.</summary>
    internal static bool TryFindMaterialFinish(byte[] d, int start, int end,
        out int transparency, out int smoothness, out float transparencyFraction)
    {
        transparency = -1;
        smoothness = 0;
        transparencyFraction = -1f;
        const int MaxTextLength = 500;
        for (int j = start; j + 6 <= end;)
        {
            uint length = LittleEndianBytes.U32(d, j);
            if (length is >= 1 and <= MaxTextLength && j + 4 + (int)length * 2 <= end && IsTextRun(d, j + 4, (int)length))
            {
                int stringEnd = j + 4 + (int)length * 2;
                if (System.Text.Encoding.Unicode.GetString(d, j + 4, (int)length * 2) == MaterialAssetHeader) return false;
                if (TryDecodeMaterialFinish(d, stringEnd, end, out transparency, out smoothness, out transparencyFraction))
                    return true;
                j = stringEnd;
            }
            else j++;
        }
        transparency = -1;
        smoothness = 0;
        transparencyFraction = -1f;
        return false;
    }

    /// <summary>The first string of the appearance asset of a material; the text fields end before it.</summary>
    private const string MaterialAssetHeader = "assetlibrary_base.fbx";

    /// <summary>The property that holds the colour of an appearance asset, one per schema of the asset (Generic, Metal, Plastic/Vinyl,
    /// Concrete, Wall Paint, Ceramic, Metallic Paint). The schemas whose colour is a tint of a texture (Hardwood, Stone, Masonry) or a
    /// transmittance (glass, water) are not listed: what Revit draws there is not this colour.</summary>
    private static readonly string[] MaterialAssetColorProperties =
    [
        "generic_diffuse", "metal_color", "plasticvinyl_color", "concrete_color", "wallpaint_color", "ceramic_color",
        "metallicpaint_base_color",
    ];

    /// <summary>The colour of the appearance asset in the 0x09B6 block of a material (Revit 0x00BBGGRR), the colour a Realistic view
    /// draws. A property is stored as its name (a length-prefixed UTF-16 string), eight zero bytes and the value; a colour is four
    /// doubles, red, green, blue and alpha, each a byte over 255. A colour with an image linked to it has [0][1][FFFFFFFF][0x0157]
    /// in place of the zero bytes, and is not the colour Revit draws (the image is), so it is not read.</summary>
    internal static bool TryReadMaterialAssetColor(byte[] d, int start, int end, out int color)
    {
        color = 0;
        int header = IndexOfText(d, start, end, MaterialAssetHeader);
        if (header < 0) return false;
        foreach (string property in MaterialAssetColorProperties)
        {
            int at = IndexOfText(d, header, end, property);
            if (at < 0) continue;
            int value = at + 4 + 2 * property.Length;
            if (value + 8 + 32 > end || d.AsSpan(value, 8).IndexOfAnyExcept((byte)0) >= 0) continue;
            double red = LittleEndianBytes.F64(d, value + 8), green = LittleEndianBytes.F64(d, value + 16),
                blue = LittleEndianBytes.F64(d, value + 24), alpha = LittleEndianBytes.F64(d, value + 32);
            if (!(red is >= 0 and <= 1 && green is >= 0 and <= 1 && blue is >= 0 and <= 1 && alpha == 1)) continue;
            color = Channel(red) | Channel(green) << 8 | Channel(blue) << 16;
            return true;
        }
        return false;

        static int Channel(double fraction) => (int)Math.Round(fraction * 255);
    }

    /// <summary>The offset of the first length-prefixed UTF-16 string equal to <paramref name="text"/> in [start, end), or -1.</summary>
    private static int IndexOfText(byte[] d, int start, int end, string text)
    {
        byte[] pattern = new byte[4 + 2 * text.Length];
        BitConverter.GetBytes(text.Length).CopyTo(pattern, 0);
        System.Text.Encoding.Unicode.GetBytes(text, 0, text.Length, pattern, 4);
        int at = d.AsSpan(start, end - start).IndexOf(pattern);
        return at < 0 ? -1 : start + at;
    }

    private static bool IsTextRun(byte[] d, int offset, int length)
    {
        for (int k = 0; k < length; k++)
        {
            byte low = d[offset + 2 * k], high = d[offset + 2 * k + 1];
            if (high != 0 && high != 0x04) return false;
            if (high == 0 && (low < 0x20 || low > 0x7E)) return false;
        }
        return true;
    }

    /// <param name="transparencyFraction">The transparency as stored, a float in 0..1 (the integer percent truncates 0.975
    /// to 97); -1 when the layout was not decoded.</param>
    internal static bool TryDecodeMaterialFinish(byte[] data, int nameEnd, int end,
        out int transparency, out int smoothness, out float transparencyFraction)
    {
        transparency = -1;
        smoothness = 0;
        transparencyFraction = -1f;
        int valueOffset;
        if (nameEnd >= 0 && nameEnd + 16 <= end
            && LittleEndianBytes.U64(data, nameEnd) == 0)
        {
            valueOffset = nameEnd + 8;
        }
        else if (nameEnd >= 0 && nameEnd + 18 <= end
            && LittleEndianBytes.U32(data, nameEnd) == 0xFFFFFFFF
            && LittleEndianBytes.U16(data, nameEnd + 4) == TfBlockDeserializer.SignatureTag(2960)
            && LittleEndianBytes.U32(data, nameEnd + 6) == 0)
        {
            valueOffset = nameEnd + 10;
        }
        else if (nameEnd >= 0 && nameEnd + 20 <= end
            && LittleEndianBytes.U32(data, nameEnd) == 0xFFFFFFFF
            && LittleEndianBytes.U16(data, nameEnd + 4) == TfBlockDeserializer.SignatureTag(2960)
            && LittleEndianBytes.U32(data, nameEnd + 6) == 0xFFFFFFFF
            && LittleEndianBytes.U16(data, nameEnd + 10) == TfBlockDeserializer.SignatureTag(2880))
        {
            // PhysicalParamSet owns a serialized ParamSet pointer before the two values.
            valueOffset = nameEnd + 12;
        }
        else if (nameEnd >= 0 && nameEnd + 18 <= end
            && LittleEndianBytes.U32(data, nameEnd) == 0
            && LittleEndianBytes.U32(data, nameEnd + 4) == 0xFFFFFFFF
            && LittleEndianBytes.U16(data, nameEnd + 8) == TfBlockDeserializer.SignatureTag(2880))
        {
            // A zero word and the nested ParamSet pointer (class 2880) before the two values (the ADSK_ materials).
            valueOffset = nameEnd + 10;
        }
        else
        {
            return false;
        }

        float transparencyValue = LittleEndianBytes.F32(data, valueOffset);
        float smoothnessValue = LittleEndianBytes.F32(data, valueOffset + 4);
        if (!float.IsFinite(transparencyValue) || transparencyValue < 0
            || transparencyValue > 1.0f || !float.IsFinite(smoothnessValue)
            || smoothnessValue < 0 || smoothnessValue > 1.0f)
            return false;

        transparency = Math.Clamp((int)(transparencyValue * 100), 0, 100);
        smoothness = Math.Clamp((int)(smoothnessValue * 100), 0, 100);
        transparencyFraction = transparencyValue;
        return true;
    }

    /// <summary>Find a length-prefixed UTF-16 string immediately following a tag signature.</summary>
    private static string? FindTaggedString(byte[] d, int start, int end, byte[] tag,
        out int stringEnd)
    {
        stringEnd = -1;
        for (int j = start; j + tag.Length + 6 <= end; j++)
        {
            bool m = true;
            for (int k = 0; k < tag.Length && m; k++) if (d[j + k] != tag[k]) m = false;
            if (!m) continue;
            int o = j + tag.Length;
            uint ln = LittleEndianBytes.U32(d, o);
            if (ln < 1 || ln > 100 || o + 4 + (int)ln * 2 > end) return null;
            string s = System.Text.Encoding.Unicode.GetString(d, o + 4, (int)ln * 2);
            bool alpha = false, ok = true;
            foreach (char c in s)
            {
                if (char.IsLetter(c)) alpha = true;
                if (char.IsControl(c) || c >= 0x2000) { ok = false; break; }
            }
            if (!ok || !alpha) return null;
            stringEnd = o + 4 + (int)ln * 2;
            return s;
        }
        return null;
    }

    /// <summary>Reject anchor strings that are texture paths, keynote codes, URLs or CJK
    /// garbage rather than a material display name.</summary>
    private static bool IsCleanMaterialName(string? nm)
    {
        if (string.IsNullOrEmpty(nm) || nm.Length < 3) return false;
        if (nm.Contains('\\') || nm.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(nm, @"\.(png|jpg|jpeg|bmp|fbx)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(nm, @"^[A-Z]\d{1,3}$")) return false;
        foreach (char c in nm) if (c >= 0x2000) return false;
        return true;
    }

    /// <summary>
    /// Collect all shading entries [FFFFFFFF][00000000][color][shininess][holderId][FFFFFFFF]
    /// in a chunk into holderId -> (color, shininess) votes. Used as a fallback to color
    /// materials that have no decodable 0x09B6 block of their own: the material's record
    /// references include its shading-holder element id.
    /// </summary>
    internal static void CollectShadingEntries(ReadOnlySpan<byte> d,
        Dictionary<uint, Dictionary<(int Color, int Shininess), int>> entries)
    {
        ReadOnlySpan<byte> signature = [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0];
        int lastStart = d.Length - 28;
        for (int j = 0; j <= lastStart; j++)
        {
            int next = d.Slice(j, lastStart - j + signature.Length).IndexOf(signature);
            if (next < 0) break;
            j += next;
            uint c = BitConverter.ToUInt32(d.Slice(j + 8));
            uint s = BitConverter.ToUInt32(d.Slice(j + 12));
            uint hid = BitConverter.ToUInt32(d.Slice(j + 16));
            if (c == 0xFFFFFFFF || (c >> 24) != 0 || s > 255) continue;
            if (c == 0 && s == 0) continue;
            if (!ElementIdEncoding.IsSupported(hid)) continue;
            if (BitConverter.ToUInt32(d.Slice(j + 20)) != 0xFFFFFFFF) continue;
            if (!entries.TryGetValue(hid, out var votes)) entries[hid] = votes = new();
            var key = ((int)c, (int)s);
            votes.TryGetValue(key, out int n); votes[key] = n + 1;
        }
    }

    /// <summary>
    /// Extract the sheet number + issue date from a 0x03E3 view-info block. Signature within
    /// the first 0x400 bytes: [8 zero bytes][len:u32 1..12][ASCII-as-UTF16 short string]
    /// [len:u32 1..20][date string]. Only ViewSheet blocks carry this pair; the caller applies
    /// the result to OST_Sheets elements only.
    /// </summary>
    private static void ExtractSheetInfo(byte[] d, int start, int end, uint eid,
        Dictionary<uint, (string Number, string? IssueDate)> sheets)
    {
        for (int o = start + 0x100; o + 4 <= end && o < start + 0x400; o++)
        {
            bool zeros = true;
            for (int k = 1; k <= 8 && zeros; k++) if (d[o - k] != 0) zeros = false;
            if (!zeros) continue;
            uint ln = LittleEndianBytes.U32(d, o);
            if (ln < 1 || ln > 12 || o + 4 + (int)ln * 2 > end) continue;
            bool ascii = true;
            for (int k = 0; k < (int)ln && ascii; k++)
                if (d[o + 4 + k * 2 + 1] != 0 || d[o + 4 + k * 2] < 0x20 || d[o + 4 + k * 2] > 0x7E) ascii = false;
            if (!ascii) continue;
            string num = System.Text.Encoding.Unicode.GetString(d, o + 4, (int)ln * 2);

            string? date = null;
            int o2 = o + 4 + (int)ln * 2;
            if (o2 + 4 <= end)
            {
                uint ln2 = LittleEndianBytes.U32(d, o2);
                if (ln2 >= 1 && ln2 <= 20 && o2 + 4 + (int)ln2 * 2 <= end)
                {
                    bool ok2 = true;
                    for (int k = 0; k < (int)ln2 && ok2; k++)
                        if (d[o2 + 4 + k * 2 + 1] != 0 || d[o2 + 4 + k * 2] < 0x20 || d[o2 + 4 + k * 2] > 0x7E) ok2 = false;
                    if (ok2) date = System.Text.Encoding.Unicode.GetString(d, o2 + 4, (int)ln2 * 2);
                }
            }
            sheets[eid] = (num, date);
            return;
        }
    }

    /// <summary>
    /// Scans the blocks of a chunk for the plane of a view: the schema stores m_horzDir (a horizontal unit vector), the
    /// view origin, the view scale, m_vertDir (a vertical unit vector) and m_viewDir (a horizontal unit vector) as
    /// thirteen consecutive doubles. The block walk of the project's own data does not always reach them, so they are
    /// found by signature and kept under the element id of the block.
    /// </summary>
    internal static void CollectViewPlanes(byte[] chunk, ParsingState state, bool includeImages = false)
    {
        var header = BlockHeader.Narrow;
        int pos = 0;
        while (pos + header.MinimumLength <= chunk.Length)
        {
            uint eid = LittleEndianBytes.U32(chunk, pos);
            int size = LittleEndianBytes.I32(chunk, pos + header.SizeOffset);
            uint classIdx = header.ClassWord(chunk, pos);
            if (size <= 0 || size > MaxBlockSize || header.End(pos, (uint)size) > chunk.Length || !IsBlockOwner(eid))
            {
                pos++;
                continue;
            }
            int imageIdShift = 13 * (TfBlockDeserializer.FileIdBytes - 4);
            if (includeImages && (classIdx & 0xFFFF) == 0x089A && size >= 0x88 + imageIdShift && !state.ImageSizes.ContainsKey(eid))
            {
                int width = LittleEndianBytes.I32(chunk, pos + 16 + 0x80 + imageIdShift);
                int height = LittleEndianBytes.I32(chunk, pos + 16 + 0x84 + imageIdShift);
                if (width is > 0 and < 20000 && height is > 0 and < 20000)
                    state.ImageSizes[eid] = (width, height);
            }
            // The view's own block (class 0x3F8) stores the plane as its origin, the view scale, the vertical and the
            // camera direction; the older signature below is kept for the blocks that store it as thirteen consecutive
            // doubles. The block layout wins: a wrong signature candidate must not hide the view's own plane.
            bool found = (classIdx & 0xFFFF) == 0x03F8
                && TryFindViewPlaneBlock(chunk, pos + 16, (int)header.End(pos, (uint)size), eid, state);
            if (!found && !state.ViewPlanes.ContainsKey(eid))
                TryFindViewPlane(chunk, pos + 16, (int)header.End(pos, (uint)size), eid, state);
            pos = (int)header.End(pos, (uint)size);
        }
    }

    /// <summary>The plane a view block (class 0x3F8) stores: a point of the plane (three doubles), the view scale
    /// (the reciprocal of the scale denominator), the vertical axis and the camera direction (three doubles each, axis
    /// aligned unit vectors). The scale double is found first and the other fields are read around it.</summary>
    private static bool TryFindViewPlaneBlock(byte[] d, int start, int end, uint eid, ParsingState state)
    {
        for (int i = start; i + 56 <= end; i++)
        {
            double scale = LittleEndianBytes.F64(d, i);
            if (!double.IsFinite(scale) || scale <= 0) continue;
            double denominator = 1 / scale;
            if (denominator < 2 || denominator > 1000 || Math.Abs(denominator - Math.Round(denominator)) > 1e-3)
                continue;
            if (i - 32 < start || Math.Abs(LittleEndianBytes.F64(d, i - 32)) > 1e-9) continue;
            double ox = LittleEndianBytes.F64(d, i - 24), oy = LittleEndianBytes.F64(d, i - 16),
                oz = LittleEndianBytes.F64(d, i - 8);
            if (!double.IsFinite(ox) || !double.IsFinite(oy) || !double.IsFinite(oz)
                || Math.Abs(ox) > 1e6 || Math.Abs(oy) > 1e6 || Math.Abs(oz) > 1e6) continue;
            double vx = LittleEndianBytes.F64(d, i + 8), vy = LittleEndianBytes.F64(d, i + 16),
                vz = LittleEndianBytes.F64(d, i + 24);
            if (Math.Abs(vx) > 1e-6 || Math.Abs(vy) > 1e-6 || Math.Abs(vz - 1) > 1e-6) continue;
            double cx = LittleEndianBytes.F64(d, i + 32), cy = LittleEndianBytes.F64(d, i + 40),
                cz = LittleEndianBytes.F64(d, i + 48);
            if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(cz)) continue;
            if (!AxisAlignedUnit(cx, cy, cz)) continue;
            // The stored vector points from the model toward the camera; the view direction looks the other way.
            double dx = -cx, dy = -cy, dz = -cz;
            double hx = dy * vz - dz * vy, hy = dz * vx - dx * vz, hz = dx * vy - dy * vx;
            state.ViewPlanes[eid] = ([ox, oy, oz], [hx, hy, hz], [vx, vy, vz], [dx, dy, dz]);
            return true;
        }
        return false;
    }

    private static bool AxisAlignedUnit(double x, double y, double z)
    {
        static bool Component(double value) => Math.Abs(value) < 1e-6 || Math.Abs(Math.Abs(value) - 1) < 1e-6;
        if (!Component(x) || !Component(y) || !Component(z)) return false;
        return Math.Abs(Math.Abs(x) + Math.Abs(y) + Math.Abs(z) - 1) < 1e-6;
    }

    private static void TryFindViewPlane(byte[] d, int start, int end, uint eid, ParsingState state)
    {
        // With |vx| and |vy| at most 0.01, the unit-length tolerance requires
        // |vz| in [0.998, 1.001]. Its IEEE 754 exponent can only have these bytes.
        int limit = end - 103;
        for (int i = start; i < limit; i++)
        {
            int next = d.AsSpan(i + 78, limit - i).IndexOfAny((byte)0xEF, (byte)0xF0);
            if (next < 0) break;
            i += next;
            if ((d[i + 79] & 0x7F) != 0x3F) continue;
            double hx = LittleEndianBytes.F64(d, i), hy = LittleEndianBytes.F64(d, i + 8);
            double hz = LittleEndianBytes.F64(d, i + 16);
            if (!double.IsFinite(hx) || !double.IsFinite(hy) || !double.IsFinite(hz)) continue;
            double hn = Math.Sqrt(hx * hx + hy * hy + hz * hz);
            if (hn is < 0.999 or > 1.001 || Math.Abs(hz) > 0.01) continue;
            double ox = LittleEndianBytes.F64(d, i + 24), oy = LittleEndianBytes.F64(d, i + 32);
            double oz = LittleEndianBytes.F64(d, i + 40);
            if (!double.IsFinite(ox) || !double.IsFinite(oy) || !double.IsFinite(oz)
                || Math.Abs(ox) > 1e5 || Math.Abs(oy) > 1e5 || Math.Abs(oz) > 1e5) continue;
            double scale = LittleEndianBytes.F64(d, i + 48);
            if (!double.IsFinite(scale) || scale < 1 || scale > 1000
                || Math.Abs(scale - Math.Round(scale)) > 1e-6) continue;
            double vx = LittleEndianBytes.F64(d, i + 56), vy = LittleEndianBytes.F64(d, i + 64);
            double vz = LittleEndianBytes.F64(d, i + 72);
            if (!double.IsFinite(vx) || !double.IsFinite(vy) || !double.IsFinite(vz)) continue;
            double vn = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            if (vn is < 0.999 or > 1.001 || Math.Abs(vx) > 0.01 || Math.Abs(vy) > 0.01) continue;
            double dx = LittleEndianBytes.F64(d, i + 80), dy = LittleEndianBytes.F64(d, i + 88);
            double dz = LittleEndianBytes.F64(d, i + 96);
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dz)) continue;
            double dn = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dn is < 0.999 or > 1.001 || Math.Abs(dz) > 0.01) continue;
            if (Math.Abs(hx * dx + hy * dy + hz * dz) > 0.01) continue;
            state.ViewPlanes[eid] = ([ox, oy, oz], [hx, hy, hz], [vx, vy, vz], [dx, dy, dz]);
            return;
        }
    }

    /// <summary>
    /// Scans chunks for viewer crop boxes (m_boundedSpace): 3 origin doubles, 9 basis doubles (three unit rows,
    /// mutually perpendicular), 6 m_boundOffset doubles ([max, min] per axis, at most 10001 in magnitude) and
    /// 7 flag bytes (the six m_boundActive flags and m_isOn, each 0 or 1). The 18 doubles are contiguous; the
    /// orthonormal basis rows identify the pattern, so no class index is trusted: the file assigns those per schema.
    /// </summary>
    internal static void CollectViewCrops(byte[] chunk, ParsingState state) => CollectViewCrops(chunk, state.ViewCropBlocks);

    /// <summary>Searches the chunks in parallel and merges them in their order, so an id keeps its first box.</summary>
    internal static void CollectViewCrops(IReadOnlyList<byte[]> chunks, ParsingState state)
    {
        var found = new Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)>[chunks.Count];
        TfBlockDeserializer.DecodeInOrderWhenMappingIds(chunks.Count,
            index => CollectViewCrops(chunks[index], found[index] = new()));
        foreach (var crops in found)
            foreach (var (id, crop) in crops)
                state.ViewCropBlocks.TryAdd(id, crop);
    }

    /// <summary>The crop box of one framed viewer record.</summary>
    internal static void CollectViewCrop(byte[] data, int start, uint size, uint eid,
        Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)> crops)
    {
        if (!crops.ContainsKey(eid))
            TryFindViewCrop(data, start + 16, (int)Math.Min(data.Length, BlockHeader.Narrow.End(start, size)), eid, crops);
    }

    /// <summary>Whether a number found by its place can name an element: a plausible id, or a larger one the file names.</summary>
    private static bool IsBlockOwner(uint id) => TfBlockDeserializer.IsElementKey(unchecked((int)id), 50_000_000);

    private static void CollectViewCrops(byte[] chunk,
        Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)> crops)
    {
        var header = BlockHeader.Narrow;
        int pos = 0;
        while (pos + header.MinimumLength <= chunk.Length)
        {
            uint eid = LittleEndianBytes.U32(chunk, pos);
            int size = LittleEndianBytes.I32(chunk, pos + header.SizeOffset);
            if (size <= 0 || size > MaxBlockSize || header.End(pos, (uint)size) > chunk.Length || !IsBlockOwner(eid))
            {
                pos++;
                continue;
            }
            if (!crops.ContainsKey(eid))
                TryFindViewCrop(chunk, pos + 16, (int)header.End(pos, (uint)size), eid, crops);
            pos = (int)header.End(pos, (uint)size);
        }
    }

    private static void TryFindViewCrop(byte[] d, int start, int end, uint eid,
        Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)> crops)
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static bool Unit(double x, double y, double z)
        {
            // A square outside [0.99, 1.01] has its root outside [0.999, 1.001], so the root is taken only near 1.
            double squared = x * x + y * y + z * z;
            if (squared is < 0.99 or > 1.01) return false;
            double n = Math.Sqrt(squared);
            return n is >= 0.999 and <= 1.001;
        }
        for (int i = start; i + 151 <= end; i++)
        {
            // A unit row has a component of magnitude in [0.5, 2) (at least 1/sqrt(3), at most 1.001): its
            // top byte is 0x3F or 0xBF. The next such byte at or after the top byte of the first component
            // bounds the next start whose first row can be a unit row: a start whose three top bytes all
            // come before it has none. The search for that byte is vectorized.
            int top = d.AsSpan(i + 31, end - (i + 31)).IndexOfAny((byte)0x3F, (byte)0xBF);
            if (top < 0) return;
            i = Math.Max(i, i + 31 + top - 47);
            if (i + 151 > end) return;
            if ((d[i + 31] & 0x7F) != 0x3F && (d[i + 39] & 0x7F) != 0x3F && (d[i + 47] & 0x7F) != 0x3F) continue;
            // A flag byte above 1 also rules out every later start whose flags still cover it.
            int bad = 6;
            while (bad >= 0 && d[i + 144 + bad] <= 1) bad--;
            if (bad >= 0) { i += bad; continue; }
            double ox = LittleEndianBytes.F64(d, i), oy = LittleEndianBytes.F64(d, i + 8),
                oz = LittleEndianBytes.F64(d, i + 16);
            if (!double.IsFinite(ox) || !double.IsFinite(oy) || !double.IsFinite(oz)
                || Math.Abs(ox) > 1e6 || Math.Abs(oy) > 1e6 || Math.Abs(oz) > 1e6) continue;
            double r0x = LittleEndianBytes.F64(d, i + 24), r0y = LittleEndianBytes.F64(d, i + 32),
                r0z = LittleEndianBytes.F64(d, i + 40);
            if (!Unit(r0x, r0y, r0z)) continue;
            double r1x = LittleEndianBytes.F64(d, i + 48), r1y = LittleEndianBytes.F64(d, i + 56),
                r1z = LittleEndianBytes.F64(d, i + 64);
            double r2x = LittleEndianBytes.F64(d, i + 72), r2y = LittleEndianBytes.F64(d, i + 80),
                r2z = LittleEndianBytes.F64(d, i + 88);
            if (!Unit(r1x, r1y, r1z) || !Unit(r2x, r2y, r2z)) continue;
            if (Math.Abs(r0x * r1x + r0y * r1y + r0z * r1z) > 0.02
                || Math.Abs(r0x * r2x + r0y * r2y + r0z * r2z) > 0.02
                || Math.Abs(r1x * r2x + r1y * r2y + r1z * r2z) > 0.02) continue;
            var offsets = new double[6];
            bool sane = true;
            for (int k = 0; k < 6; k++)
            {
                double v = LittleEndianBytes.F64(d, i + 96 + k * 8);
                if (!double.IsFinite(v) || Math.Abs(v) > 10001) { sane = false; break; }
                offsets[k] = v;
            }
            if (!sane || offsets[0] < offsets[1] || offsets[2] < offsets[3] || offsets[4] < offsets[5]) continue;
            var active = new bool[6];
            for (int k = 0; k < 6; k++) active[k] = d[i + 144 + k] != 0;
            // The viewed element id follows the bounded space after a fixed run (a pointer, two point triples
            // and a double): all 24 viewers of the sample file carry it exactly there. The join below keeps it
            // only when it names a real view, so a wrong offset degrades to no crop.
            if (i + 217 > end) continue;
            int rawViewId = LittleEndianBytes.I32(d, i + 213);
            if (rawViewId <= 0 || rawViewId > 50_000_000) continue;
            crops[eid] = (
                [ox, oy, oz],
                [[r0x, r0y, r0z], [r1x, r1y, r1z], [r2x, r2y, r2z]],
                offsets, active, rawViewId);
            return;
        }
    }

    /// <summary>
    /// Scans a chunk for text-note blocks (class 0x0F83, little-endian 83 0F at the class field) and records the text
    /// and position of every note whose block the block walk did not reach. The two class bytes are rare in text, so
    /// the scan follows them instead of stepping through every byte.
    /// </summary>
    internal static void CollectTextNotes(ReadOnlySpan<byte> chunk, ParsingState state)
    {
        Span<byte> marker = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(marker, TfBlockDeserializer.SignatureTag(0x0F83));
        int at = chunk.IndexOf(marker);
        while (at >= 0)
        {
            var header = BlockHeader.Narrow;
            int blockStart = at - header.ClassOffset;
            if (blockStart >= 0 && blockStart + header.MinimumLength <= chunk.Length)
            {
                uint eid = BitConverter.ToUInt32(chunk.Slice(blockStart));
                int size = BitConverter.ToInt32(chunk.Slice(blockStart + header.SizeOffset));
                uint classIdx = header.ClassWord(chunk, blockStart);
                if (size > 0 && size <= MaxBlockSize
                    && header.End(blockStart, (uint)size) <= chunk.Length && (classIdx & 0xFFFF) == 0x0F83
                    && IsBlockOwner(eid) && !state.TextNotes.ContainsKey(eid))
                    ExtractTextNote(chunk, blockStart + 16, (int)header.End(blockStart, (uint)size), eid, state);
            }
            int next = chunk[(at + 2)..].IndexOf(marker);
            at = next < 0 ? -1 : at + 2 + next;
        }
    }

    /// <summary>The shading appearance of a material read by the fields of its own schema (Material: colour, shininess and the two
    /// floats of the finish, as <see cref="ExtractMaterialAppearance"/> decodes them from the 2022 layout).</summary>
    internal static void ExtractMaterialFields(TfBlockDeserializer.NativeParams? p, uint eid, ParsingState state)
    {
        if (p == null || !p.Fields.TryGetValue("2479:m_color", out int color) || !p.Fields.TryGetValue("2479:m_shininess", out int shininess)
            || color < 0 || (color >> 24) != 0 || shininess is < 0 or > 255) return;
        // CollectShadingEntries finds this run of fields by its bytes where identifiers are 32-bit: a background pattern that is unset,
        // the colour, the shininess, the appearance asset (the holder) and an unset structural property set.
        if (TfBlockDeserializer.FileIdBytes == 8 && (color, shininess) != (0, 0)
            && p.Fields.GetValueOrDefault("m_surfaceBackgroundPatternId") == -1 && p.Fields.GetValueOrDefault("m_surfaceBackgroundPatternColor", -1) == 0
            && p.Fields.GetValueOrDefault("m_structuralPropertySetId") == -1
            && p.Fields.TryGetValue("m_appearanceAssetId", out int holder) && ElementIdEncoding.IsSupported(unchecked((uint)holder)))
        {
            if (!state.ShadingEntries.TryGetValue((uint)holder, out var votes)) state.ShadingEntries[(uint)holder] = votes = new();
            votes[(color, shininess)] = votes.GetValueOrDefault((color, shininess)) + 1;
        }
        int transparency = -1, smoothness = 0;
        float fraction = -1f;
        if (p.DoubleFields.TryGetValue("2479:m_transparency", out double storedTransparency)
            && p.DoubleFields.TryGetValue("2479:m_smoothness", out double storedSmoothness))
        {
            float t = (float)storedTransparency, s = (float)storedSmoothness;
            if (float.IsFinite(t) && t >= 0 && t <= 1.0f && float.IsFinite(s) && s >= 0 && s <= 1.0f)
            {
                transparency = Math.Clamp((int)(t * 100), 0, 100);
                smoothness = Math.Clamp((int)(s * 100), 0, 100);
                fraction = t;
            }
        }
        // (0, 0) is the placeholder of an undecoded entry: the colour then comes from elsewhere and only the finish is the material's own.
        if (color == 0 && shininess == 0)
        {
            if (transparency >= 0) state.MaterialFinishes.TryAdd(eid, (transparency, smoothness));
            return;
        }
        p.StringFields.TryGetValue("2479:m_name", out string? name);
        state.MaterialAppearances[eid] = new MaterialAppearance(name, color, shininess, transparency, smoothness, fraction);
    }

    private static void ExtractViewportFields(TfBlockDeserializer.NativeParams? p, uint eid, ParsingState state)
    {
        if (p == null) return;
        if (!p.DoubleFields.TryGetValue("1990:m_offset@0", out double x) || !p.DoubleFields.TryGetValue("1990:m_offset@1", out double y)
            || !p.DoubleFields.TryGetValue("1990:m_offset@2", out double z) || !p.Fields.TryGetValue("1990:m_dbViewId", out int viewId)) return;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return;
        if (Math.Abs(x) > 1e5 || Math.Abs(y) > 1e5 || !IsBlockOwner(unchecked((uint)viewId))) return;
        state.ViewportPlacements[eid] = (viewId, x, y, z);
        if (p.DoubleFields.TryGetValue("1990:m_scale", out double reciprocal) && double.IsFinite(reciprocal) && reciprocal is > 0.0005 and < 0.6)
            state.ViewportScales[eid] = (int)Math.Round(1 / reciprocal);
        if (p.DoubleFields.TryGetValue("1990:m_labelOrigin@0", out double lx) && p.DoubleFields.TryGetValue("1990:m_labelOrigin@1", out double ly)
            && p.DoubleFields.TryGetValue("1990:m_labelOrigin@2", out double lz) && p.DoubleFields.TryGetValue("1990:m_labelLength", out double ll)
            && double.IsFinite(lx) && double.IsFinite(ly) && double.IsFinite(lz) && double.IsFinite(ll)
            && Math.Abs(lx) < 1e4 && Math.Abs(ly) < 1e4 && Math.Abs(lz) < 1e4 && ll > 0 && ll < 100)
            state.ViewportLabels[eid] = ([lx, ly, lz], ll);
    }

    /// <summary>
    /// Extract the placement of a viewport: the displayed view id and the offset on the sheet (feet). The fields are
    /// read from the element payload, two bytes before the block data.
    /// </summary>
    private static void ExtractViewport(byte[] d, int dataStart, uint eid, ParsingState state)
    {
        int payload = dataStart - 2;
        double x = LittleEndianBytes.F64(d, payload + 0x47);
        double y = LittleEndianBytes.F64(d, payload + 0x4F);
        double z = LittleEndianBytes.F64(d, payload + 0x57);
        int viewId = LittleEndianBytes.I32(d, payload + 0x8F);
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return;
        if (Math.Abs(x) > 1e5 || Math.Abs(y) > 1e5 || !IsBlockOwner(unchecked((uint)viewId))) return;
        state.ViewportPlacements[eid] = (viewId, x, y, z);
        // The record also stores the reciprocal of the view scale (0.01 for 1:100, 0.05 for 1:20): a fallback for a
        // view whose scale parameter is not decoded.
        double reciprocal = LittleEndianBytes.F64(d, payload + 0x87);
        if (double.IsFinite(reciprocal) && reciprocal is > 0.0005 and < 0.6)
            state.ViewportScales[eid] = (int)Math.Round(1 / reciprocal);
        // The view title's extension line: its origin on the sheet (feet) and its length in feet
        // (m_labelOrigin, m_labelLength), the line Revit's own export draws under each viewport title.
        double lx = LittleEndianBytes.F64(d, payload + 0x5F);
        double ly = LittleEndianBytes.F64(d, payload + 0x67);
        double lz = LittleEndianBytes.F64(d, payload + 0x6F);
        double ll = LittleEndianBytes.F64(d, payload + 0x7F);
        if (double.IsFinite(lx) && double.IsFinite(ly) && double.IsFinite(lz) && double.IsFinite(ll)
            && Math.Abs(lx) < 1e4 && Math.Abs(ly) < 1e4 && Math.Abs(lz) < 1e4 && ll > 0 && ll < 100)
            state.ViewportLabels[eid] = ([lx, ly, lz], ll);
    }

    /// <summary>
    /// Extract the plain text and the position of a text note from its 0x0F83 block. The block holds an RTF string
    /// ("{\\rtf1...") and, before it, [0x0271][x:f64][y:f64], the position of the note in feet.
    /// </summary>
    private static void ExtractTextNote(ReadOnlySpan<byte> d, int start, int end, uint eid, ParsingState state)
    {
        int rtf = -1;
        for (int i = start; i + 7 <= end; i++)
        {
            if (d[i] == (byte)'{' && d[i + 1] == (byte)'\\' && d[i + 2] == (byte)'r' && d[i + 3] == (byte)'t'
                && d[i + 4] == (byte)'f' && d[i + 5] == (byte)'1')
            {
                rtf = i;
                break;
            }
        }
        if (rtf < 0) return;
        if (RtfText.Parse(d, rtf, end) is not { Text.Length: > 0 } parsed) return;

        double x = 0, y = 0;
        bool positioned = false;
        for (int i = start; i + 18 <= rtf; i++)
        {
            if (BitConverter.ToUInt16(d.Slice(i)) != TfBlockDeserializer.SignatureTag(0x0271)) continue;
            double px = BitConverter.ToDouble(d.Slice(i + 2)), py = BitConverter.ToDouble(d.Slice(i + 10));
            if (!double.IsFinite(px) || !double.IsFinite(py) || Math.Abs(px) > 1e6 || Math.Abs(py) > 1e6) continue;
            x = px; y = py; positioned = true;
            break;
        }
        if (!positioned) return;
        state.TextNotes[eid] = (parsed.Text, x, y, parsed.FontSizePoints);
    }

    /// <summary>
    /// Extract the display name from an element's own block: the generic name-field signature
    /// is [FFFFFFFF][tag 0x0BB5][u32 = 1][u32 holderId][u32 = 0][len:u32][UTF-16 name].
    /// For views this is the exact VIEW_NAME.
    /// </summary>
    private static void ExtractViewName(byte[] d, int start, int end, uint eid,
        Dictionary<uint, string> names)
    {
        Span<byte> signature = [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 1, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(signature[4..], TfBlockDeserializer.SignatureTag(0x0BB5));
        int lastStart = end - 30;
        for (int j = start; j <= lastStart; j++)
        {
            int next = d.AsSpan(j, lastStart - j + signature.Length).IndexOf(signature);
            if (next < 0) break;
            j += next;
            if (LittleEndianBytes.U32(d, j + 14) != 0) continue;
            uint ln = LittleEndianBytes.U32(d, j + 18);
            if (ln < 1 || ln > 100 || j + 22 + (int)ln * 2 > end) return;
            bool ok = true, alpha = false;
            for (int k = 0; k < (int)ln && ok; k++)
            {
                char c = (char)(d[j + 22 + k * 2] | (d[j + 22 + k * 2 + 1] << 8));
                if (char.IsControl(c) || c >= 0x2000) ok = false;
                else if (char.IsLetterOrDigit(c)) alpha = true;
            }
            if (ok && alpha)
                names[eid] = System.Text.Encoding.Unicode.GetString(d, j + 22, (int)ln * 2);
            return;
        }
    }

    /// <summary>HVACLoadSpaceType (0x085A) field table: each entry is (byte offset from the
    /// block data start, BIP id) for an f64 stored at a fixed position.</summary>
    private static readonly (int Offset, int Bip)[] HvacFields =
    {
        (0x47, -1114220), // ROOM_DESIGN_LIGHTING_LOAD_PER_AREA_PARAM
        (0x4F, -1114219), // ROOM_DESIGN_POWER_LOAD_PER_AREA_PARAM
        (0x57, -1114709), // SPACE_COOLING_SET_POINT
        (0x5F, -1154671), // ROOM_AIR_CHANGES_PER_HOUR_PARAM
        (0x67, -1114175), // ROOM_AREA_PER_PERSON_PARAM
        (0x77, -1114348), // SPACE_INFILTRATION_PARAM
        (0x7F, -1114189), // ROOM_PEOPLE_LATENT_HEAT_GAIN_PER_PERSON_PARAM
        (0x87, -1154668), // ROOM_OUTDOOR_AIR_PER_AREA_PARAM
        (0x8F, -1154665), // ROOM_OUTDOOR_AIR_PER_PERSON_PARAM
        (0x97, -1150188), // ROOM_PLENUM_LIGHTING_PARAM
        (0x9F, -1114239), // ROOM_PEOPLE_SENSIBLE_HEAT_GAIN_PER_PERSON_PARAM
        (0xA7, -1114711), // SPACE_DEHUMIDIFICATION_SET_POINT
        (0xAF, -1114708), // SPACE_HEATING_SET_POINT
        (0xB7, -1114710), // SPACE_HUMIDIFICATION_SET_POINT
    };

    /// <summary>The same facts as <see cref="ExtractHvacSpaceType"/> for a file that stores the class by its own layout.</summary>
    private static void ExtractHvacFields(TfBlockDeserializer.NativeParams? p, uint eid, ParsingState state)
    {
        if (p == null) return;
        var vals = new Dictionary<int, double>();
        foreach (var (name, bip) in TfBlockDeserializer.HvacLoadFieldBips)
        {
            if (!p.DoubleFields.TryGetValue("2136:" + name, out double v) || double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e6) continue;
            vals[bip] = v;
        }
        if (vals.Count > 0) state.HvacSpaceTypeParams[eid] = vals;
        // The decoder of the 2022 layout reads the schedules at these positions, which are those of these three fields.
        if (p.Fields.TryGetValue("2136:m_idLightingSchedule", out int pw) && p.Fields.TryGetValue("2136:m_idOccupancySchedule", out int oc)
            && p.Fields.TryGetValue("2136:m_idPowerSchedule", out int lt) && pw > 0 && oc > 0 && lt > 0)
            state.HvacScheduleRefs[eid] = (pw, oc, lt);
    }

    /// <summary>
    /// Decode an HVACLoadSpaceType (0x085A) block: the self element id is at data offset 0x24,
    /// followed by a fixed-offset table of f64 energy-load parameters (see <see cref="HvacFields"/>).
    /// </summary>
    private static void ExtractHvacSpaceType(ReadOnlySpan<byte> d, int start, int end, uint eid,
        Dictionary<uint, Dictionary<int, double>> hvac,
        Dictionary<uint, (int Power, int Occupancy, int Lighting)> schedules)
    {
        if (start + 0xB7 + 8 > end) return;
        var vals = new Dictionary<int, double>();
        foreach (var (off, bip) in HvacFields)
        {
            double v = BitConverter.ToDouble(d.Slice(start + off));
            if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e6) continue;
            vals[bip] = v;
        }
        if (vals.Count > 0) hvac[eid] = vals;

        // Schedule element references at fixed offsets after the f64 table:
        // 0xC3 = power schedule, 0xC7 = occupancy schedule, 0xCB = lighting schedule.
        if (start + 0xCB + 4 <= end)
        {
            int pw = BitConverter.ToInt32(d.Slice(start + 0xC3));
            int oc = BitConverter.ToInt32(d.Slice(start + 0xC7));
            int lt = BitConverter.ToInt32(d.Slice(start + 0xCB));
            if (pw > 0 && oc > 0 && lt > 0)
                schedules[eid] = (pw, oc, lt);
        }
    }

    /// <summary>
    /// Chunk-level scan for BIP-keyed strings inside elements' own blocks:
    /// [bipId:i32 (negative built-in parameter id)][len:u32][UTF-16 value].
    /// Source of per-element string parameters (marks, descriptions, comments, keynotes).
    /// </summary>
    internal static void CollectBipStrings(ReadOnlySpan<byte> d, ParsingState state) =>
        CollectLevelAndBipBlocks(d, state, collectLevels: false, collectStrings: true);

    /// <summary>
    /// Reads the level's elevation before [-0.0:f64][-1.0:f64] in its line record.
    /// Application checks that the owner belongs to the Levels category.
    /// </summary>
    internal static void CollectLevelElevations(byte[] d, ParsingState state) =>
        CollectLevelAndBipBlocks(d, state, collectLevels: true, collectStrings: false);

    internal static void CollectLevelElevationsAndBipStrings(ReadOnlySpan<byte> d, ParsingState state, bool collectStrings = true) =>
        CollectLevelAndBipBlocks(d, state, collectLevels: true, collectStrings);

    private static void CollectLevelAndBipBlocks(ReadOnlySpan<byte> d, ParsingState state, bool collectLevels, bool collectStrings)
    {
        ReadOnlySpan<byte> levelMarker = [0, 0, 0, 0, 0, 0, 0, 0x80, 0, 0, 0, 0, 0, 0, 0xF0, 0xBF];
        int pos = 0;
        while (pos <= d.Length - 16)
        {
            uint eid = BitConverter.ToUInt32(d.Slice(pos));
            uint dataSize = BitConverter.ToUInt32(d.Slice(pos + 8));
            if (TfBlockDeserializer.IsRecordMagic((ushort)dataSize) && ElementIdEncoding.IsSupported(eid))
            {
                uint recordSize = BitConverter.ToUInt32(d.Slice(pos + 4));
                if (recordSize is > 0 and < 500_000 && recordSize <= d.Length - pos - 12)
                {
                    pos += 12 + (int)recordSize;
                    continue;
                }
            }
            if (dataSize > 1_000_000) { pos++; continue; }
            if (eid == 0) { pos += 4; continue; }
            if (dataSize == 0) { pos++; continue; }
            if (dataSize > d.Length - pos - 16) break;

            int start = pos + 16;
            int end = start + (int)dataSize;
            if (ElementIdEncoding.IsSupported(eid))
            {
                if (collectLevels && dataSize >= 24 && !state.LevelElevCandidates.ContainsKey(eid))
                {
                    int marker = d.Slice(start + 8, (int)dataSize - 8).IndexOf(levelMarker);
                    if (marker >= 0)
                    {
                        double elevation = BitConverter.ToDouble(d.Slice(start + marker));
                        if (!double.IsNaN(elevation) && Math.Abs(elevation) < 1e5)
                            state.LevelElevCandidates[eid] = elevation;
                    }
                }

                // Only strings require the closing size. Level candidates are checked when applied.
                if (collectStrings && BitConverter.ToUInt32(d.Slice(end - 4)) == dataSize)
                    CollectBipStrings(d, state, eid, start, end);
            }
            pos = end;
        }
    }

    private static void CollectBipStrings(ReadOnlySpan<byte> d, ParsingState state, uint eid, int start, int end)
    {
        int limit = end - 9;
        for (int j = start; j < limit; j++)
        {
            // -1,200,000 through -1,000,000 have 0xED..0xF0 in byte two.
            int next = d.Slice(j + 2, limit - j).IndexOfAnyInRange((byte)0xED, (byte)0xF0);
            if (next < 0) break;
            j += next;
            if (d[j + 3] != 0xFF) continue;
            int bip = BitConverter.ToInt32(d.Slice(j));
            if (bip > -1_000_000 || bip < -1_200_000) continue;
            uint ln = BitConverter.ToUInt32(d.Slice(j + 4));
            if (ln < 1 || ln > 400 || j + 8 + (int)ln * 2 > end) continue;
            bool ok = true, alpha = false;
            for (int k = 0; k < (int)ln && ok; k++)
            {
                char c = (char)(d[j + 8 + k * 2] | (d[j + 8 + k * 2 + 1] << 8));
                // Revit also stores whitespace-encoded metadata (U+2000..U+206F, BOM)
                // in some material description/keynote strings - accept those too.
                bool plain = c >= 0x20 && c < 0x2000;
                bool punct = (c >= 0x2000 && c <= 0x206F) || c == 0xFEFF;
                if (!plain && !punct) ok = false;
                else if (c > 0x20) alpha = true;
            }
            if (!ok || !alpha) continue;
            if (!state.BipKeyedStrings.TryGetValue(eid, out var map))
                state.BipKeyedStrings[eid] = map = new Dictionary<int, string>();
            map.TryAdd(bip, System.Text.Encoding.Unicode.GetString(d.Slice(j + 8, (int)ln * 2)));
            j += 7 + (int)ln * 2;
        }
    }

    /// <summary>
    /// Chunk-level HVAC load-type scan, independent of block walking and classIdx - both are
    /// file-specific (the classIdx is a schema index that differs between files, and in some
    /// files the null-runs around the header are 0x3C-filled rather than 0xFF, desyncing the
    /// block walker). Signature at a candidate table start `o`: self element id at o+0x24 that
    /// is a KNOWN element, cooling/heating set points in Kelvin range at o+0x57 / o+0xAF,
    /// lighting load at o+0x47 in [0, 1e4), dehumidification set point at o+0xA7 in [0, 1].
    /// </summary>
    // A null set defers owner validation until record classification has finished.
    internal static void CollectHvacTables(ReadOnlySpan<byte> d, HashSet<uint>? knownIds,
        Dictionary<uint, Dictionary<int, double>> hvac,
        Dictionary<uint, (int Power, int Occupancy, int Lighting)> schedules)
    {
        if (d.Length < 0xCF) return;
        // Both Kelvin values must have 0x40 as the high byte of the double.
        int limit = d.Length - 0xCF + 1;
        for (int o = 0; o < limit; o++)
        {
            int next = d.Slice(o + 0x5E, limit - o).IndexOf((byte)0x40);
            if (next < 0) break;
            o += next;
            if (d[o + 0xB6] != 0x40) continue;
            double cool = BitConverter.ToDouble(d.Slice(o + 0x57));
            double heat = BitConverter.ToDouble(d.Slice(o + 0xAF));
            if (!(cool > 250 && cool < 330 && heat > 250 && heat < 330)) continue;
            uint eid = BitConverter.ToUInt32(d.Slice(o + 0x24));
            if (eid == 0 || knownIds?.Contains(eid) == false || hvac.ContainsKey(eid)) continue;
            double ll = BitConverter.ToDouble(d.Slice(o + 0x47));
            double dh = BitConverter.ToDouble(d.Slice(o + 0xA7));
            if (double.IsNaN(ll) || ll < 0 || ll >= 1e4 || double.IsNaN(dh) || dh < 0 || dh > 1) continue;
            ExtractHvacSpaceType(d, o, Math.Min(d.Length, o + 0xD0), eid, hvac, schedules);
        }
    }

    /// <summary>Extract CompoundStructure layers from 0xFFFF**** blocks.
    /// Scans for marker 0x1003 followed by layer count and 29-byte layer entries:
    /// [thickness:f64][function:i32][-1:i32][materialId:i32][-1:i32][layerIndex:i32][wrapping:u8]
    /// </summary>
    internal static void ExtractCompoundLayers(byte[] d, int start, int end,
        uint eid, Dictionary<uint, List<CompoundLayer>> layers)
    {
        // Scan for 0x1003 marker (u16) followed by a plausible layer count
        for (int i = start; i + 6 <= end - 29; i += 2)
        {
            ushort marker = LittleEndianBytes.U16(d, i);
            if (marker != TfBlockDeserializer.SignatureTag(0x1003)) continue;

            int countPos = i + 2;
            if (countPos + 4 > end) continue;
            int layerCount = LittleEndianBytes.I32(d, countPos);
            if (layerCount < 1 || layerCount > 50) continue;

            int dataPos = countPos + 4;
            if (dataPos + layerCount * 29 > end) continue;

            bool valid = true;
            var result = new List<CompoundLayer>(layerCount);
            for (int j = 0; j < layerCount; j++)
            {
                int off = dataPos + j * 29;
                double thickness = LittleEndianBytes.F64(d, off);
                int func = LittleEndianBytes.I32(d, off + 8);
                // d[off+12] should be -1 (padding)
                int matId = LittleEndianBytes.I32(d, off + 16);
                // d[off+20] should be -1 (padding)
                int layerIdx = LittleEndianBytes.I32(d, off + 24);

                // Validate: thickness in [0, 30] feet, func one of the stored layer functions, layerIdx matches j
                if (thickness < 0 || thickness > 30 || !CompoundLayer.IsStoredFunction(func) || layerIdx != j)
                {
                    valid = false;
                    break;
                }

                result.Add(new CompoundLayer
                {
                    ThicknessFt = thickness,
                    Function = func,
                    MaterialId = matId > 0 ? matId : 0,
                    LayerIndex = layerIdx
                });
            }

            if (valid && result.Count > 0)
            {
                layers[eid] = result;
                return;
            }
        }
    }
}
