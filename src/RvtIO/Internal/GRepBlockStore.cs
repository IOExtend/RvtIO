using System.Collections;
using System.Diagnostics.CodeAnalysis;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Keeps decoded geometry for resident reads and exact block references for scratch-backed reads.</summary>
internal sealed class GRepBlockStore(GeometryReplayArchive? archive = null, bool fineCircularEdges = false, bool keepSurfaces = false)
    : IEnumerable<KeyValuePair<uint, GRepData>>
{
    [Flags]
    internal enum DetailAlternatives : byte
    {
        Coarse = 1, Medium = 2, CoarseQuantities = 4, Conditional = 8,
    }

    private readonly Dictionary<uint, Entry> entries = [];
    private FinePlacementCache? finePlacements;
    internal bool RecordProjectReferences { get; set; }
    internal bool SceneMeshFactsOnly => archive?.SceneMeshFactsOnly == true;

    internal readonly record struct SourceRecord(NativeGRepReader Reader, Func<long, int> RuntimeId, int Owner);

    private readonly record struct Entry(GRepData? Resident, Replay? Stored)
    {
        internal List<GRepInstance> Instances => Resident?.Instances ?? Stored!.Instances;
        internal int FaceCount => Resident?.Faces.Count ?? Stored!.FaceCount;
        internal double[]? BoundingBox => Resident is { } geometry ? geometry.BoundingBox : Stored!.BoundingBox;
        internal Rank Rank => Resident is { } geometry ? Rank.From(geometry) : Stored!.Rank;
        internal GRepData Read() => Resident ?? Stored!.Read();

        internal bool HasAlternative(DetailAlternatives alternatives)
        {
            if (Resident is not { } geometry) return Stored!.HasAlternative(alternatives);
            return (GetVisibleAlternatives(geometry) & alternatives) != 0
                || (alternatives & DetailAlternatives.Conditional) != 0 && geometry.HasDetailLevelAlternatives
                || (alternatives & DetailAlternatives.CoarseQuantities) != 0 && geometry.CoarseQuantities != null;
        }
    }

    private sealed class Replay(PartitionChunks.Block block, uint size, GRepData decoded, bool nativeWallBody,
        bool recordProjectReferences, GeometryReplayArchive? archive, bool fineCircularEdges, bool keepSurfaces, SourceRecord? source = null,
        ReadOnlyMemory<byte> encoded = default, Rank? deferredSceneRank = null, ProjectReferences? references = null)
    {
        private const int DeferredQuantity = 0, NoQuantity = 1, HasQuantity = 2;

        internal readonly Rank Rank = deferredSceneRank ?? Rank.From(decoded);
        internal int FaceCount => Rank.FaceCount;
        internal readonly double[]? BoundingBox = decoded.BoundingBox;
        // A rescaled placement above the face budget only needs the box and its two styles.
        // A deferred scene header has counts and bounds, but no faces to count styles on.
        // FinePlacementCache fills this once under its lock when a deferred block
        // first needs a scaled placement. Subsequent instances need no replay.
        internal PlacementBox? Box = archive != null && deferredSceneRank == null
            && decoded.FaceCount > ElementBuilder.ScaledComponentFaceBudget ? PlacementBox.From(decoded) : null;
        internal readonly List<GRepInstance> Instances = decoded.Instances;
        private readonly DetailAlternatives visibleAlternatives =
            deferredSceneRank?.Alternatives ?? GetVisibleAlternatives(decoded);
        private readonly bool detailConditional = deferredSceneRank?.DetailConditional ?? decoded.HasDetailLevelAlternatives;
        private int quantityAvailability = decoded.CoarseQuantityAvailability switch
        {
            true => HasQuantity, false => NoQuantity, null => DeferredQuantity,
        };
        private readonly WeakReference<GRepData>? quantitySource = decoded.CoarseQuantityAvailability == null ? new(decoded) : null;
        internal readonly ProjectReferences? References = recordProjectReferences ? references ?? CaptureProjectReferences(decoded) : null;
        internal int Symbol { get; private set; } = decoded.SymbolElemId;
        internal double[]? Transform { get; private set; } = decoded.InstanceTransform;
        private WeakReference<GRepData>? cached;
        // A native wall candidate is decoded with a different validation path.
        // A deferred header without an encoded body must replay the source, never an archive of the empty header.
        private GeometryReplayArchive.Record? archived = nativeWallBody || archive == null || (deferredSceneRank != null && encoded.IsEmpty) ? null
            : encoded.IsEmpty ? archive.TryWrite(decoded, allowDeferredRootQuantities: true)
            : archive.TryWriteEncoded(encoded.Span, decoded.CoarseQuantityAvailability == null);
        private bool held;

        // A source-schema record needs its reader and document to decode. An ordinary
        // GRep can outlive the scratch with just the original bytes when the archive is full.
        internal bool CanHold(bool keepSourceBytes) =>
            archived != null || held || (keepSourceBytes && archive != null && source == null);

        /// <summary>Copies the archived or original block out of scratch: the block is read from those bytes from here on, also
        /// once the scratch is gone. A record in an archive that outlives the read stays there. Not called while the block is
        /// read on another thread.</summary>
        internal void Hold()
        {
            if (held || archived != null && archive!.OutlivesRead) return;
            if (archived is { } record) archived = archive!.Hold(record);
            else
            {
                // Keep the same input range as ReadSource, including any bytes after the last object.
                var (data, start) = block.Read();
                block = new PartitionChunks.Block(data, start, data.Length - start, null);
            }
            held = true;
            // Nothing reads the archive for this block any more; the block does not keep its buffers.
            archive = null;
        }

        internal bool HasAlternative(DetailAlternatives alternatives)
        {
            if ((visibleAlternatives & alternatives) != 0) return true;
            if ((alternatives & DetailAlternatives.Conditional) != 0 && detailConditional) return true;
            if ((alternatives & DetailAlternatives.CoarseQuantities) == 0) return false;
            int availability = Volatile.Read(ref quantityAvailability);
            if (availability == DeferredQuantity)
            {
                // Only consumers that ask for quantities need the hidden geometry decode.
                var source = quantitySource?.TryGetTarget(out var original) == true ? original : Read();
                availability = source.CoarseQuantities != null ? HasQuantity : NoQuantity;
                Volatile.Write(ref quantityAvailability, availability);
            }
            return availability == HasQuantity;
        }

        internal void MergeInstances(List<GRepInstance> source)
        {
            BlockParser.MergeGRepInstances(Instances, source);
            if (Instances.Count == 0) return;
            Symbol = Instances[0].SymbolElemId;
            Transform = Instances[0].Transform;
            Volatile.Write(ref cached, null);
        }

        /// <summary>Holds <paramref name="transform"/> in place of an equal transform of its own.</summary>
        internal void ShareTransform(double[] transform)
        {
            static bool Same(double[] own, double[] other) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(own.AsSpan())
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(other.AsSpan()));
            if (Transform is { } placed && Same(placed, transform)) Transform = transform;
            if (Instances.Count == 1 && Same(Instances[0].Transform, transform)) Instances[0].Transform = transform;
        }

        internal GRepData Read() => Read(out _);

        internal GRepData Read(out bool restored)
        {
            if (Volatile.Read(ref cached)?.TryGetTarget(out var recent) == true)
            {
                restored = false;
                return recent;
            }
            restored = true;
            GRepData geometry;
            try
            {
                geometry = archived is not { } record ? ReadSource()
                    : held ? GeometryReplayArchive.ReadHeld(record) : archive!.Read(record);
            }
            catch (Exception error) when (deferredSceneRank != null && archived != null
                && error is InvalidDataException or EndOfStreamException)
            {
                DiagnosticSink.WriteLine($"Replaying source geometry: {error.Message}");
                geometry = ReadSource();
            }
            // A different mask may have already affected which quantities were requested.
            // Replaying the source cannot repair decisions made with an invalid header.
            if (deferredSceneRank != null && (GetVisibleAlternatives(geometry) != visibleAlternatives
                || geometry.HasDetailLevelAlternatives != detailConditional))
                throw new InvalidDataException("Geometry detail levels differ from their header.");
            if (archived is not null && quantitySource != null)
                geometry.SetCoarseQuantityFactory(ReadDeferredQuantities);
            geometry.Instances = Instances;
            geometry.SymbolElemId = Symbol;
            geometry.InstanceTransform = Transform;
            // Repeated lookups can reuse the decoded graph while it remains reachable.
            Volatile.Write(ref cached, new WeakReference<GRepData>(geometry));
            return geometry;
        }

        private GRepData? ReadDeferredQuantities()
        {
            if (quantitySource?.TryGetTarget(out var original) == true) return original.CoarseQuantities;
            if (source != null) return ReadSource().CoarseQuantities;
            // The quantity view is decoded from the bytes of the block alone, as the first decode's deferred view would be: the
            // block is not decoded at its own detail level again only to make that view.
            var (data, start) = block.Read();
            int end = (int)Math.Min((long)start + 16 + size, data.Length);
            using var silenceReplay = DiagnosticSink.Use(TextWriter.Null);
            return GRepParserV2.CoarseQuantityFactory(data.AsSpan(start, end - start).ToArray(), size, nativeWallBody)();
        }

        private GRepData ReadSource()
        {
            if (source != null) archive?.RecordSourceReplay();
            var (data, start) = block.Read();
            // The initial decode already reported this block's diagnostics.
            using var silenceReplay = DiagnosticSink.Use(TextWriter.Null);
            return (source is { } native
                    ? native.Reader.ReadSceneGeometry(data, start, checked((int)size), native.Owner, native.RuntimeId)
                    : GRepParserV2.Parse(data, start, size, nativeWallBody: nativeWallBody, fineCircularEdges: fineCircularEdges, keepSurfaces: keepSurfaces))
                ?? throw new InvalidOperationException("A previously decoded geometry block could not be read from scratch.");
        }
    }

    internal readonly record struct Rank(int VertexCount, int FaceCount, bool Transformed, bool Angled, bool Mapped)
    {
        internal DetailAlternatives Alternatives { get; init; }
        internal bool DetailConditional { get; init; }

        internal static Rank From(GRepData geometry) => new(
            geometry.Faces.Sum(face => face.Vertices?.Count ?? 0),
            geometry.Faces.Count,
            geometry.Transform != null,
            geometry.Faces.Any(face => Math.Abs(face.XVector[0]) > 0.01 && Math.Abs(face.XVector[1]) > 0.01),
            geometry.Instances.Count != 0)
            { Alternatives = GetVisibleAlternatives(geometry), DetailConditional = geometry.HasDetailLevelAlternatives };
    }

    internal GRepData this[uint id]
    {
        get => entries[id].Read();
        set => Set(id, value);
    }

    internal int Count => entries.Count;
    internal IEnumerable<uint> Keys => entries.Keys;
    internal IEnumerable<GRepData> Values => entries.Values.Select(entry => entry.Read());
    internal bool ContainsKey(uint id) => entries.ContainsKey(id);
    internal bool Remove(uint id) => entries.Remove(id);
    internal IReadOnlyList<GRepInstance> Instances(uint id) => entries[id].Instances;
    internal void Clear() => entries.Clear();
    internal void TrimExcess() => entries.TrimExcess();

    internal void Set(uint id, GRepData value, PartitionChunks.Block? block = null, uint size = 0,
        bool nativeWallBody = false, SourceRecord? source = null, ReadOnlyMemory<byte> encoded = default,
        Rank? deferredSceneRank = null, ProjectReferences? references = null) =>
        entries[id] = block is { } stored
            ? new(null, new Replay(stored, size, value, nativeWallBody, RecordProjectReferences, archive,
                fineCircularEdges, keepSurfaces, source, encoded, deferredSceneRank, references))
            : new(value, null);

    /// <summary>The stored block of <paramref name="id"/> holds <paramref name="transform"/>, not a copy of it. Transforms are only read.</summary>
    internal void ShareTransform(uint id, double[] transform)
    {
        if (entries.TryGetValue(id, out var entry)) entry.Stored?.ShareTransform(transform);
    }

    internal bool TryGetBoundingBox(uint id, out double[]? box)
    {
        bool found = entries.TryGetValue(id, out var entry);
        box = found ? entry.BoundingBox : null;
        return found;
    }

    internal bool TryAdd(uint id, GRepData value, PartitionChunks.Block? block, uint size,
        PendingBody encoded = default)
    {
        if (entries.ContainsKey(id)) return false;
        Set(id, value, block, size, encoded: encoded.Bytes, deferredSceneRank: encoded.DeferredRank,
            references: encoded.References);
        return true;
    }

    // Replay restores faces from the archive or the original record without retaining Source.
    // Only a resident block can own source bytes that an undrawn element needs to detach.
    internal IEnumerable<KeyValuePair<uint, GRepData>> ResidentBlocks()
    {
        foreach (var (id, entry) in entries)
            if (entry.Resident != null) yield return new(id, entry.Resident);
    }

    internal readonly record struct PlacementInfo(int FaceCount, int SymbolElemId, double[]? InstanceTransform,
        IReadOnlyList<GRepInstance> Instances)
    {
        internal PlacementInfo(GRepData block) : this(block.FaceCount, block.SymbolElemId, block.InstanceTransform, block.Instances) { }
    }

    // Use the current links, including any merged after the geometry was archived.
    internal PlacementInfo? PlacementOf(uint id)
    {
        if (!entries.TryGetValue(id, out var entry)) return null;
        if (entry.Stored is { } replay) return new(replay.FaceCount, replay.Symbol, replay.Transform, replay.Instances);
        return new(entry.Resident!);
    }

    internal void ReportArchive() => archive?.Report();

    internal bool TryGetValue(uint id, [NotNullWhen(true)] out GRepData? value)
    {
        value = entries.TryGetValue(id, out var entry) ? entry.Read() : null;
        return value != null;
    }

    internal GRepData? GetValueOrDefault(uint id) => TryGetValue(id, out var value) ? value : null;

    /// <summary>A block as the faces left to demand keep it (ParsingState.PlacedFaceSource), from the read to the store of their
    /// blocks alone (<see cref="Hold"/>). A block in the scratch of the read is not decoded for that: it stays there until the
    /// store is made, which copies its bytes, and is decoded from them when the faces are read.</summary>
    internal readonly struct Kept
    {
        private readonly Entry entry;

        private Kept(Entry entry) => this.entry = entry;

        internal IReadOnlyList<GRepInstance> Instances => entry.Instances;

        /// <summary>The block of <paramref name="id"/> as <paramref name="store"/> holds it now; false when it holds none.</summary>
        internal static bool TryGet(GRepBlockStore store, uint id, bool keepSourceBytes, out Kept kept)
        {
            if (!store.entries.TryGetValue(id, out var entry))
            {
                kept = default;
                return false;
            }
            // Native reads can reuse the decoded graph across placements. In the browser
            // the graph can exhaust the linear heap before the next symbol is placed.
            kept = new(entry.Stored is { } replay && !replay.CanHold(keepSourceBytes) ? new Entry(entry.Read(), null) : entry);
            return true;
        }

        /// <summary>A store of these blocks alone, that reads nothing the read releases.</summary>
        internal static GRepBlockStore Hold(IEnumerable<KeyValuePair<uint, Kept>> blocks)
        {
            var store = new GRepBlockStore();
            foreach (var (id, block) in blocks)
            {
                block.entry.Stored?.Hold();
                store.entries[id] = block.entry;
            }
            return store;
        }
    }

    internal bool TryGetFinePlacement(uint id, out GRepData? local, out IReadOnlyList<GRepInstance> instances)
    {
        local = null;
        instances = [];
        if (!entries.TryGetValue(id, out var entry)) return false;

        if (entry.Stored is { FaceCount: 0 } stored)
        {
            instances = stored.Instances;
            archive?.RecordTopologyPlacement();
        }
        else
        {
            local = entry.Read();
            instances = local.Instances;
        }

        return true;
    }

    internal sealed record PlacementBox(double[]? Bounds, int Material, int Style)
    {
        internal static PlacementBox From(GRepData block)
        {
            var (material, style) = ElementBuilder.MostFrequentMaterialAndStyle(block);
            return new(block.BoundingBox, material, style);
        }
    }

    internal readonly record struct FinePlacement(GeometryData? Local, PlacementBox? Box, IReadOnlyList<GRepInstance> Instances);

    // What the faces built for the placements of a symbol may have cost to make, counted in the allocations of the replay and the
    // build, before older symbols leave the cache. Models place many distinct symbols, so a cache of a few megabytes drops many of
    // them before their next placement. The cache lives only while the model is built, so it does not add to the memory the export
    // holds after.
    internal const long FinePlacementCacheBytes = 256L << 20;

    internal void BeginFinePlacementCache(Func<GRepData, GeometryData?> build, long limit = FinePlacementCacheBytes)
    {
        if (archive != null) finePlacements = new(build, limit);
    }

    internal void EndFinePlacementCache(bool report = false)
    {
        var cache = finePlacements;
        finePlacements = null;
        if (report && cache != null) cache.Report();
    }

    internal bool TryGetCachedFinePlacement(uint id, double[] transform, int faceBudget, out FinePlacement placement)
    {
        if (finePlacements != null && entries.TryGetValue(id, out var entry) && entry.Stored is { FaceCount: > 0 } replay)
        {
            placement = finePlacements.Get(replay, transform, faceBudget);
            return true;
        }
        placement = default;
        return false;
    }

    private sealed class FinePlacementCache(Func<GRepData, GeometryData?> build, long limit)
    {
        private const int MaxEntries = 4096;
        private readonly record struct Item(Replay Source, GeometryData? Local, int FaceCount, long Bytes);
        private readonly Dictionary<Replay, LinkedListNode<Item>> bySource = [];
        private readonly LinkedList<Item> recent = [];
        private long bytes, peak, hits, requests;

        internal FinePlacement Get(Replay source, double[] transform, int faceBudget)
        {
            lock (bySource)
            {
                requests++;
                if (source.Box is { } box && UseBox(source.FaceCount))
                {
                    hits++;
                    return new(null, box, source.Instances);
                }
                if (bySource.TryGetValue(source, out var node) && !UseBox(node.Value.FaceCount))
                {
                    recent.Remove(node);
                    recent.AddFirst(node);
                    hits++;
                    // Links may have been merged since the local faces were cached.
                    return new(node.Value.Local, null, source.Instances);
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                var block = source.Read(out bool restored);
                if (UseBox(block.FaceCount))
                    return new(null, source.Box ??= PlacementBox.From(block), block.Instances);
                var local = build(block);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                // Charge all allocations of a fresh replay and conversion. A weak-cache hit
                // can reference older arrays whose allocations cannot be charged here.
                if (restored && allocated > 0 && allocated <= limit)
                {
                    while (bySource.Count == MaxEntries || bytes > limit - allocated)
                    {
                        var oldest = recent.Last!;
                        recent.RemoveLast();
                        bySource.Remove(oldest.Value.Source);
                        bytes -= oldest.Value.Bytes;
                    }
                    bySource.Add(source, recent.AddFirst(new Item(source, local, block.FaceCount, allocated)));
                    bytes += allocated;
                    peak = Math.Max(peak, bytes);
                }
                return new(local, null, block.Instances);
            }

            bool UseBox(int count) => count > faceBudget && ElementBuilder.IsRescaledPlacement(transform);
        }

        internal void Report() => Console.WriteLine($"IOExtend symbol placement cache: {hits}/{requests} hits, {peak} charged bytes");
    }

    internal bool TryGetRank(uint id, out Rank rank)
    {
        bool found = entries.TryGetValue(id, out var entry);
        rank = found ? entry.Rank : default;
        return found;
    }

    internal static DetailAlternatives GetVisibleAlternatives(GRepData geometry)
    {
        DetailAlternatives alternatives = 0;
        if (geometry.Coarse != null) alternatives |= DetailAlternatives.Coarse;
        if (geometry.Medium != null) alternatives |= DetailAlternatives.Medium;
        return alternatives;
    }

    /// <summary>Checks the retained detail flags and links before replaying the geometry of an element or symbol.</summary>
    internal bool HasDetailAlternative(uint id, DetailAlternatives alternatives, HashSet<uint> visited)
    {
        if (!entries.TryGetValue(id, out var entry)) return false;
        if (entry.HasAlternative(alternatives)) return true;
        foreach (var instance in entry.Instances)
            if (instance.SymbolElemId > 0 && visited.Add((uint)instance.SymbolElemId)
                && HasDetailAlternative((uint)instance.SymbolElemId, alternatives, visited))
                return true;
        return false;
    }

    internal void MergeInstances(uint id, List<GRepInstance> source)
    {
        var entry = entries[id];
        if (entry.Resident is { } resident) BlockParser.MergeGRepInstances(resident, source);
        else entry.Stored!.MergeInstances(source);
    }

    internal readonly record struct ProjectReferences(int[] Elements, uint[] Styles);

    // The byte range belongs to the current worker reply. Replay copies it into the archive
    // before the queue can reuse its buffer. Only the summary survives that copy.
    internal readonly record struct PendingBody(ReadOnlyMemory<byte> Bytes, Rank? DeferredRank = null,
        ProjectReferences? References = null);

    internal bool HasArchivedProjectReferences(uint id) =>
        entries.TryGetValue(id, out var entry) && entry.Stored?.References != null;

    internal void VisitProjectReferences(uint id, Action<long> element, Action<uint> style)
    {
        if (!entries.TryGetValue(id, out var entry)) return;
        if (entry.Stored is { References: { } references } replay)
        {
            VisitPlacement(replay.Symbol, replay.Instances, element);
            foreach (int value in references.Elements) element(value);
            foreach (uint value in references.Styles) style(value);
            return;
        }

        var geometry = entry.Read();
        VisitPlacement(geometry.SymbolElemId, geometry.Instances, element);
        VisitStaticReferences(geometry, element, style);
    }

    internal static ProjectReferences CaptureProjectReferences(GRepData geometry)
    {
        HashSet<int>? elements = null;
        HashSet<uint>? styles = null;
        VisitStaticReferences(geometry,
            id => { if (id > 0) (elements ??= []).Add((int)id); },
            id => (styles ??= []).Add(id));
        return new(elements is null ? [] : [.. elements], styles is null ? [] : [.. styles]);
    }

    private static void VisitStaticReferences(GRepData geometry, Action<long> element, Action<uint> style)
    {
        VisitFaces(geometry);
        // Only the detail alternatives that the project dependency walk uses.
        VisitAlternative(geometry.Coarse);
        VisitAlternative(geometry.Medium);

        void VisitAlternative(GRepData? alternative)
        {
            if (alternative is null) return;
            VisitPlacement(alternative.SymbolElemId, alternative.Instances, element);
            VisitFaces(alternative);
        }

        void VisitFaces(GRepData data)
        {
            foreach (var face in data.Faces)
            {
                if (face.RenderStyleId is > 0 and int material) element(material);
                if (face.GeometryStyle > 0) style((uint)face.GeometryStyle);
            }
        }
    }

    private static void VisitPlacement(int symbol, List<GRepInstance> instances, Action<long> element)
    {
        element(symbol);
        foreach (var instance in instances) element(instance.SymbolElemId);
    }

    internal IEnumerable<uint> ReferencedSymbols()
    {
        foreach (var entry in entries.Values)
            foreach (var instance in entry.Instances)
                if (instance.SymbolElemId > 0) yield return (uint)instance.SymbolElemId;
    }

    internal IEnumerable<uint> BlockOnlyCandidates(HashSet<uint> referencedSymbols)
    {
        foreach (var (id, entry) in entries)
            if (entry.FaceCount >= 4 || referencedSymbols.Contains(id)) yield return id;
    }

    public IEnumerator<KeyValuePair<uint, GRepData>> GetEnumerator()
    {
        foreach (var (id, entry) in entries) yield return new(id, entry.Read());
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
