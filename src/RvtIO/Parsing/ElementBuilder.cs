using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RvtIO.Geometry;
using RvtIO.Internal;
using RvtIO.Lookup;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal sealed record DirectSymbol(GeometryData Local, IReadOnlyList<GeoFace>? Stored);

    internal enum GeometryDetail { Fine, Coarse, Medium, CoarseQuantities }

    /// <summary>Graphics that are one placement and no faces of their own place the instance; a site read builds no transform for it.</summary>
    internal static double? PlacementOriginZ(GRepData source) =>
        source is { FaceCount: 0, Instances: [{ Transform.Length: >= 12 } own] } ? own.Transform[11] : null;

    internal static void AttachGRepGeometry(Element element, GRepData source, ParsingState state, DirectSymbol? directSymbol = null)
    {
        // ApplyHeaderBoundingBoxes uses the element header outline. The tight box stays on the geometry.
        element.Geometry = BuildGeometryData(source, state.SeparateFacesWithDistinctOpenings, includeEdgesAndInstances: true, state.Placements, state.Vectors);
        ExpandInstanceGeometry(element, source, state, directSymbol: directSymbol);
    }

    /// <summary>
    /// Family instance (GInstance GRep): replace the element's placeholder geometry with the
    /// SYMBOL's mesh placed by the instance transform (IfcMappedItem architecture); symbols may
    /// nest (compose transforms up to 4 levels).
    /// </summary>
    private static void ExpandInstanceGeometry(Element elem, GRepData grep, ParsingState state,
        GeometryDetail detail = GeometryDetail.Fine, DirectSymbol? directSymbol = null, uint? deferFor = null)
    {
        AddResolvedBodyViewLines(elem, grep, state);
        if (grep.Instances.Count == 0) return;
        elem.Geometry ??= new GeometryData();
        int ownFaceCount = elem.Geometry.Faces.Count;
        int lastNode = LastFaceNode(elem.Geometry.Faces);
        var expandedTopLevel = new List<GeoInstance>();
        double[]? clipBounds = null;
        var placedBox = new StrongBox<bool>();
        var unresolvedNested = new StrongBox<bool>();
        foreach (var instance in grep.Instances)
        {
            // A direct scene symbol has no children. Its edges and instance links
            // are not read by the transform, so the local face list is sufficient.
            var direct = directSymbol?.Local;
            var cache = state.ScratchPlacementCorners;
            var corners = direct == null ? null : cache?.Get(direct);
            if (deferFor is uint owner && detail == GeometryDetail.Fine && state.PlacedFaces != null
                && !state.KeepExportProvenance
                && grep.Instances.Count == 1 && ownFaceCount == 0 && grep.FaceCount == 0
                && !FinalizationReadsFaces(elem.CategoryId) && !BuildReadsFacesOfTheBlock(elem.CategoryId)
                && instance.SymbolElemId > 0 && instance.Transform.Length >= 12
                && state.GrepBlocks.PlacementOf((uint)instance.SymbolElemId) is { Instances.Count: 0 })
            {
                // An ungrouped placement can still reuse a cached local symbol.
                if (direct == null && state.GrepBlocks.TryGetCachedFinePlacement((uint)instance.SymbolElemId,
                    instance.Transform, ScaledComponentFaceBudget, out var cached)
                    && cached is { Local: { Faces.Count: >= 3 } single, Box: null, Instances.Count: 0 })
                {
                    direct = single;
                    corners = cache?.Get(single);
                }
                // A second, transform-only placement is never added to three or more faces.
                if (direct != null && WholePlacementFacts(direct.Faces, instance.Transform, grep.BoundingBox,
                    out _, out _, cache, corners) is { } facts)
                {
                    AppendWholePlacement(elem.Geometry, direct, instance, state);
                    LeavePlacedFacesToDemand(elem, owner, grep, state, transformOnly: true, known: facts);
                    return;
                }
            }
            // A whole direct symbol already has its polygons in the archive. Keep only
            // the placed topology and the facts needed before a page is read.
            if (directSymbol?.Stored != null && ownFaceCount == 0 && grep.Instances.Count == 1
                && WholePlacementFacts(directSymbol.Local.Faces, instance.Transform, grep.BoundingBox,
                    out bool untaken, out bool bypass, cache, corners) is { } whole
                && GeometryFaceStore.PlacedFaces(directSymbol.Stored, whole.Count, instance,
                    bypass ? null : grep.BoundingBox) is { } pages)
            {
                AppendWholePlacement(elem.Geometry, directSymbol.Local, instance, state);
                elem.Geometry.ArchiveWholePlacement(pages, whole, untaken);
                return;
            }
            var placed = direct is { Faces.Count: > 0 } local
                ? TransformGeometry(local, instance.Transform, areaOnly: false, omitUnassignedNodes: true,
                    corners: corners)
                : BuildPlacedSymbolGeometry(
                    instance.SymbolElemId, instance.Transform, state, new HashSet<int>(), placedBox: placedBox,
                    unresolvedNested: unresolvedNested, detail: detail, computeBounds: false);
            if (placed == null)
            {
                elem.Geometry.UnresolvedSymbol = true;
                LogUnresolvedSymbol(elem, instance.SymbolElemId, "no-geometry", state);
                continue;
            }
            if (detail != GeometryDetail.CoarseQuantities)
            {
                var uncut = placed;
                placed = ClipGeometryToBounds(placed, grep.BoundingBox, out bool clipped, ownsSource: true);
                if (clipped) elem.Geometry.PlacedSymbolClipped = true;
                // An out-of-bounds hole can bypass clipping for the entire instance.
                // Remember that decision across all pages of the symbol.
                else if (!ReferenceEquals(uncut, placed)) clipBounds = grep.BoundingBox;
            }
            if (placed == null) { LogUnresolvedSymbol(elem, instance.SymbolElemId, "clipped-away", state); continue; }
            AppendPlacedGeometry(elem.Geometry, placed, ref lastNode, instance.NodeOrder);
            expandedTopLevel.Add(new GeoInstance
            {
                SymbolId = instance.SymbolElemId,
                Transform = state.Placements.Share(instance.Transform),
            });
        }
        DeduplicateExactFaces(elem.Geometry);
        if (placedBox.Value) elem.Geometry.PlacedSymbolBox = true;
        if (unresolvedNested.Value) elem.Geometry.UnresolvedSymbol = true;
        if (ownFaceCount == 0 && expandedTopLevel.Count > 0)
            elem.Geometry.ExactMappedInstances = expandedTopLevel;
        if (directSymbol?.Stored != null && ownFaceCount == 0 && grep.Instances.Count == 1 && !elem.Geometry.PlacedSymbolClipped)
            GeometryFaceStore.ArchivePlacement(elem.Geometry, directSymbol.Stored, grep.Instances[0], clipBounds);
    }

    private static void AppendWholePlacement(GeometryData target, GeometryData symbol, GRepInstance instance, ParsingState state)
    {
        var topology = TransformGeometry(symbol, instance.Transform, areaOnly: false,
            omitUnassignedNodes: true, corners: null, topologyOnly: true)!;
        AppendPlacedGeometry(target, topology, instance.NodeOrder);
        target.ExactMappedInstances =
            [new GeoInstance { SymbolId = instance.SymbolElemId, Transform = state.Placements.Share(instance.Transform) }];
    }

    /// <summary>A joined or cut back instance keeps its own body, so the lines its family draws come from the graphics it
    /// embeds for that cut, or else from the symbol the body was resolved from.</summary>
    internal static void AddResolvedBodyViewLines(Element elem, GRepData grep, ParsingState state)
    {
        if (grep.ResolvedBodySource is not { } source || elem.Geometry?.ViewFacingLines is { Count: > 0 }
            || !IsRigidPlacement(source.Transform)) return;
        var lines = source.ViewFacingLines
            ?? state.GrepBlocks.GetValueOrDefault((uint)source.SymbolElemId)?.ViewFacingLines;
        if (lines is { Count: > 0 })
            (elem.Geometry ??= new GeometryData()).ViewFacingLines =
                lines.Select(line => PlaceViewLine(line, source.Transform)).ToList();
    }

    private static ViewFacingLine PlaceViewLine(ViewFacingLine line, double[] t)
    {
        double[] Turn(double[] v) =>
        [
            v[0] * t[0] + v[1] * t[1] + v[2] * t[2],
            v[0] * t[3] + v[1] * t[4] + v[2] * t[5],
            v[0] * t[6] + v[1] * t[7] + v[2] * t[8],
        ];
        double[] Move(double[] p)
        {
            var turned = Turn(p);
            return [t[9] + turned[0], t[10] + turned[1], t[11] + turned[2]];
        }
        return line with
        {
            Start = Move(line.Start), End = Move(line.End), Axis = Turn(line.Axis),
            HiddenAlong = line.HiddenAlong?.Select(Turn).ToArray(),
        };
    }

    /// <summary>With <see cref="RvtReaderOptions.PlacedFacesOnDemand"/>: an element whose geometry is exactly its symbols placed,
    /// whole, gives up the faces it was just given. They are built again by the same two placements, from the same blocks, when
    /// <see cref="GeometryData.Faces"/> is read; the facts kept are what the readers on the way to a scene ask of the faces.
    /// Symbols clipped to the box of the element are drawn from these faces, so they stay, unless the element is never drawn
    /// (see <see cref="FacesAreNeverRead"/>): the same placements clip them the same when they are read.</summary>
    private static void LeavePlacedFacesToDemand(Element elem, uint elemId, GRepData? grep, ParsingState state,
        bool transformOnly, GeometryData.FaceFacts? known = null)
    {
        if (state.PlacedFaces is not { } source
            || elem.Geometry is not { ExactMappedInstances.Count: > 0, PlacedSymbolBox: false } geometry
            || geometry.PlacedSymbolClipped && !FacesAreNeverRead(elem, elemId, state)
            || geometry.FacesOnDemand != null || known == null && geometry.Faces.Count == 0)
        {
            if (known != null) throw new InvalidOperationException("Missing source for a deferred placement.");
            return;
        }

        // what the two placements read: the block of the element and, through every nested instance, the blocks of the symbols
        var roots = new List<uint>(2);
        if (grep != null) roots.Add(elemId);
        if (transformOnly && state.FamilyInstanceTransforms.TryGetValue(elemId, out var placement) && placement.SymbolId > 0)
            roots.Add((uint)placement.SymbolId);
        // A symbol cut down to a few faces would have its whole block held for those few: clipped faces are given up only
        // when they are at least as many as the faces of the blocks that build them again. Every block counts, also one
        // that another element holds already, so that the answer does not depend on the order the elements are built in.
        if (geometry.PlacedSymbolClipped)
        {
            var read = new HashSet<uint>();
            long held = 0;
            void Count(uint owner)
            {
                if (!read.Add(owner) || state.GrepBlocks.PlacementOf(owner) is not { } block) return;
                held += block.FaceCount;
                foreach (var instance in block.Instances)
                    if (instance.SymbolElemId > 0) Count((uint)instance.SymbolElemId);
            }
            foreach (uint root in roots) Count(root);
            if (held > geometry.Faces.Count) return;
        }
        foreach (uint root in roots) Keep(root, state.GrepBlocks, source.Blocks);
        static void Keep(uint owner, GRepBlockStore decoded, System.Collections.Concurrent.ConcurrentDictionary<uint, GRepBlockStore.Kept> kept)
        {
            if (!GRepBlockStore.Kept.TryGet(decoded, owner, OperatingSystem.IsBrowser(), out var block) || !kept.TryAdd(owner, block)) return;
            foreach (var instance in block.Instances)
                if (instance.SymbolElemId > 0) Keep((uint)instance.SymbolElemId, decoded, kept);
        }

        if (geometry.PlacedSymbolClipped) Interlocked.Increment(ref source.LeftClipped.Value);
        // Only curtain members need the shell during scene finalization. If the category
        // is resolved later, OfSingleClosedShell can measure the restored faces then.
        bool measureShell = state.KeepExportProvenance || IsCurtainMember(elem.CategoryId);
        geometry.LeaveFacesToDemand(known ?? FactsOf(geometry, geometry.Faces, measureShell),
            PlacedFacesOf(source, ownBlock: grep != null, elemId, elem.Id, transformOnly));
    }

    // A method of its own: the delegate holds its arguments and nothing else, so not the state of the read, nor the block of the
    // element, which the source holds.
    private static Func<List<GeoFace>> PlacedFacesOf(ParsingState.PlacedFaceSource source, bool ownBlock, uint elemId, int id, bool transformOnly) => () =>
    {
        Interlocked.Increment(ref source.Rebuilt.Value);
        var again = new Element { Id = id };
        var from = source.State;
        if (ownBlock)
        {
            // kept with the blocks of the symbols when the faces were left to demand
            if (!from.GrepBlocks.TryGetValue(elemId, out var grep))
                throw new InvalidOperationException($"The geometry block of element {id} is not held for its placed faces.");
            again.Geometry = new GeometryData();
            ExpandInstanceGeometry(again, grep, from);
        }
        if (transformOnly) ExpandTransformOnlyInstanceGeometry(again, elemId, from);
        return again.Geometry?.Faces ?? [];
    };

    /// <summary>
    /// Some FamilyInstance records carry their placement transform but no instance GRep block. In
    /// that layout the mesh is owned directly by SymbolId/typeId.
    /// </summary>
    private static void ExpandTransformOnlyInstanceGeometry(
        Element elem, uint elemId, ParsingState state, GeometryDetail detail = GeometryDetail.Fine)
    {
        if (FaceCountOf(elem.Geometry) >= 3) return;
        if (!state.FamilyInstanceTransforms.TryGetValue(elemId, out var fi)) return;
        if (fi.SymbolId <= 0 || fi.SymbolId == elem.Id) return;
        var placedBox = new StrongBox<bool>();
        var unresolvedNested = new StrongBox<bool>();
        var placed = BuildPlacedSymbolGeometry(fi.SymbolId, fi.Trf, state, new HashSet<int>(), placedBox: placedBox,
            unresolvedNested: unresolvedNested, detail: detail);
        if (placed == null)
        {
            if (elem.Geometry != null) elem.Geometry.UnresolvedSymbol = true;
            LogUnresolvedSymbol(elem, fi.SymbolId, "transform-only", state);
            return;
        }
        elem.Geometry ??= new GeometryData();
        bool hadOwnFaces = elem.Geometry.Faces.Count > 0;
        int lastNode = LastFaceNode(elem.Geometry.Faces);
        AppendPlacedGeometry(elem.Geometry, placed, ref lastNode);
        if (placedBox.Value) elem.Geometry.PlacedSymbolBox = true;
        if (unresolvedNested.Value) elem.Geometry.UnresolvedSymbol = true;
        elem.Geometry.Instances ??= new List<GeoInstance>();
        var placement = state.Placements.Share(fi.Trf);
        elem.Geometry.Instances.Add(new GeoInstance
        {
            SymbolId = fi.SymbolId,
            Transform = placement,
        });
        if (!hadOwnFaces)
            elem.Geometry.ExactMappedInstances =
            [new GeoInstance { SymbolId = fi.SymbolId, Transform = placement }];
        // The tight box of the placed symbol, or the one the element's own GRep stores (a
        // transform-only instance of a symbol-less family keeps its record's own box).
        elem.Geometry.BoundingBox = state.GrepBlocks.TryGetBoundingBox(elemId, out var ownBox) && ownBox != null
            ? (double[])ownBox.Clone()
            : placed.BoundingBox;
    }

    /// <summary>
    /// An instance whose own faces are all unfilled (a void helper: the box a louver family cuts)
    /// while its computed symbol (the symbol of its own InstanceInfo) has filled faces: the
    /// symbol's geometry placed by that InstanceInfo's transform is what the current profile
    /// exports.
    /// </summary>
    internal static void AttachComputedSymbolGeometry(Element elem, uint elemId, ParsingState state)
    {
        elem.SerializedComputedSymbolGeometry = null;
        if (!ProductRules.HasOnlyUnfilledFaces(elem)
            || !state.ComputedFamilySymbols.TryGetValue(elemId, out var own)
            || own.BlockCount != 1 || own.Symbol is not { SymbolId: > 0, Transform: { Length: 12 } transform } symbol
            || symbol.SymbolId == elem.Id
            || !state.ComputedSymbolTargetClasses.TryGetValue((uint)symbol.SymbolId, out var target)
            || target is not { BlockCount: 1, ClassId: 1829 }
            || !state.GrepBlocks.TryGetValue((uint)symbol.SymbolId, out var symbolGrep)
            || !symbolGrep.Faces.Any(face => face.GeometryNode > 0 && face.GInfoFlags is uint flags && (flags & ProductRules.FaceFillFlag) != 0))
            return;
        var unresolvedNested = new StrongBox<bool>();
        var placed = BuildPlacedSymbolGeometry(symbol.SymbolId, transform, state, new HashSet<int>(),
            unresolvedNested: unresolvedNested);
        if (placed?.Faces is not { Count: > 0 }) return;
        placed.UnresolvedSymbol = unresolvedNested.Value;
        placed.ExactMappedInstances = [new GeoInstance { SymbolId = symbol.SymbolId, Transform = state.Placements.Share(transform) }];
        // The placed symbol carries the tight box of the instance's decoded geometry; the header
        // outline on Element.BoundingBox is the API envelope.
        if (GeometryBox(elem) is { Length: >= 6 } tightBox) placed.BoundingBox = (double[])tightBox.Clone();
        elem.SerializedComputedSymbolGeometry = placed;
    }

    /// <summary>
    /// RVTIO_SYMBOL_DIAG=&lt;file&gt;: one line per GInstance whose symbol produced no placed
    /// geometry, with the state of the symbol's GRep block (absent, or its face and nested-instance
    /// counts).
    /// </summary>
    internal static readonly string? SymbolDiagPath =
        Environment.GetEnvironmentVariable("RVTIO_SYMBOL_DIAG") is { Length: > 0 } symbolDiag ? symbolDiag : null;

    private static void LogUnresolvedSymbol(Element elem, int symbolId, string reason, ParsingState state)
    {
        if (SymbolDiagPath == null) return;
        string block = state.GrepBlocks.TryGetValue((uint)symbolId, out var symbol)
            ? $"present faces={symbol.FaceCount} instances={symbol.Instances.Count} "
                + $"box=[{string.Join(',', symbol.BoundingBox ?? [])}]"
            : "absent";
        File.AppendAllText(SymbolDiagPath,
            $"instance={elem.Id} symbol={symbolId} reason={reason} symbolElement={(state.Records.ContainsKey((uint)symbolId) ? 1 : 0)} "
            + $"inElemTable={(state.ElemTable.ContainsKey((uint)symbolId) ? 1 : 0)} grep={block}\n");
    }

    /// <summary>
    /// Faces above which a component placed at a rescaled placement is replaced by its serialized
    /// tight box.
    /// </summary>
    internal const int ScaledComponentFaceBudget = 20_000;

    /// <summary>
    /// True for a placement scaled outside the near-unit range the parser accepted before uniform
    /// scales were admitted (squared row length within 0.5.. 2), so nothing placed as before is
    /// affected.
    /// </summary>
    internal static bool IsRescaledPlacement(double[] transform)
    {
        if (transform.Length < 3) return false;
        double length2 = transform[0] * transform[0] + transform[1] * transform[1] + transform[2] * transform[2];
        return length2 <= 0.5 || length2 >= 2;
    }

    /// <summary>
    /// The tight box of a component, placed by <paramref name="transform"/>, as one closed six-face
    /// solid with outward normals; null when the box is missing or degenerate.
    /// </summary>
    internal static GeometryData? BuildPlacedBox(double[]? box, double[] transform,
        int? renderStyleId = null, int geometryStyle = -1)
    {
        if (box is not { Length: >= 6 } || transform.Length < 12
            || box.Take(6).Concat(transform.Take(12)).Any(value => !double.IsFinite(value))
            || box[3] - box[0] <= 1e-9 || box[4] - box[1] <= 1e-9 || box[5] - box[2] <= 1e-9)
            return null;
        double[] Corner(int x, int y, int z) => TransformGeometryPoint(
            [x == 0 ? box[0] : box[3], y == 0 ? box[1] : box[4], z == 0 ? box[2] : box[5]], transform);
        var corners = new[]
        {
            Corner(0, 0, 0), Corner(1, 0, 0), Corner(1, 1, 0), Corner(0, 1, 0),
            Corner(0, 0, 1), Corner(1, 0, 1), Corner(1, 1, 1), Corner(0, 1, 1),
        };
        // Counter-clockwise seen from outside for a placement that keeps handedness.
        int[][] quads = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [3, 7, 6, 2], [0, 4, 7, 3], [1, 2, 6, 5]];
        bool mirrored = transform[0] * (transform[4] * transform[8] - transform[5] * transform[7])
            - transform[1] * (transform[3] * transform[8] - transform[5] * transform[6])
            + transform[2] * (transform[3] * transform[7] - transform[4] * transform[6]) < 0;
        var geometry = new GeometryData { Faces = new List<GeoFace>() };
        foreach (var quad in quads)
        {
            var ring = quad.Select(index => (double[])corners[index].Clone()).ToList();
            if (mirrored) ring.Reverse();
            double[] u = [ring[1][0] - ring[0][0], ring[1][1] - ring[0][1], ring[1][2] - ring[0][2]];
            double[] v = [ring[3][0] - ring[0][0], ring[3][1] - ring[0][1], ring[3][2] - ring[0][2]];
            double uLength = Math.Sqrt(u[0] * u[0] + u[1] * u[1] + u[2] * u[2]);
            double vLength = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            double[] xAxis = [u[0] / uLength, u[1] / uLength, u[2] / uLength];
            double[] yAxis = [v[0] / vLength, v[1] / vLength, v[2] / vLength];
            geometry.Faces.Add(new GeoFace
            {
                OuterVertices = ring,
                Origin = (double[])ring[0].Clone(), XVector = xAxis, YVector = yAxis,
                Normal =
                [
                    xAxis[1] * yAxis[2] - xAxis[2] * yAxis[1],
                    xAxis[2] * yAxis[0] - xAxis[0] * yAxis[2],
                    xAxis[0] * yAxis[1] - xAxis[1] * yAxis[0],
                ],
                Envelope = [0, 0, uLength, vLength],
                Area = uLength * vLength,
                NestedRenderStyleId = renderStyleId,
                GeometryStyle = geometryStyle,
            });
        }
        geometry.BrepSolids = [new GeoBrepSolid { FaceIndices = [0, 1, 2, 3, 4, 5], IsClosed = true }];
        SetGeometryBoundsFromFaces(geometry);
        return geometry;
    }

    private static (double X, double Y, double Z) PlacedPoint(double x, double y, double z, double[] t) =>
        (t[9]  + x * t[0] + y * t[1] + z * t[2],
         t[10] + x * t[3] + y * t[4] + z * t[5],
         t[11] + x * t[6] + y * t[7] + z * t[8]);

    internal static double[] TransformGeometryPoint(double[] point, ReadOnlySpan<double> t) =>
    [
        t[9] + point[0] * t[0] + point[1] * t[1] + point[2] * t[2],
        t[10] + point[0] * t[3] + point[1] * t[4] + point[2] * t[5],
        t[11] + point[0] * t[6] + point[1] * t[7] + point[2] * t[8],
    ];

    internal static Func<GRepData, GeometryData?> CacheScratchSymbolGeometry(bool separateFacesWithDistinctOpenings)
    {
        var cache = new ConditionalWeakTable<GRepData, Lazy<GeometryData?>>();
        ConditionalWeakTable<GRepData, Lazy<GeometryData?>>.CreateValueCallback create = block => new(
            () => BuildGeometryData(block, separateFacesWithDistinctOpenings, includeEdgesAndInstances: false));
        return block => cache.GetValue(block, create).Value;
    }

    // Local faces are immutable during the build. Index shared arrays once, only when
    // another placement actually uses the same representation. World points stay local
    // to each placement and the index must not keep a replayed symbol alive.
    internal sealed class PlacementCornerCache
    {
        internal sealed record Index(int[] Slots, int Count);

        // Each placement owns its scratch until the check finishes, even on early rejection.
        // Only scalar results are retained. No local geometry is kept alive by these buffers.
        internal readonly record struct Corner((double X, double Y, double Z) Point, uint Hash, bool Outside);
        private Corner[]? buffer;
        private readonly HashSet<ulong>?[] rings = new HashSet<ulong>?[16];

        internal GeometryData.FaceFacts? Check(List<GeoFace> faces, double[] t, double[]? bounds,
            Index? index, out bool untaken, out bool bypass)
        {
            int bucket = System.Numerics.BitOperations.Log2((uint)faces.Count);
            var seen = bucket < rings.Length ? Interlocked.Exchange(ref rings[bucket], null) : null;
            seen ??= new(Math.Min(faces.Count, 65536));
            Corner[]? points = null;
            if (index != null && index.Count <= PartitionChunks.Backing.CacheLimit / Unsafe.SizeOf<Corner>())
            {
                points = Interlocked.Exchange(ref buffer, null);
                if (points == null || points.Length < index.Count) points = new Corner[index.Count];
            }
            try
            {
                return CheckPlacement(faces, t, bounds, seen, points, index?.Slots, out untaken, out bypass);
            }
            finally
            {
                if (points != null) Interlocked.Exchange(ref buffer, points);
                if (bucket < rings.Length)
                {
                    seen.Clear();
                    Interlocked.Exchange(ref rings[bucket], seen);
                }
            }
        }

        private readonly ConditionalWeakTable<GeometryData, Lazy<Index?>> entries = new();

        internal Index? Get(GeometryData local)
        {
            if (local.Faces.Count < 2) return null;
            if (entries.TryGetValue(local, out var entry)) return entry.Value;
            entries.GetValue(local, source => new Lazy<Index?>(() => Build(source.Faces)));
            return null;
        }

        // Reuse the lookup across symbols, keeping sizes separate so a very large
        // representation cannot make clearing every subsequent small lookup expensive.
        // One table per size class below 65536 corners. Larger tables are temporary.
        private readonly Dictionary<double[], int>?[] lookups = new Dictionary<double[], int>?[16];

        private Index? Build(List<GeoFace> faces)
        {
            int corners = 0;
            int limit = PartitionChunks.Backing.CacheLimit / (sizeof(int) + IntPtr.Size);
            foreach (var face in faces)
            {
                if (face.OuterVertices is not { Count: >= 3 } ring) continue;
                if (ring.Count > limit - corners) return null;
                corners += ring.Count;
            }
            if (corners == 0) return null;

            int bucket = System.Numerics.BitOperations.Log2((uint)corners);
            var points = bucket < lookups.Length ? Interlocked.Exchange(ref lookups[bucket], null) : null;
            points ??= new(ReferenceEqualityComparer.Instance);
            var slots = new int[corners];
            int next = 0;
            foreach (var face in faces)
            {
                if (face.OuterVertices is not { Count: >= 3 } ring) continue;
                foreach (var point in ring)
                {
                    ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(points, point, out bool found);
                    if (!found) slot = points.Count - 1;
                    slots[next++] = slot;
                }
            }
            int count = points.Count;
            if (bucket < lookups.Length)
            {
                points.Clear();
                Interlocked.Exchange(ref lookups[bucket], points);
            }
            // Store an index only when the repeated coordinate payload alone pays
            // for both the index and the new array of transformed points.
            return (corners - count) * 3 * sizeof(double) > corners * sizeof(int) + count * IntPtr.Size
                ? new Index(slots, count) : null;
        }
    }

    private static GeometryData? LocalSymbolGeometry(GRepData? symbol, ParsingState state)
    {
        if (symbol is not { FaceCount: > 0 }) return null;
        if (state.ScratchSymbolPlacementGeometry is { } scratchCache) return scratchCache(symbol);
        if (state.SymbolPlacementGeometry is not { } cache)
            return BuildGeometryData(symbol, state.SeparateFacesWithDistinctOpenings, includeEdgesAndInstances: false);
        // Only placements of the same representation wait for its local faces.
        return cache.GetOrAdd(symbol, static (block, separate) => new Lazy<GeometryData?>(
            () => BuildGeometryData(block, separate, includeEdgesAndInstances: false)),
            state.SeparateFacesWithDistinctOpenings).Value;
    }

    internal static void ApplyPlanFixtureGraphics(IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            bool siteProjection = element.CategoryId is (int)BuiltIns.BuiltInCategory.OST_ElectricalEquipment
                or (int)BuiltIns.BuiltInCategory.OST_Site or (int)BuiltIns.BuiltInCategory.OST_PlumbingFixtures;
            bool lighting = element.CategoryId == (int)BuiltIns.BuiltInCategory.OST_LightingFixtures;
            if (!siteProjection && !lighting && element.CategoryId != (int)BuiltIns.BuiltInCategory.OST_Furniture
                || element.ValidatedOriginalFamilySymbolId is not int symbolId
                || state.GrepBlocks.GetValueOrDefault((uint)element.Id)?.Instances is not [var placement]
                || placement.SymbolElemId != symbolId
                || !IsRigidPlacement(placement.Transform)
                // A ceiling-hosted light can place the horizontal family symbol with local Z facing down.
                || Math.Abs((lighting ? Math.Abs(placement.Transform[8]) : placement.Transform[8]) - 1) > 1e-9
                || !state.PlanFixtureGraphicsBySymbol.TryGetValue((uint)symbolId, out var source))
                continue;

            var medium = lighting && placement.Transform[8] < 0
                ? source.MediumUndersideProjection ?? source.MediumProjection
                : source.MediumProjection;
            if (element.Geometry is { Faces.Count: > 0 } && medium == null && (!siteProjection || source.CoarseProjection == null))
                continue;

            (double Bottom, double Top)? heightRange = null;
            if (lighting && state.GrepBlocks.GetValueOrDefault((uint)symbolId)?.BoundingBox is { Length: 6 } bounds
                && bounds.All(double.IsFinite) && bounds[0] <= bounds[3] && bounds[1] <= bounds[4] && bounds[2] <= bounds[5])
            {
                // The symbol's tight bounds omit the light distribution outside the body.
                var transform = placement.Transform;
                double bottom = transform[11], top = transform[11];
                for (int axis = 0; axis < 3; axis++)
                {
                    double a = transform[6 + axis] * bounds[axis], b = transform[6 + axis] * bounds[axis + 3];
                    bottom += Math.Min(a, b);
                    top += Math.Max(a, b);
                }
                heightRange = (bottom, top);
            }

            double[] Place(double[] point) => TransformGeometryPoint(point, placement.Transform);
            element.PlacedPlanFixtureGraphics = new(
                source.Lines.Select(line => line with { Start = Place(line.Start), End = Place(line.End) }).ToList(),
                source.Masks.Select(ring => ring.Select(Place).ToList()).ToList(),
                PlaceProjection(medium), siteProjection ? PlaceProjection(source.CoarseProjection) : null)
                { PlacedHeightRange = heightRange };

            PlanFixtureProjection? PlaceProjection(PlanFixtureProjection? projection) => projection == null ? null : new(
                projection.Lines.Select(line => line with { Start = Place(line.Start), End = Place(line.End) }).ToList(),
                projection.Masks.Select(ring => ring.Select(Place).ToList()).ToList())
                { CircularRims = projection.CircularRims?.Select(rim => (Place(rim.Centre), rim.Radius)).ToList() };
        }
    }

    /// <param name="placedBox">Set to true when this symbol or a nested one is replaced by its tight box.</param>
    /// <param name="unresolvedNested">Set to true when a symbol nested in this one, at any depth, placed nothing.</param>
    internal static GeometryData? BuildPlacedSymbolGeometry(
        int symbolId, double[] transform, ParsingState state, HashSet<int> path,
        int scaledComponentFaceBudget = ScaledComponentFaceBudget, StrongBox<bool>? placedBox = null,
        StrongBox<bool>? unresolvedNested = null, GeometryDetail detail = GeometryDetail.Fine,
        bool computeBounds = true)
    {
        if (symbolId <= 0 || transform.Length < 12 || !path.Add(symbolId)) return null;
        try
        {
            GeometryData? own;
            GRepBlockStore.PlacementBox? box;
            IReadOnlyList<GRepInstance> instances;
            bool fine = detail == GeometryDetail.Fine && scaledComponentFaceBudget >= 0;
            if (fine && state.GrepBlocks.TryGetCachedFinePlacement((uint)symbolId, transform, scaledComponentFaceBudget,
                    out var cached))
            {
                (own, box, instances) = cached;
            }
            else
            {
                GRepData? symbol;
                if (fine)
                {
                    if (!state.GrepBlocks.TryGetFinePlacement((uint)symbolId, out symbol, out instances)) return null;
                }
                else
                {
                    if (!state.GrepBlocks.TryGetValue((uint)symbolId, out symbol)) return null;
                    symbol = SelectDetailGeometry(symbol, detail)!;
                    instances = symbol.Instances;
                }
                box = symbol != null && symbol.FaceCount > scaledComponentFaceBudget && IsRescaledPlacement(transform)
                    ? GRepBlockStore.PlacementBox.From(symbol) : null;
                own = box == null ? LocalSymbolGeometry(symbol, state) : null;
            }

            if (box != null)
            {
                if (placedBox != null) placedBox.Value = true;
                return BuildPlacedBox(box.Bounds, transform, box.Material > 0 ? box.Material : null, box.Style);
            }
            // The transformed local geometry already owns its faces and their buffers.
            var result = own?.Faces is { Count: > 0 }
                ? TransformGeometry(own, transform, areaOnly: detail == GeometryDetail.CoarseQuantities,
                    omitUnassignedNodes: true, corners: fine ? state.ScratchPlacementCorners?.Get(own) : null)
                : null;
            int lastNode = result == null || instances.Count == 0 ? 0 : LastFaceNode(result.Faces);
            result ??= new GeometryData();

            foreach (var child in instances)
            {
                var childTransform = ComposeTransforms(transform, child.Transform);
                var placedChild = BuildPlacedSymbolGeometry(
                    child.SymbolElemId, childTransform, state, path, scaledComponentFaceBudget, placedBox,
                    unresolvedNested, detail, computeBounds: false);
                if (placedChild != null) AppendPlacedGeometry(result, placedChild, ref lastNode, child.NodeOrder);
                else if (unresolvedNested != null) unresolvedNested.Value = true;
            }

            if (result.Faces.Count == 0) return null;
            if (computeBounds && detail != GeometryDetail.CoarseQuantities) SetGeometryBoundsFromFaces(result);
            return result;

        }
        finally
        {
            path.Remove(symbolId);
        }
    }

    private static void SetGeometryBoundsFromFaces(GeometryData geometry)
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        bool found = false;
        foreach (var face in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(geometry.Faces))
        {
            foreach (var vertex in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(face.OuterVertices))
            {
                if (vertex.Length < 3 || !double.IsFinite(vertex[0])
                    || !double.IsFinite(vertex[1]) || !double.IsFinite(vertex[2])) continue;
                minX = Math.Min(minX, vertex[0]); maxX = Math.Max(maxX, vertex[0]);
                minY = Math.Min(minY, vertex[1]); maxY = Math.Max(maxY, vertex[1]);
                minZ = Math.Min(minZ, vertex[2]); maxZ = Math.Max(maxZ, vertex[2]);
                found = true;
            }
        }
        geometry.BoundingBox = found ? [minX, minY, minZ, maxX, maxY, maxZ] : null;
    }

    /// <summary>The index of the face that stands for a repeated one: <paramref name="index"/>, the first with the outline, unless
    /// that one is of a node Revit does not take (a negative id) and the repeated one is of a node it takes. The first is then left
    /// out with its node, and the solid would lose the cap it shares with a hidden one, so the first repeat of a taken node is kept
    /// as well (<paramref name="exists"/> is cleared) and stands for the later ones of taken nodes.</summary>
    private static ref int StandingFace(ref int index, scoped ref bool exists, int node, List<GeoFace> faces,
        scoped ref Dictionary<int, int>? takenFaces)
    {
        if (!exists || node <= 0 || faces[index].GeometryNode >= 0) return ref index;
        return ref CollectionsMarshal.GetValueRefOrAddDefault(takenFaces ??= [], index, out exists);
    }

    /// <summary>Whether a drawn repeat can be the other side of a flat interface. Different positive Geometry nodes
    /// establish distinct solids without consulting the decoded shells.</summary>
    private static bool OpposedFace(GeoFace first, int node, bool plain, double[] normal, out bool otherNode)
    {
        // A retained hidden boundary is judged by the drawn face that stands for it: the hidden copy itself never looks out, and
        // the drawn face may be the only one of its solid's cap. A second cap of another solid then keeps its own normal.
        otherNode = node > 0 && first.GeometryNode > 0 && first.GeometryNode != node;
        return node >= 0 && plain && first.GeometryNode >= 0 && IsPlain(first) && Opposite(first.Normal, normal);
    }

    // Drawing chooses the kept indices before all aliases are known. For shell membership, an undrawn copy
    // belongs to the side that the shell actually draws, not necessarily the side it first mapped to.
    private sealed class OpposedShellFaces(Dictionary<int, int> opposed, int[] remap,
        Func<int, (bool Hidden, bool Drawn)> visibility)
    {
        private readonly Dictionary<int, int> _otherSide = ReverseSides(opposed);
        private readonly HashSet<int> _drawn = [];
        private bool _collected;

        private static Dictionary<int, int> ReverseSides(Dictionary<int, int> opposed)
        {
            var sides = new Dictionary<int, int>(opposed.Count * 2);
            foreach (var (first, second) in opposed)
            {
                sides.Add(first, second);
                sides.Add(second, first);
            }
            return sides;
        }

        internal void BeginShell()
        {
            _drawn.Clear();
            _collected = false;
        }

        internal int Map(int record, IReadOnlyList<int> shell)
        {
            int face = remap[record];
            if (!_otherSide.TryGetValue(face, out int other) || !visibility(record).Hidden) return face;
            if (!_collected)
            {
                // Only shells with a hidden alias need a second look. Do not guess a side if the shell
                // lists both drawn caps or if neither cap has drawn evidence in this shell.
                _collected = true;
                foreach (int index in shell)
                    if ((uint)index < (uint)remap.Length && _otherSide.ContainsKey(remap[index]) && visibility(index).Drawn)
                        _drawn.Add(remap[index]);
            }
            return _drawn.Contains(other) && !_drawn.Contains(face) ? other : face;
        }
    }

    /// <summary>Ownership evidence for opposed drawing candidates whose node IDs do not distinguish the solids.</summary>
    private sealed class KeptFaceSolids(int records, Func<int, double[]> normalAt)
    {
        // 1 + the index of the first solid that lists the record, 0 for a record of none.
        private readonly int[] _solid = new int[records];
        private readonly List<int> _repeats = [];
        private readonly Dictionary<int, List<int>> _aliases = [];
        private int _solids;
        private int _kept;

        /// <summary>The number of records given to <see cref="Stand"/>.</summary>
        internal int Records { get; private set; }

        internal void AddSolid(IEnumerable<int> faceRecords)
        {
            _solids++;
            foreach (int record in faceRecords)
                if ((uint)record < (uint)_solid.Length && _solid[record] == 0) _solid[record] = _solids;
        }

        /// <summary>The next record stands in the kept face <paramref name="face"/>.</summary>
        internal void Stand(int face)
        {
            int record = Records++;
            // First occurrences have consecutive kept indices. Only earlier repeats need to be indexed.
            if (face == _kept) { _kept++; return; }
            _repeats.Add(record);
            if (_solid[record] == 0) return;
            ref var aliases = ref CollectionsMarshal.GetValueRefOrAddDefault(_aliases, face, out _);
            (aliases ??= []).Add(record);
        }

        private int FirstRecord(int face)
        {
            // The kth repeat at source index r followed r-k kept faces. Reinsert exactly the
            // repeats that came before this face to recover its original source index.
            int lo = 0, hi = _repeats.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (_repeats[mid] - mid <= face) lo = mid + 1;
                else hi = mid;
            }
            return face + lo;
        }

        /// <summary>Whether <paramref name="record"/> is of a solid, and the side of the kept face that is drawn with the normal
        /// <paramref name="drawn"/> is of other solids only. A record that looks the other way is not on that side.</summary>
        internal bool IsOfOtherSolid(int record, int face, double[] drawn)
        {
            int solid = _solid[record];
            if (solid == 0) return false;
            bool other = false;
            bool IsSameSolid(int index)
            {
                int listed = _solid[index];
                if (listed == 0 || Opposite(drawn, normalAt(index))) return false;
                if (listed == solid) return true;
                other = true;
                return false;
            }
            if (IsSameSolid(FirstRecord(face))) return false;
            if (_aliases.TryGetValue(face, out var aliases))
                foreach (int index in aliases)
                    if (IsSameSolid(index)) return false;
            return other;
        }
    }

    // Whether the face is drawn and not known to be curved: the normal of a patch is only that of its outline.
    private static bool IsPlain(GeoFace face) => face is { EarlierState: false, VoidForm: false, CurvedSurface: false };

    // A face that was placed for its area alone has no normal, and is merged.
    private static bool Opposite(double[] a, double[] b)
    {
        if (a.Length < 3 || b.Length < 3) return false;
        double dot = a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        return dot < 0 && dot * dot > 0.999 * (a[0] * a[0] + a[1] * a[1] + a[2] * a[2]) * (b[0] * b[0] + b[1] * b[1] + b[2] * b[2]);
    }

    // A void form face that a filled face is left out as a repeat of is drawn in its place. Whether that of an untaken node is
    // drawn is known only with all the nodes: the repeats can still make ghost nodes, and a placed copy gets other neighbours.
    private static void StandForRepeated(GeoFace voidFace, int repeatedNode)
    {
        if (repeatedNode < 0) voidFace.VoidFormForUntakenNode = true;
        else voidFace.VoidForm = false;
    }

    /// <summary>
    /// Removes only bit-identical polygon faces after nested GInstance expansion. RVT can serialize
    /// the resolved face beside the same face from its symbol; retaining both creates coincident
    /// IFC shells. See <see cref="StandingFace"/> for the exception. A drawn duplicate can represent the outline in a view.
    /// </summary>
    internal static void DeduplicateExactFaces(GeometryData geometry)
    {
        var sourceFaces = geometry.Faces;
        if (sourceFaces.Count < 2) return;

        // Nested placements can repeat a small set of polygons many times. Bound the
        // initial reservation, then let the dictionary grow with distinct faces only.
        const int MaxInitialFaces = 65_536;
        var faceByKey = SpareDictionary<GeoFace, int>.Take(Math.Min(sourceFaces.Count, MaxInitialFaces), ExactFaceComparer.Instance);
        try
        {
            DeduplicateExactFaces(geometry, sourceFaces, faceByKey);
        }
        finally
        {
            SpareDictionary<GeoFace, int>.Give(faceByKey);
        }
    }

    private static void DeduplicateExactFaces(GeometryData geometry, List<GeoFace> sourceFaces, Dictionary<GeoFace, int> faceByKey)
    {
        var solids = geometry.BrepSolids;
        int[]? oldToNew = null;
        List<GeoFace>? uniqueFaces = null;
        Dictionary<int, int>? takenFaces = null, opposedFaces = null;
        KeptFaceSolids? keptSolids = null;
        // Whether the face looks the other way out of another solid than the ones that have the drawn side of the kept face.
        bool OfOtherSolid(int record, int kept, double[] drawnNormal)
        {
            if (solids is not { Count: > 1 }) return false;
            if (keptSolids == null)
            {
                keptSolids = new(sourceFaces.Count, index => sourceFaces[index].DisplayFace.Normal);
                foreach (var solid in solids) keptSolids.AddSolid(solid.FaceIndices);
            }
            while (keptSolids.Records < record)
                keptSolids.Stand(oldToNew?[keptSolids.Records] ?? keptSolids.Records);
            return keptSolids.IsOfOtherSolid(record, kept, drawnNormal);
        }
        for (int oldIndex = 0; oldIndex < sourceFaces.Count; oldIndex++)
        {
            var face = sourceFaces[oldIndex];
            ref int newIndex = ref CollectionsMarshal.GetValueRefOrAddDefault(
                faceByKey, face, out bool exists);
            newIndex = ref StandingFace(ref newIndex, ref exists, face.GeometryNode, uniqueFaces ?? sourceFaces, ref takenFaces);
            // A placed symbol's face can be a hidden boundary with the face that draws it: the drawn one looks out.
            var drawn = face.DisplayFace;
            if (exists)
            {
                var first = (uniqueFaces ?? sourceFaces)[newIndex].DisplayFace;
                if (OpposedFace(first, drawn.GeometryNode, IsPlain(drawn), drawn.Normal, out bool otherNode)
                    && (otherNode || OfOtherSolid(oldIndex, newIndex, first.Normal)))
                    newIndex = ref CollectionsMarshal.GetValueRefOrAddDefault(opposedFaces ??= [], newIndex, out exists);
            }
            if (!exists)
            {
                newIndex = uniqueFaces?.Count ?? oldIndex;
                uniqueFaces?.Add(face);
            }
            else if (uniqueFaces == null)
            {
                // All preceding faces kept their positions. Only a duplicate requires a new list and a remap.
                uniqueFaces = new List<GeoFace>(sourceFaces.Count);
                for (int index = 0; index < oldIndex; index++) uniqueFaces.Add(sourceFaces[index]);
                if (solids is { Count: > 0 })
                {
                    oldToNew = new int[sourceFaces.Count];
                    for (int index = 0; index < oldIndex; index++) oldToNew[index] = index;
                }
            }
            // As in the build of one block: a void form face that is kept stands for a repeated one that is drawn, and a drawn
            // copy stands in for a hidden face only. A placed symbol repeats the uncut faces of a cut solid too, and what the
            // cut retired stays undrawn.
            if (exists && !drawn.EarlierState && uniqueFaces![newIndex] is { VoidForm: true } kept)
            {
                if (drawn.VoidForm) kept.VoidFormForUntakenNode |= drawn.VoidFormForUntakenNode;
                else StandForRepeated(kept, drawn.GeometryNode);
            }
            if (exists && !uniqueFaces![newIndex].Retired && uniqueFaces[newIndex].DisplayFace.EarlierState
                && !drawn.EarlierState && !drawn.VoidForm && (drawn.GeometryNode >= 0 || uniqueFaces[newIndex].GeometryNode < 0))
            {
                var retained = uniqueFaces[newIndex].Copy();
                retained.DrawnDuplicate = drawn;
                uniqueFaces[newIndex] = retained;
            }
            if (oldToNew != null) oldToNew[oldIndex] = newIndex;
        }
        if (uniqueFaces == null) return;
        geometry.Faces = uniqueFaces;

        if (oldToNew == null) return;
        var shellFaces = opposedFaces == null ? null : new OpposedShellFaces(opposedFaces, oldToNew, index =>
        {
            var drawn = sourceFaces[index].DisplayFace;
            return (drawn.HiddenByVisibility && !drawn.Retired, drawn.GeometryNode >= 0 && IsPlain(drawn));
        });
        var solidKeys = new HashSet<string>(StringComparer.Ordinal);
        var uniqueSolids = new List<GeoBrepSolid>();
        var taken = new HashSet<int>();
        foreach (var solid in solids!)
        {
            var mapped = new List<int>(solid.FaceIndices.Count);
            taken.Clear();
            shellFaces?.BeginShell();
            foreach (int index in solid.FaceIndices)
            {
                if ((uint)index >= oldToNew.Length) continue;
                int face = shellFaces?.Map(index, solid.FaceIndices) ?? oldToNew[index];
                if (taken.Add(face)) mapped.Add(face);
            }
            Ordering.Ascending(CollectionsMarshal.AsSpan(mapped));
            if (mapped.Count < 4) continue;
            string key = $"{solid.IsClosed}:{string.Join(',', mapped)}";
            if (solidKeys.Add(key))
                uniqueSolids.Add(new GeoBrepSolid { FaceIndices = Exact(mapped), IsClosed = solid.IsClosed });
        }
        geometry.BrepSolids = uniqueSolids.Count > 0 ? uniqueSolids : null;
    }

    /// <summary>The list without the room it was given for the numbers that were then left out: a model keeps one such
    /// list for every solid.</summary>
    // Nearly every solid holds a run of faces: a run is kept as its first index and its length, anything else as a list with no spare room.
    private static FaceIndexList Exact(List<int> list) => FaceIndexList.Compact(list);

    // Placed faces are normally constructed, clipped, deduplicated and then dropped.
    // Only defer the entire list if each outer ring survives and the rings
    // are all distinct in world coordinates after clipping. The same local corners can coincide
    // after rounding the placement, even under an orthogonal transform.
    internal static GeometryData.FaceFacts? WholePlacementFacts(List<GeoFace> faces, double[] t, double[]? bounds) =>
        WholePlacementFacts(faces, t, bounds, out _, out _);

    private static GeometryData.FaceFacts? WholePlacementFacts(List<GeoFace> faces, double[] t, double[]? bounds,
        out bool untaken, out bool bypass, PlacementCornerCache? cache = null, PlacementCornerCache.Index? corners = null)
    {
        untaken = bypass = false;
        if (faces.Count < 3 || !IsRigidPlacement(t)) return null;
        if (bounds != null && (bounds.Length != 6 || bounds.Any(value => !double.IsFinite(value))
            || bounds[0] > bounds[3] || bounds[1] > bounds[4] || bounds[2] > bounds[5])) return null;

        if (cache != null) return cache.Check(faces, t, bounds, corners, out untaken, out bypass);
        return CheckPlacement(faces, t, bounds, new(Math.Min(faces.Count, 65536)), null, null, out untaken, out bypass);
    }

    private static GeometryData.FaceFacts? CheckPlacement(List<GeoFace> faces, double[] t, double[]? bounds,
        HashSet<ulong> rings, PlacementCornerCache.Corner[]? points, int[]? slots, out bool untaken, out bool bypass)
    {
        untaken = bypass = false;
        bool outside = false, faceOutside = false, shortened = false;
        int next = 0, filled = 0;
        bool TryMap(double[] p, out (double X, double Y, double Z) mapped, out bool beyond)
        {
            mapped = default;
            beyond = false;
            if (p.Length < 2) return false;
            mapped = PlacedPoint(p[0], p[1], p.Length > 2 ? p[2] : 0, t);
            var (x, y, z) = mapped;
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return false;
            beyond = bounds != null && !InsidePlacement(x, y, z, bounds);
            faceOutside |= beyond;
            return true;
        }

        bool TryCorner(double[] p, out (double X, double Y, double Z) mapped, out ulong hash)
        {
            // Slots are dense in first-use order. Never read a prior placement's coordinates.
            int slot = points == null ? -1 : slots![next++];
            uint code;
            if (slot >= 0 && slot < filled)
            {
                ref readonly var cached = ref points![slot];
                mapped = cached.Point;
                code = cached.Hash;
                faceOutside |= cached.Outside;
            }
            else
            {
                hash = 0;
                if (!TryMap(p, out mapped, out bool beyond)) return false;
                code = unchecked((uint)HashCode.Combine(BitConverter.DoubleToInt64Bits(mapped.X),
                    BitConverter.DoubleToInt64Bits(mapped.Y), BitConverter.DoubleToInt64Bits(mapped.Z)));
                if (points != null) points[filled++] = new(mapped, code, beyond);
            }
            // Accumulate in 64 bits so large symbols rarely fall back on a 32-bit sum collision.
            hash = (ulong)code * code;
            return true;
        }

        bool taken = false;
        foreach (var face in faces)
        {
            faceOutside = false;
            // The drawable copy can have different trim or placement evidence from the solid's face.
            if (face.DrawnDuplicate != null) return null;
            if (face.OuterVertices is not { Count: >= 3 } outer || face.GeometryNode == int.MinValue || face.Normal.Length < 3) return null;
            if (face.ModelPattern is { } pattern && (pattern.Origin.Length < 2 || pattern.U.Length < 3 || pattern.V.Length < 3)) return null;
            if (face.MeshArcs != null)
                foreach (var arc in face.MeshArcs)
                    if (arc.Centre.Length < 2 || arc.X.Length < 3 || arc.Y.Length < 3) return null;
            if (!TryCorner(outer[0], out var first, out ulong sum)) return null;
            var previous = first;
            int count = outer.Count;
            ulong previousHash = sum;
            for (int i = 1; i < outer.Count; i++)
            {
                if (!TryCorner(outer[i], out var current, out ulong hash)) return null;
                // Clipping keeps the first of adjacent equal points. Keep its exact
                // bits for the ring hash even if the signs of zero differ.
                if (current == previous)
                {
                    if (bounds == null) return null;
                    count--;
                    continue;
                }
                previous = current;
                previousHash = hash;
                sum = unchecked(sum + hash);
            }
            if (previous == first)
            {
                if (bounds == null) return null;
                count--;
                sum = unchecked(sum - previousHash);
            }
            if (count < 3) return null;
            shortened |= count != outer.Count;
            sum = unchecked(sum + (uint)count);
            // Equal faces necessarily have the same unordered outer corners, as have the two of solids that touch. A
            // collision only sends this placement through the ordinary comparer.
            if (!rings.Add(sum)) return null;
            if (face.InnerVertices != null)
                foreach (var hole in face.InnerVertices)
                {
                    // TransformGeometry drops short loops before deciding whether
                    // a hole prevents the whole placement from being clipped.
                    if (hole.Count < 3) return null;
                    foreach (var point in hole)
                        if (!TryMap(point, out _, out _)) return null;
                }
            if (faceOutside)
            {
                outside = true;
                // As in ClipGeometryToBounds, a face with a hole reaching outside
                // the box prevents clipping for the entire symbol.
                if (face.InnerVertices is { Count: > 0 }) bypass = true;
            }
            taken |= face.GeometryNode > 0;
            untaken |= face.GeometryNode < 0 || face.VoidFormForUntakenNode;
        }
        // An out-of-bounds hole disables clipping for all faces, including the
        // removal of repeated corners on earlier faces.
        if (outside && (!bypass || shortened)) return null;
        // TransformGeometry does not copy GInfoFlags into a placed polygon.
        return new(faces.Count, taken, false, null) { ShellMeasured = false };
    }

    private sealed class ExactFaceComparer : IEqualityComparer<GeoFace>
    {
        internal static readonly ExactFaceComparer Instance = new();

        public bool Equals(GeoFace? left, GeoFace? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;
            if (left.OuterVertices is { Count: > 0 } outer)
            {
                if (right.OuterVertices is not { Count: > 0 } other || !SameRing(outer, other)) return false;
            }
            else
            {
                if (right.OuterVertices is { Count: > 0 } || PointBits(left.Origin) != PointBits(right.Origin)
                    || PointBits(left.XVector) != PointBits(right.XVector) || PointBits(left.YVector) != PointBits(right.YVector))
                    return false;
                var envelope = left.Envelope ?? [];
                var other = right.Envelope ?? [];
                if (envelope.Length != other.Length) return false;
                for (int i = 0; i < envelope.Length; i++)
                    if (BitConverter.DoubleToInt64Bits(envelope[i]) != BitConverter.DoubleToInt64Bits(other[i])) return false;
            }

            var holes = left.InnerVertices;
            var otherHoles = right.InnerVertices;
            int count = HoleCount(holes);
            if (count != HoleCount(otherHoles)) return false;
            for (int i = 0; i < count; i++)
                if (!SameRing(holes![i], otherHoles![i]))
                    return count > 1 && ExactFaceKey(left) == ExactFaceKey(right);
            return true;
        }

        private static int HoleCount(List<List<double[]>>? holes) =>
            holes is { Count: 1 } && holes[0].Count == 0 ? 0 : holes?.Count ?? 0;

        private static (long X, long Y, long Z) PointBits(double[] point) => (
            point.Length > 0 ? BitConverter.DoubleToInt64Bits(point[0]) : 0,
            point.Length > 1 ? BitConverter.DoubleToInt64Bits(point[1]) : 0,
            point.Length > 2 ? BitConverter.DoubleToInt64Bits(point[2]) : 0);

        private static bool SameRing(List<double[]> left, List<double[]> right)
        {
            int count = left.Count;
            if (count != right.Count) return false;
            int equalInOrder = 0;
            while (equalInOrder < count && PointBits(left[equalInOrder]) == PointBits(right[equalInOrder]))
                equalInOrder++;
            if (equalInOrder == count) return true;

            // Each common prefix point cancels from the two multisets.
            int remaining = count - equalInOrder;
            Span<(long, long, long)> a = remaining <= 64 ? stackalloc (long, long, long)[remaining] : new (long, long, long)[remaining];
            Span<(long, long, long)> b = remaining <= 64 ? stackalloc (long, long, long)[remaining] : new (long, long, long)[remaining];
            for (int i = 0; i < remaining; i++)
            {
                a[i] = PointBits(left[equalInOrder + i]);
                b[i] = PointBits(right[equalInOrder + i]);
            }
            a.Sort();
            b.Sort();
            return a.SequenceEqual(b);
        }

        public int GetHashCode(GeoFace face)
        {
            static int PointHash(double[] point)
            {
                var (x, y, z) = PointBits(point);
                return HashCode.Combine(x, y, z);
            }

            static int RingHash(List<double[]> ring)
            {
                int sum = 0;
                foreach (var point in ring) sum = unchecked(sum + PointHash(point));
                return HashCode.Combine(sum, ring.Count);
            }

            var hash = new HashCode();
            if (face.OuterVertices is { Count: > 0 } outer)
                hash.Add(RingHash(outer));
            else
            {
                hash.Add(PointHash(face.Origin));
                hash.Add(PointHash(face.XVector));
                hash.Add(PointHash(face.YVector));
                if (face.Envelope != null)
                    foreach (double value in face.Envelope) hash.Add(BitConverter.DoubleToInt64Bits(value));
            }
            if (face.InnerVertices is { Count: > 0 } rings && (rings.Count > 1 || rings[0].Count > 0))
            {
                int sum = 0;
                foreach (var ring in rings) sum = unchecked(sum + RingHash(ring));
                hash.Add(sum);
                hash.Add(rings.Count);
            }
            return hash.ToHashCode();
        }
    }

    internal static string ExactFaceKey(GeoFace face)
    {
        static string PointKey(double[] point)
        {
            long x = point.Length > 0 ? BitConverter.DoubleToInt64Bits(point[0]) : 0;
            long y = point.Length > 1 ? BitConverter.DoubleToInt64Bits(point[1]) : 0;
            long z = point.Length > 2 ? BitConverter.DoubleToInt64Bits(point[2]) : 0;
            return $"{x:X16}{y:X16}{z:X16}";
        }

        static string RingKey(IEnumerable<double[]> ring)
            => string.Join(',', ring.Select(PointKey).OrderBy(value => value, StringComparer.Ordinal));

        string outer = face.OuterVertices is { Count: > 0 }
            ? RingKey(face.OuterVertices)
            : $"O:{PointKey(face.Origin)}|X:{PointKey(face.XVector)}|Y:{PointKey(face.YVector)}"
                + $"|E:{string.Join(',', (face.Envelope ?? []).Select(value => BitConverter.DoubleToInt64Bits(value).ToString("X16")))}";
        string inner = face.InnerVertices is { Count: > 0 }
            ? string.Join('|', face.InnerVertices.Select(RingKey)
                .OrderBy(value => value, StringComparer.Ordinal))
            : "";
        return $"{outer}#{inner}";
    }

    /// <summary>Compose two GInstance placements: outer o inner (apply inner first).</summary>
    internal static double[] ComposeTransforms(ReadOnlySpan<double> o, ReadOnlySpan<double> i)
    {
        // rows: basisX(0..2), basisY(3..5), basisZ(6..8), origin(9..11); world = O + x*bX + y*bY +
        // z*bZ
        var r = new double[12];
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 3; col++)
                r[row * 3 + col] = o[row * 3] * i[col]
                    + o[row * 3 + 1] * i[3 + col]
                    + o[row * 3 + 2] * i[6 + col];
            r[9 + row] = o[9 + row] + o[row * 3] * i[9]
                + o[row * 3 + 1] * i[10] + o[row * 3 + 2] * i[11];
        }
        return r;
    }

    /// <summary>
    /// A placement that keeps lengths and angles: orthonormal rows (a rotation, or a mirror image
    /// when the determinant is negative).
    /// </summary>
    internal static bool IsRigidPlacement(ReadOnlySpan<double> t)
    {
        if (t.Length < 12) return false;
        foreach (double v in t)
            if (!double.IsFinite(v)) return false;
        for (int a = 0; a < 3; a++)
            for (int b = a; b < 3; b++)
            {
                double dot = t[a * 3] * t[b * 3] + t[a * 3 + 1] * t[b * 3 + 1] + t[a * 3 + 2] * t[b * 3 + 2];
                if (Math.Abs(dot - (a == b ? 1.0 : 0.0)) > 1e-6) return false;
            }
        return true;
    }

    /// <summary>
    /// Apply a GInstance placement (rows: basisX, basisY, basisZ, origin - 12 doubles) to a
    /// symbol's geometry, producing world-space faces for the instance.
    /// </summary>
    internal static GeometryData? TransformGeometry(GeometryData sym, PlacementMatrix t, bool areaOnly = false,
        bool omitUnassignedNodes = false) => TransformGeometry(sym, t.ToArray(), areaOnly, omitUnassignedNodes);

    /// <inheritdoc cref="TransformGeometry(GeometryData, PlacementMatrix, bool, bool)"/>
    internal static GeometryData? TransformGeometry(GeometryData sym, double[] t, bool areaOnly = false,
        bool omitUnassignedNodes = false) => TransformGeometry(sym, t, areaOnly, omitUnassignedNodes, null);

    private static GeometryData? TransformGeometry(GeometryData sym, double[] t, bool areaOnly,
        bool omitUnassignedNodes, PlacementCornerCache.Index? corners, bool topologyOnly = false)
    {
        if (t.Length < 12) return null;
        double[] MapCoordinates(double x, double y, double z)
        {
            var mapped = PlacedPoint(x, y, z, t);
            return [mapped.X, mapped.Y, mapped.Z];
        }
        double[] Map(double[] p) => MapCoordinates(p[0], p[1], p.Length > 2 ? p[2] : 0);
        double[] MapAxis(double[] axis) =>
        [
            axis[0] * t[0] + axis[1] * t[1] + axis[2] * t[2],
            axis[0] * t[3] + axis[1] * t[4] + axis[2] * t[5],
            axis[0] * t[6] + axis[1] * t[7] + axis[2] * t[8],
        ];
        // Every face with arcs comes here once for each placement of its symbol: no delegates and no copies.
        Arc[]? PlaceArcs(IReadOnlyList<Arc>? arcs)
        {
            if (arcs == null) return null;
            var placed = new Arc[arcs.Count];
            for (int i = 0; i < placed.Length; i++)
            {
                var (centre, x, y, radius, first, last, edge) = arcs[i];
                placed[i] = new Arc(Map(centre), MapAxis(x), MapAxis(y), radius, first, last, edge);
            }
            return placed;
        }
        var mappedOrigin = areaOnly ? [] : MapCoordinates(0, 0, 0);
        bool rigid = IsRigidPlacement(t);
        var outGeo = new GeometryData();
        bool preservesVertical = rigid && Math.Abs(Math.Abs(t[8]) - 1) < 1e-9;
        if (rigid && sym.ViewFacingLines is { Count: > 0 } viewLines)
            outGeo.ViewFacingLines = viewLines.Select(line => PlaceViewLine(line, t)).ToList();
        var solids = sym.BrepSolids;
        var sourceFaces = sym.Faces;
        var placedFaces = outGeo.Faces;
        int facesToPlace = topologyOnly ? 0 : sourceFaces.Count;
        placedFaces.EnsureCapacity(facesToPlace);
        var slots = corners?.Slots;
        var points = corners == null ? null : new double[corners.Count][];
        int nextCorner = 0;
        int[]? faceMap = null;
        // Face indices stay unchanged until the first discarded polygon.
        void DropFace(int index)
        {
            if (solids is not { Count: > 0 } || faceMap != null) return;
            faceMap = new int[sourceFaces.Count];
            for (int previous = 0; previous < index; previous++) faceMap[previous] = previous + 1;
        }

        for (int sourceFaceIndex = 0; sourceFaceIndex < facesToPlace; sourceFaceIndex++)
        {
            var f = sourceFaces[sourceFaceIndex];
            if (f.OuterVertices is not { Count: >= 3 } ov) { DropFace(sourceFaceIndex); continue; }
            var verts = new List<double[]>(ov.Count);
            // Advance over the whole ring even when a nonfinite point drops it early.
            int first = nextCorner;
            nextCorner += ov.Count;
            for (int i = 0; i < ov.Count; i++)
            {
                var w = slots == null ? Map(ov[i]) : (points![slots[first + i]] ??= Map(ov[i]));
                if (!double.IsFinite(w[0]) || !double.IsFinite(w[1]) || !double.IsFinite(w[2])) { verts = null; break; }
                verts.Add(w);
            }
            if (verts == null) { DropFace(sourceFaceIndex); continue; }
            var placed = PlaceFace(f, verts);
            if (f.DrawnDuplicate is { OuterVertices: { Count: >= 3 } outline } drawn)
            {
                var drawnVertices = outline.Select(Map).ToList();
                if (drawnVertices.All(point => double.IsFinite(point[0]) && double.IsFinite(point[1]) && double.IsFinite(point[2])))
                    placed.DrawnDuplicate = PlaceFace(drawn, drawnVertices);
            }
            placedFaces.Add(placed);
            if (faceMap != null) faceMap[sourceFaceIndex] = placedFaces.Count;
        }

        GeoFace PlaceFace(GeoFace f, List<double[]> verts)
        {
            double[] normal = [];
            double[] origin = [];
            if (!areaOnly)
            {
                normal = MapCoordinates(f.Normal[0], f.Normal[1], f.Normal[2]);
                for (int i = 0; i < 3; i++) normal[i] -= mappedOrigin[i];
                origin = (double[])verts[0].Clone();
            }
            List<List<double[]>>? inner = null;
            if (f.InnerVertices is { Count: > 0 })
                inner = f.InnerVertices
                    .Select(loop => loop.Select(Map).ToList())
                    .Where(loop => loop.Count >= 3).ToList();
            return new GeoFace(origin, normal, includePlaneAxes: !areaOnly)
            {
                OuterVertices = verts,
                InnerVertices = inner is { Count: > 0 } ? inner : null,
                Area = f.Area,
                PlaneSurface = f.PlaneSurface,
                // Kept with or without an exact surface: a curved patch is not judged by the normal of its outline after placement.
                CurvedSurface = f.CurvedSurface,
                Surface = rigid ? f.Surface?.Placed(t) : f.Surface?.Scaled(t),
                StoredPoints = f.StoredPoints?.Select(Map).ToList(),
                ExcludedFromTopPlan = preservesVertical && f.ExcludedFromTopPlan,
                ModelPattern = f.ModelPattern is { } pattern
                    ? pattern with { Origin = Map(pattern.Origin), U = MapAxis(pattern.U), V = MapAxis(pattern.V) }
                    : null,
                PolygonMesh = f.PolygonMesh,
                PolyMeshStyle = f.PolyMeshStyle,
                NestedRenderStyleId = f.NestedRenderStyleId ?? f.RenderStyleId,
                GeometryNode = f.GeometryNode,
                NodeOrder = f.NodeOrder,
                GeometryStyle = f.GeometryStyle,
                MeshMarker = f.SourceFace != 0 ? f.SourceFace : f.MeshMarker,
                PlacedFromRetired = f.Retired,
                PlacedFromHidden = f.HiddenByVisibility,
                PlacedFromUnfilled = f.KnownUnfilled,
                VoidForm = f.VoidForm,
                VoidFormForUntakenNode = f.VoidFormForUntakenNode,
                MeshArcs = rigid ? PlaceArcs(f.MeshArcs) : null,
                QuadratureArea = rigid ? f.QuadratureArea : null,
            };
        }
        if (!topologyOnly && placedFaces.Count == 0) return null;
        // the Revit face meshes of the nodes are made in the frame of the symbol and placed
        // with the transform of the instance (a rotation or a mirror image; a scaled instance keeps
        // the polygons)
        if (sym.MeshNodes is { Count: > 0 } && !rigid && Environment.GetEnvironmentVariable("RVTIO_MESH_LOG") == "1")
            DiagnosticSink.WriteLine($"[meshmesh] {sym.MeshNodes.Count} nodes not placed: the transform is scaled ({string.Join(",", t.Select(v => v.ToString("G4")))})");
        if (rigid && sym.MeshNodes is { Count: > 0 } nodes)
        {
            if (areaOnly && !omitUnassignedNodes) outGeo.MeshNodes = nodes;
            else
                foreach (var node in nodes)
                {
                    // Node zero must not merge into another block's unassigned faces.
                    if (omitUnassignedNodes && node.Node == 0) continue;
                    (outGeo.MeshNodes ??= new()).Add(areaOnly ? node : node with
                    {
                        Placement = node.Placement == null ? (double[])t.Clone() : ComposeTransforms(t, node.Placement),
                    });
                }
        }
        // area and volume are the same in a rigidly placed frame; a scaled one has none
        if (rigid && sym.NodeMeasures is { Count: > 0 } measures)
        {
            if (!omitUnassignedNodes) outGeo.NodeMeasures = measures;
            else
                foreach (var measure in measures)
                    if (measure.Node != 0) (outGeo.NodeMeasures ??= new()).Add(measure);
        }
        if (solids is { Count: > 0 })
        {
            outGeo.BrepSolids = new();
            HashSet<int>? taken = null;
            foreach (var solid in solids)
            {
                var indices = solid.FaceIndices;
                if (indices.Count < 4) continue;
                // Appending a placement offsets its indices in place. Give even an unchanged run its own list.
                if (faceMap == null && indices.IsRun && indices[0] >= 0 && indices[0] <= sourceFaces.Count - indices.Count)
                {
                    outGeo.BrepSolids.Add(new GeoBrepSolid
                    {
                        FaceIndices = FaceIndexList.Run(indices[0], indices.Count),
                        IsClosed = solid.IsClosed,
                    });
                    continue;
                }
                var mapped = new List<int>(indices.Count);
                (taken ??= new()).Clear();
                foreach (int i in indices)
                {
                    if ((uint)i >= (uint)sourceFaces.Count) continue;
                    int index = faceMap == null ? i : faceMap[i] - 1;
                    if (index >= 0 && taken.Add(index)) mapped.Add(index);
                }
                if (mapped.Count >= 4)
                    outGeo.BrepSolids.Add(new GeoBrepSolid { FaceIndices = Exact(mapped), IsClosed = solid.IsClosed });
            }
            if (outGeo.BrepSolids.Count == 0) outGeo.BrepSolids = null;
        }
        outGeo.UntriangulatedFaces = sym.UntriangulatedFaces;
        return outGeo;
    }

    // A stored corner within this distance of a plane, in feet, is on the plane.
    private const double OnPlane = 1e-9;

    private static bool InsidePlacement(double x, double y, double z, double[] box) =>
        x >= box[0] - OnPlane && x <= box[3] + OnPlane
        && y >= box[1] - OnPlane && y <= box[4] + OnPlane
        && z >= box[2] - OnPlane && z <= box[5] + OnPlane;

    /// <summary>
    /// Intersects placed symbol polygons with the owning GRep's serialized m_tightbBox. Embedded
    /// symbol overrides can shorten the type geometry; using the declared box prevents the
    /// unmodified symbol from leaking past the occurrence.
    /// </summary>
    internal static GeometryData? ClipGeometryToBounds(GeometryData source, double[]? bounds) =>
        ClipGeometryToBounds(source, bounds, out _);

    /// <param name="changed">True when the result is not the faces of <paramref name="source"/> as they are: a face was cut
    /// or left out, or nothing is left (null).</param>
    internal static GeometryData? ClipGeometryToBounds(GeometryData source, double[]? bounds, out bool changed) =>
        ClipGeometryToBounds(source, bounds, out changed, ownsSource: false);

    internal static GeometryData? ClipGeometryToBounds(
        GeometryData source, double[]? bounds, out bool changed, bool ownsSource)
    {
        changed = false;
        if (bounds is not { Length: 6 }
            || bounds.Any(value => !double.IsFinite(value))
            || bounds[0] > bounds[3] || bounds[1] > bounds[4] || bounds[2] > bounds[5])
            return source;

        static bool Inside(double[] point, double[] box) =>
            point.Length >= 3 && InsidePlacement(point[0], point[1], point[2], box);

        foreach (var face in source.Faces)
        {
            if (face.InnerVertices is not { Count: > 0 } rings) continue;
            if (face.OuterVertices is { } outer)
                foreach (var point in outer)
                    if (!Inside(point, bounds)) return source;
            foreach (var ring in rings)
                foreach (var point in ring)
                    if (!Inside(point, bounds)) return source;
        }

        static void RemoveAdjacentDuplicates(List<double[]> polygon)
        {
            for (int index = polygon.Count - 1; index > 0; index--)
                if (polygon[index].AsSpan().SequenceEqual(polygon[index - 1])) polygon.RemoveAt(index);
            if (polygon.Count > 1 && polygon[0].AsSpan().SequenceEqual(polygon[^1])) polygon.RemoveAt(polygon.Count - 1);
        }

        static List<double[]> ClipPlane(
            List<double[]> polygon, int axis, double limit, bool keepGreater, ref bool changed)
        {
            if (polygon.Count == 0) return polygon;
            bool IsInside(double[] point) => keepGreater ? point[axis] >= limit - OnPlane : point[axis] <= limit + OnPlane;
            double[] Intersect(double[] a, double[] b)
            {
                // A side that leaves from a corner on the plane meets it at that corner.
                if (Math.Abs(a[axis] - limit) <= OnPlane) return a;
                if (Math.Abs(b[axis] - limit) <= OnPlane) return b;
                double denominator = b[axis] - a[axis];
                double t = denominator == 0 ? 0 : (limit - a[axis]) / denominator;
                var point = new[]
                {
                    a[0] + (b[0] - a[0]) * t,
                    a[1] + (b[1] - a[1]) * t,
                    a[2] + (b[2] - a[2]) * t,
                };
                point[axis] = limit;
                return point;
            }

            int firstOutside = 0;
            while (firstOutside < polygon.Count && IsInside(polygon[firstOutside])) firstOutside++;
            if (firstOutside == polygon.Count)
            {
                // This plane leaves the ring in order. The caller already owns or copied the list.
                RemoveAdjacentDuplicates(polygon);
                return polygon;
            }

            var output = new List<double[]>();
            var previous = polygon[^1];
            bool previousInside = IsInside(previous);
            foreach (var current in polygon)
            {
                bool currentInside = IsInside(current);
                if (currentInside)
                {
                    if (!previousInside) { output.Add(Intersect(previous, current)); changed = true; }
                    output.Add(current);
                }
                else
                {
                    changed = true;
                    if (previousInside) output.Add(Intersect(previous, current));
                }
                previous = current;
                previousInside = currentInside;
            }
            RemoveAdjacentDuplicates(output);
            return output;
        }

        var result = new GeometryData
        {
            GStyleElemId = source.GStyleElemId,
            Flags = source.Flags,
            Transform = source.Transform is null ? null : (double[])source.Transform.Clone(),
            Instances = source.Instances,
            ExactMappedInstances = source.ExactMappedInstances,
            Solids = source.Solids,
            MeshNodes = source.MeshNodes,
            UntriangulatedFaces = source.UntriangulatedFaces,
            ViewFacingLines = source.ViewFacingLines?.ToList(),
        };
        var sourceFaces = source.Faces;
        var solids = source.BrepSolids;
        var measures = source.NodeMeasures;
        bool hasTopology = solids is { Count: > 0 } || measures is { Count: > 0 };
        int[]? oldToNew = null;
        bool[]? clippedFaces = null;

        // A freshly placed list is already in the right order until clipping drops a face.
        if (ownsSource) result.Faces = sourceFaces;
        void DropFace(int index)
        {
            if (ReferenceEquals(result.Faces, sourceFaces))
            {
                // Allow one more survivor without doubling a nearly complete prefix.
                uint capacity = System.Numerics.BitOperations.RoundUpToPowerOf2((uint)index + 1);
                var kept = new List<GeoFace>((int)Math.Min(capacity, (uint)sourceFaces.Count - 1));
                for (int previous = 0; previous < index; previous++) kept.Add(sourceFaces[previous]);
                result.Faces = kept;
            }
            if (!hasTopology || oldToNew != null) return;
            oldToNew = new int[sourceFaces.Count];
            for (int previous = 0; previous < index; previous++) oldToNew[previous] = previous + 1;
        }

        for (int oldIndex = 0; oldIndex < sourceFaces.Count; oldIndex++)
        {
            var face = sourceFaces[oldIndex];
            if (face.OuterVertices is not { Count: >= 3 } outer)
            {
                changed = true;
                DropFace(oldIndex);
                continue;
            }
            bool faceChanged = false;
            bool inside = true;
            foreach (var point in outer)
                inside &= Inside(point, bounds);
            // A patch of a curved face can bulge past the box that the stored edge points of its representation make: the face
            // belongs to the box when those points lie within it.
            if (!inside && face.StoredPoints is { } stored && stored.All(point => Inside(point, bounds))) inside = true;
            var originalCorner = outer[0];
            var polygon = ownsSource ? outer : outer.Select(point => (double[])point.Clone()).ToList();
            if (inside)
                RemoveAdjacentDuplicates(polygon);
            else
            {
                polygon = ClipPlane(polygon, 0, bounds[0], keepGreater: true, ref faceChanged);
                polygon = ClipPlane(polygon, 0, bounds[3], keepGreater: false, ref faceChanged);
                polygon = ClipPlane(polygon, 1, bounds[1], keepGreater: true, ref faceChanged);
                polygon = ClipPlane(polygon, 1, bounds[4], keepGreater: false, ref faceChanged);
                polygon = ClipPlane(polygon, 2, bounds[2], keepGreater: true, ref faceChanged);
                polygon = ClipPlane(polygon, 2, bounds[5], keepGreater: false, ref faceChanged);
            }
            if (faceChanged) changed = true;
            if (polygon.Count < 3)
            {
                DropFace(oldIndex);
                continue;
            }

            GeoFace? drawnDuplicate = null;
            if (face.DrawnDuplicate is { } drawn)
            {
                drawnDuplicate = ClipGeometryToBounds(new GeometryData { Faces = [drawn] }, bounds, out bool drawnChanged, ownsSource)?.Faces[0];
                changed |= drawnChanged;
            }
            int newIndex = result.Faces.Count;
            if (ownsSource)
            {
                // Placed faces already own their arrays. Clipping retains the polygon
                // and planar data, but discards the source envelope and quadrature area.
                if (!ReferenceEquals(originalCorner, polygon[0])) face.Origin = (double[])polygon[0].Clone();
                face.OuterVertices = polygon;
                face.DrawnDuplicate = drawnDuplicate;
                face.Envelope = null;
                face.QuadratureArea = null;
                // The corners a cut makes are on the box, not on the surface of the face.
                if (faceChanged) { face.MeshArcs = null; face.Surface = null; }
                if (!ReferenceEquals(result.Faces, sourceFaces)) result.Faces.Add(face);
            }
            else
            {
                result.Faces.Add(new GeoFace
                {
                    Origin = polygon[0],
                    XVector = (double[])face.XVector.Clone(),
                    YVector = (double[])face.YVector.Clone(),
                    Normal = (double[])face.Normal.Clone(),
                    OuterVertices = polygon,
                    DrawnDuplicate = drawnDuplicate,
                    InnerVertices = face.InnerVertices?.Select(ring =>
                        ring.Select(point => (double[])point.Clone()).ToList()).ToList(),
                    Area = face.Area,
                    PlaneSurface = face.PlaneSurface,
                    Surface = faceChanged ? null : face.Surface,
                    MeshArcs = faceChanged ? null : face.MeshArcs,
                    StoredPoints = face.StoredPoints,
                    ExcludedFromTopPlan = face.ExcludedFromTopPlan,
                    ModelPattern = face.ModelPattern,
                    PolygonMesh = face.PolygonMesh,
                    PolyMeshStyle = face.PolyMeshStyle,
                    NestedRenderStyleId = face.NestedRenderStyleId ?? face.RenderStyleId,
                    GeometryNode = face.GeometryNode,
                    NodeOrder = face.NodeOrder,
                    GeometryStyle = face.GeometryStyle,
                    MeshMarker = face.SourceFace != 0 ? face.SourceFace : face.MeshMarker,
                    PlacedFromRetired = face.Retired,
                    PlacedFromHidden = face.HiddenByVisibility,
                    PlacedFromUnfilled = face.KnownUnfilled,
                    VoidForm = face.VoidForm,
                    VoidFormForUntakenNode = face.VoidFormForUntakenNode,
                });
            }
            if (oldToNew != null) oldToNew[oldIndex] = newIndex + 1;
            if (faceChanged && hasTopology) (clippedFaces ??= new bool[sourceFaces.Count])[oldIndex] = true;
        }
        if (result.Faces.Count == 0) { changed = true; return null; }
        if (ownsSource && oldToNew == null && clippedFaces == null)
        {
            // The freshly transformed solid indices are already distinct and in range.
            result.BrepSolids = solids is { Count: > 0 } ? solids : null;
            result.NodeMeasures = measures is { Count: > 0 } ? measures : null;
            return result;
        }
        // the integrals of a node are those of the whole solid: a node with a clipped or dropped face has none
        if (measures is { Count: > 0 })
        {
            var affected = new HashSet<int>();
            for (int oldIndex = 0; oldIndex < sourceFaces.Count; oldIndex++)
                if (oldToNew?[oldIndex] == 0 || clippedFaces?[oldIndex] == true)
                    affected.Add(sourceFaces[oldIndex].GeometryNode);
            var kept = measures.Where(measure => !affected.Contains(measure.Node)).ToList();
            if (kept.Count > 0) result.NodeMeasures = kept;
        }

        if (solids is { Count: > 0 })
        {
            result.BrepSolids = new();
            var taken = new HashSet<int>();
            foreach (var solid in solids)
            {
                var mapped = new List<int>(solid.FaceIndices.Count);
                taken.Clear();
                bool anyClipped = false;
                foreach (int index in solid.FaceIndices)
                {
                    if ((uint)index >= (uint)sourceFaces.Count) continue;
                    int newIndex = oldToNew == null ? index : oldToNew[index] - 1;
                    if (newIndex >= 0 && taken.Add(newIndex)) mapped.Add(newIndex);
                    anyClipped |= clippedFaces?[index] == true;
                }
                if (mapped.Count >= 4)
                    result.BrepSolids.Add(new GeoBrepSolid { FaceIndices = Exact(mapped), IsClosed = solid.IsClosed && !anyClipped });
            }
            if (result.BrepSolids.Count == 0) result.BrepSolids = null;
        }
        // The owned result is appended to a geometry that already carries the occurrence box.
        if (!ownsSource) SetGeometryBoundsFromFaces(result);
        return result;
    }

    /// <summary>
    /// RVTIO_X_GHOSTNODE=0 leaves the curved nodes that have no polygon (a duplicate of another
    /// node, display surfaces) out of the triangle sets.
    /// </summary>
    private static readonly bool GhostTriangleNodes = Environment.GetEnvironmentVariable("RVTIO_X_GHOSTNODE") != "0";

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct QuantizedCorner(long X, long Y, long Z) : IComparable<QuantizedCorner>
    {
        public int CompareTo(QuantizedCorner other) =>
            X != other.X ? X.CompareTo(other.X) : Y != other.Y ? Y.CompareTo(other.Y) : Z.CompareTo(other.Z);
    }

    private static QuantizedCorner Quantize(double[] p) =>
        new((long)Math.Round(p[0] * 1e4), (long)Math.Round(p[1] * 1e4), (long)Math.Round(p[2] * 1e4));

    private sealed class FaceCornerComparer : IEqualityComparer<List<double[]>>
    {
        internal static readonly FaceCornerComparer Instance = new();

        public int GetHashCode(List<double[]> ring)
        {
            // Addition ignores order while still counting each occurrence of a corner.
            int hash = ring.Count;
            foreach (var p in ring)
            {
                var q = Quantize(p);
                hash = unchecked(hash + HashCode.Combine(q.X, q.Y, q.Z));
            }
            return hash;
        }

        public bool Equals(List<double[]>? x, List<double[]>? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x == null || y == null || x.Count != y.Count) return false;
            return FaceCornerKey(x) == FaceCornerKey(y);
        }
    }

    /// <summary>Equality key of the quantized corner multiset of the outline and of each opening: two faces with the same
    /// outline and the same openings in any order share it. A compound key needs separators outside the ring alphabet.</summary>
    internal static string FaceCornerKey(List<double[]> outline, List<List<double[]>> openings) =>
        FaceCornerKey(outline, base64: true) + "#" + string.Join("|",
            openings.Select(hole => FaceCornerKey(hole, base64: true)).Order(StringComparer.Ordinal));

    /// <summary>Ordinal key of the quantized corner multiset.</summary>
    internal static string FaceCornerKey(List<double[]> cs, bool base64 = false)
    {
        Span<QuantizedCorner> corners = cs.Count <= 32 ? stackalloc QuantizedCorner[cs.Count] : new QuantizedCorner[cs.Count];
        for (int i = 0; i < corners.Length; i++) corners[i] = Quantize(cs[i]);
        // not Span.Sort: see Ordering
        Ordering.Ascending(corners);
        return base64 ? Convert.ToBase64String(MemoryMarshal.AsBytes(corners))
            : new string(MemoryMarshal.Cast<QuantizedCorner, char>(corners));
    }

    /// <summary>The category of the Light Source subcategory of a lighting fixture (OST_LightingFixtureSource): the category of the
    /// graphics style the solid of the light source is drawn with.</summary>
    internal const int LightSourceCategoryId = -2001121;

    /// <summary>The solids of the Light Source of the block, alone (not added to the body of the block: Revit's exporter writes them
    /// as part of the body of a lighting fixture, and <c>IfcExporter.UseLightSourceGeometryCurrent</c> appends them to the
    /// full geometry of the element, nested symbols included, when the current profile exports it); null when it has none. The
    /// block keeps them apart (GRepData.LightSourceFaces) because they carry bit 0x40000000 of the GInfo, which is also what other
    /// geometry that is no body carries. A face is a light source when the graphics style of its Geometry node has the category
    /// <see cref="LightSourceCategoryId"/>; only the closed shells made entirely of such faces are kept.</summary>
    internal static GeometryData? BuildLightSourceGeometry(GRepData grep, ParsingState state)
    {
        if (grep.LightSourceFaces is not { Count: > 0 } candidates || grep.LightSourceSolids is not { Count: > 0 } shells) return null;
        bool IsLight(GRepFace face) => face.GeometryNode > 0 && face.GeometryStyle > 0
            && state.GraphicsStyles.TryGetValue((uint)face.GeometryStyle, out var style)
            && style is { BlockCount: 1, CategoryId: LightSourceCategoryId };
        var light = new List<GRepFace>();
        var lightIndex = new Dictionary<int, int>();
        var solids = new List<GRepSolid>();
        foreach (var shell in shells)
        {
            if (!shell.IsClosed || shell.FaceIndices.Count < 4
                || shell.FaceIndices.Any(index => (uint)index >= (uint)candidates.Count || !IsLight(candidates[index]))) continue;
            var indices = new List<int>(shell.FaceIndices.Count);
            foreach (int index in shell.FaceIndices)
            {
                if (!lightIndex.TryGetValue(index, out int mapped))
                {
                    mapped = light.Count;
                    lightIndex[index] = mapped;
                    light.Add(candidates[index]);
                }
                indices.Add(mapped);
            }
            solids.Add(new GRepSolid { FaceIndices = indices, IsClosed = true });
        }
        if (solids.Count == 0) return null;
        double[] bounds = [double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue];
        foreach (var point in light.SelectMany(face => face.Vertices ?? []))
            for (int axis = 0; axis < 3; axis++)
            {
                bounds[axis] = Math.Min(bounds[axis], point[axis]);
                bounds[axis + 3] = Math.Max(bounds[axis + 3], point[axis]);
            }
        return BuildGeometryData(new GRepData { Faces = light, Solids = solids, BoundingBox = bounds },
            state.SeparateFacesWithDistinctOpenings, includeEdgesAndInstances: false);
    }

    public static GeometryData? BuildGeometryData(GRepData grep, bool separateFacesWithDistinctOpenings = false) =>
        BuildGeometryData(grep, separateFacesWithDistinctOpenings, includeEdgesAndInstances: true);

    internal static GeometryData? BuildGeometryData(
        GRepData grep, bool separateFacesWithDistinctOpenings, bool includeEdgesAndInstances,
        PlacementMatrix.Pool? placements = null, SharedArrays? vectors = null)
    {
        // Skip empty GRep records - no faces and no bounding box = no actual geometry to report.
        var faces = grep.Faces;
        if (faces.Count == 0 && grep.BoundingBox == null && grep.Instances.Count == 0) return null;

        var geo = new GeometryData
        {
            GStyleElemId = grep.GStyleElemId,
            Flags = grep.Flags,
            BoundingBox = grep.BoundingBox,
            RootBoundingBox = grep.RootBoundingBox,
            // The origin and the plane axes of a classifier-only face are zero: they are made when someone reads them. Its normal
            // is only read (the list is internal), so faces with the same normal hold one array when there is a pool.
            InactiveFaces = grep.InactiveFaces?.Select(face => new GeoFace(GeoFace.DeferredAxis, vectors?.Share(face.XVector) ?? face.XVector)
            {
                SourceFace = face.SourceFace, GeometryNode = face.GeometryNode, CurvedSurface = face.CurvedSurface,
            }).ToList(),
            // Copies: what is placed into this geometry is appended to these two lists, and others read the block as decoded.
            MeshNodes = grep.MeshNodes?.ToList(),
            UntriangulatedFaces = grep.UntriangulatedFaces,
            ViewFacingLines = grep.ViewFacingLines?.ToList(),
            NodeMeasures = grep.NodeMeasures?.ToList(),
            Transform = grep.Transform,
            Instances = includeEdgesAndInstances && grep.Instances.Count > 0
                ? grep.Instances.Select(instance => new GeoInstance
                {
                    SymbolId = instance.SymbolElemId,
                    // Copies of the numbers (the block is read by others as decoded): one object for the same numbers when there is a pool.
                    Transform = placements?.Share(instance.Transform) ?? new PlacementMatrix(instance.Transform),
                    NodeOrder = instance.NodeOrder,
                }).ToList()
                : null,
            Vertices = includeEdgesAndInstances ? new() : null,
            Edges = includeEdgesAndInstances ? new() : null,
            StoredNodeSummary = grep.QueueSummary is { } summary
                ? (summary.Faces, summary.Edges)
                : null,
            StoredSolids = grep.QueueSummary?.Solids,
            StoredClassCounts = grep.QueueClassCounts,
        };

        // Dedup vertices by rounding to 1e-6 precision
        Dictionary<(long, long, long), int>? vertexMap = null;
        int GetOrAddVertex(double x, double y, double z)
        {
            vertexMap ??= new();
            var key = ((long)Math.Round(x * 1e6), (long)Math.Round(y * 1e6), (long)Math.Round(z * 1e6));
            if (vertexMap.TryGetValue(key, out int idx)) return idx;
            idx = geo.Vertices!.Count;
            geo.Vertices.Add(new[] { x, y, z });
            vertexMap[key] = idx;
            return idx;
        }

        int AddEdge(int v0, int v1)
        {
            int idx = geo.Edges!.Count;
            geo.Edges.Add(new GeoEdge(geo.Vertices![v0], geo.Vertices[v1]));
            return idx;
        }

        void AddPolygonEdges(List<double[]> corners, List<int> edges)
        {
            Span<int> vertices = stackalloc int[4];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = GetOrAddVertex(corners[i][0], corners[i][1], corners[i][2]);
            for (int i = 0; i < vertices.Length; i++)
                edges.Add(AddEdge(vertices[i], vertices[(i + 1) % vertices.Length]));
        }

        List<double[]> EnvelopeToCorners(double[] env, double[] origin, double[] xv, double[] yv)
        {
            double minU = env[0], minV = env[1], maxU = env[2], maxV = env[3];
            return new List<double[]>
            {
                new[] { origin[0]+minU*xv[0]+minV*yv[0], origin[1]+minU*xv[1]+minV*yv[1], origin[2]+minU*xv[2]+minV*yv[2] },
                new[] { origin[0]+maxU*xv[0]+minV*yv[0], origin[1]+maxU*xv[1]+minV*yv[1], origin[2]+maxU*xv[2]+minV*yv[2] },
                new[] { origin[0]+maxU*xv[0]+maxV*yv[0], origin[1]+maxU*xv[1]+maxV*yv[1], origin[2]+maxU*xv[2]+maxV*yv[2] },
                new[] { origin[0]+minU*xv[0]+maxV*yv[0], origin[1]+minU*xv[1]+maxV*yv[1], origin[2]+minU*xv[2]+maxV*yv[2] },
            };
        }

        // The GRep scan can surface the same face multiple times (multiple representation groups /
        // rescans) under different plane parameterizations. Deduplicate by the face's canonical 3D
        // corners: same 4 corner positions = same face.
        // Rings stay unchanged during this loop. Only matching hashes need a sorted key.
        Dictionary<List<double[]>, int>? seenFaces = null;
        Dictionary<string, int>? seenFacesWithOpenings = null;
        Dictionary<int, int>? takenFaces = null, opposedFaces = null;
        ref int FaceIndex(List<double[]> ring, List<List<double[]>>? openings, out bool exists)
        {
            if (openings is not { Count: > 0 })
                return ref CollectionsMarshal.GetValueRefOrAddDefault(
                    seenFaces ??= SpareDictionary<List<double[]>, int>.Take(faces.Count, FaceCornerComparer.Instance), ring, out exists);

            // A compound key needs separators outside the ring alphabet.
            var key = FaceCornerKey(ring, base64: true) + "#" + string.Join("|",
                openings.Select(hole => FaceCornerKey(hole, base64: true)).Order(StringComparer.Ordinal));
            return ref CollectionsMarshal.GetValueRefOrAddDefault(seenFacesWithOpenings ??= new(), key, out exists);
        }

        var solids = grep.Solids;
        int[]? grepFaceToGeoFace = null;
        void RecordDuplicate(int source, int target)
        {
            if (solids.Count == 0) return;
            // Every earlier face kept its source index until the first duplicate.
            if (grepFaceToGeoFace == null)
            {
                grepFaceToGeoFace = new int[faces.Count];
                for (int i = 0; i < source; i++) grepFaceToGeoFace[i] = i;
            }
            grepFaceToGeoFace[source] = target;
        }

        KeptFaceSolids? keptSolids = null;
        // Whether the face looks the other way out of another solid than the ones that have the drawn side of the kept face.
        bool OfOtherSolid(int record, int kept, double[] drawnNormal)
        {
            if (solids.Count < 2) return false;
            if (keptSolids == null)
            {
                keptSolids = new(faces.Count, index => faces[index].XVector);
                foreach (var solid in solids) keptSolids.AddSolid(solid.FaceIndices);
            }
            while (keptSolids.Records < record)
                keptSolids.Stand(grepFaceToGeoFace?[keptSolids.Records] ?? keptSolids.Records);
            return keptSolids.IsOfOtherSolid(record, kept, drawnNormal);
        }

        static bool IsUndrawn(GRepFace face) => face.GInfoFlags is uint flags
            && ((flags & ProductRules.FaceActiveFlag) == 0 || GRepParserV2.IsHiddenInstanceVariant(flags));

        static bool ReplacesRetiredBoundary(uint? flags) => flags is not uint value
            || (value & (ProductRules.FaceActiveFlag | ProductRules.FaceFillFlag))
                == (ProductRules.FaceActiveFlag | ProductRules.FaceFillFlag);

        Dictionary<int, (GeoFace? First, GeoFace? Nonnegative)>? pendingDrawn = null;
        bool CanKeepSuccessor(GRepFace face, int index)
        {
            // The face of a void form draws nothing.
            if (ProductRules.IsVoidFormFace(face)) return false;
            var existing = geo.Faces[index];
            // An active filled boundary can supersede a retired one even across nodes.
            if (existing.Retired) return ReplacesRetiredBoundary(face.GInfoFlags) || !IsUndrawn(face);

            // An untaken variant cannot draw the outline of a taken node.
            return existing.DisplayFace.EarlierState && (face.GeometryNode >= 0 || existing.GeometryNode < 0)
                && !IsUndrawn(face);
        }

        void KeepSuccessor(int index, GeoFace successor)
        {
            // A filled successor replaces a retired state, as before. A still-active hidden face
            // remains the solid's boundary, even if a different face draws the same outline.
            var existing = geo.Faces[index];
            if (!existing.Retired)
            {
                existing.DrawnDuplicate = successor;
                return;
            }
            if (!ReplacesRetiredBoundary(successor.GInfoFlags))
            {
                // An unfilled outline can draw a later active boundary, never the retired one.
                ref var candidate = ref CollectionsMarshal.GetValueRefOrAddDefault(pendingDrawn ??= [], index, out _);
                candidate.First ??= successor;
                if (successor.GeometryNode >= 0) candidate.Nonnegative ??= successor;
                return;
            }
            geo.Faces[index] = successor;
            if (pendingDrawn != null && pendingDrawn.Remove(index, out var pending) && successor.EarlierState)
                successor.DrawnDuplicate = successor.GeometryNode < 0 ? pending.First : pending.Nonnegative;
        }

        // The face of a void form can have the outline of a face of the solid it cuts, and then stands for that one.
        void StandsForDrawnFace(GRepFace face, int existing)
        {
            if (geo.Faces[existing] is { VoidForm: true } kept && !ProductRules.IsVoidFormFace(face) && !IsUndrawn(face))
                StandForRepeated(kept, face.GeometryNode);
        }

        bool preserveSourceFaces = grep.PreserveSourceFaceIdentity;
        int lastEnvelope = -1;
        if (preserveSourceFaces)
        {
            for (int i = faces.Count - 1; i >= 0; i--)
            {
                if (faces[i].Vertices is { Count: >= 3 } || faces[i].Envelope is not { Length: 4 }) continue;
                lastEnvelope = i;
                break;
            }
        }

        for (int grepFaceIndex = 0; grepFaceIndex < faces.Count; grepFaceIndex++)
        {
            var fp = faces[grepFaceIndex];
            // Schema-decoded faces (GRepParserV2) carry explicit polygon vertices - use them
            // directly as the face's real tessellated boundary.
            if (fp.Vertices is { Count: >= 3 } poly)
            {
                // Two faces that share their outline but not their holes are two faces (the cap of
                // a window frame and the cap of the glazing bar behind it are the same rectangle
                // with different openings).
                var openings = separateFacesWithDistinctOpenings ? fp.InnerVertices : null;
                int replaced = -1;
                // Preserved polygons stay distinct. Only a later envelope can look up
                // their corner key, and its key always has four corners and no openings.
                if (!preserveSourceFaces || (grepFaceIndex < lastEnvelope && poly.Count == 4 && openings is not { Count: > 0 }))
                {
                    ref int index = ref FaceIndex(poly, openings, out bool exists);
                    index = ref StandingFace(ref index, ref exists, fp.GeometryNode, geo.Faces, ref takenFaces);
                    if (exists)
                    {
                        var first = geo.Faces[index].DisplayFace;
                        if (OpposedFace(first, fp.GeometryNode,
                            !IsUndrawn(fp) && !ProductRules.IsVoidFormFace(fp) && !fp.CurvedSurface, fp.XVector, out bool otherNode)
                            && (otherNode || OfOtherSolid(grepFaceIndex, index, first.Normal)))
                            index = ref CollectionsMarshal.GetValueRefOrAddDefault(opposedFaces ??= [], index, out exists);
                    }
                    if (!preserveSourceFaces && exists)
                    {
                        RecordDuplicate(grepFaceIndex, index);
                        StandsForDrawnFace(fp, index);
                        if (!CanKeepSuccessor(fp, index)) continue;
                        replaced = index;
                    }
                    else index = geo.Faces.Count;
                }
                var gf = new GeoFace(fp.Origin, fp.XVector) // V2 stores the polygon normal in XVector.
                {
                    OuterVertices = poly,
                    InnerVertices = fp.InnerVertices,
                    AlternativeOuterVertices = fp.AlternativeOuterVertices,
                    AnalyticCylinderOrigin = fp.AnalyticCylinderOrigin,
                    AnalyticCylinderAxis = fp.AnalyticCylinderAxis,
                    AnalyticCylinderReferenceDirection =
                        fp.AnalyticCylinderReferenceDirection,
                    AnalyticCylinderRadius = fp.AnalyticCylinderRadius,
                    MeshEdgeBounds = fp.MeshEdgeBounds,
                    MeshPlaneEnvelopeCorners = fp.MeshPlaneEnvelopeCorners,
                    MeshArcs = fp.MeshArcs,
                    StoredPoints = fp.StoredPoints,
                    QuadratureArea = fp.QuadratureArea,
                    CurvedSurface = fp.CurvedSurface,
                    Surface = fp.Surface,
                    PlaneSurface = fp.PlaneSurface,
                    ExcludedFromTopPlan = fp.ExcludedFromTopPlan,
                    PolygonMesh = fp.PolygonMesh,
                    PolyMeshStyle = fp.PolyMeshStyle,
                    PlaneXAxis = fp.PlaneX,
                    PlaneYAxis = fp.PlaneY,
                    SourceFace = fp.SourceFace,
                    FirstSourceLoop = fp.FirstSourceLoop,
                    SourceLoops = fp.SourceLoops,
                    RenderStyleId = fp.RenderStyleId,
                    ModelPattern = fp.ModelPattern,
                    SurfaceRegions = fp.SurfaceRegions,
                    GeometryNode = fp.GeometryNode,
                    NodeOrder = fp.NodeOrder,
                    GeometryStyle = fp.GeometryStyle,
                    GInfoFlags = fp.GInfoFlags,
                    GInfoTag = fp.GInfoTag ?? 0,
                    VoidForm = ProductRules.IsVoidFormFace(fp),
                };
                if (replaced >= 0) KeepSuccessor(replaced, gf);
                else
                {
                    if (grepFaceToGeoFace != null) grepFaceToGeoFace[grepFaceIndex] = geo.Faces.Count;
                    geo.Faces.Add(gf);
                }
                continue;
            }

            List<double[]>? corners = null;
            int replacedByCorners = -1;
            if (fp.Envelope is { Length: 4 } envK)
            {
                corners = EnvelopeToCorners(envK, fp.Origin, fp.XVector, fp.YVector);
                ref int index = ref FaceIndex(corners, null, out bool exists);
                index = ref StandingFace(ref index, ref exists, fp.GeometryNode, geo.Faces, ref takenFaces);
                if (exists)
                {
                    RecordDuplicate(grepFaceIndex, index);
                    StandsForDrawnFace(fp, index);
                    if (!CanKeepSuccessor(fp, index)) continue;
                    replacedByCorners = index;
                }
                else index = geo.Faces.Count;
            }

            var normal = new[]
            {
                fp.XVector[1] * fp.YVector[2] - fp.XVector[2] * fp.YVector[1],
                fp.XVector[2] * fp.YVector[0] - fp.XVector[0] * fp.YVector[2],
                fp.XVector[0] * fp.YVector[1] - fp.XVector[1] * fp.YVector[0],
            };
            var geoFace = new GeoFace(fp.Origin, normal, includePlaneAxes: false)
            {
                XVector = fp.XVector,
                YVector = fp.YVector,
                Envelope = fp.Envelope,
                ExcludedFromTopPlan = fp.ExcludedFromTopPlan,
                RenderStyleId = fp.RenderStyleId,
                GeometryNode = fp.GeometryNode,
                NodeOrder = fp.NodeOrder,
                GeometryStyle = fp.GeometryStyle,
                GInfoFlags = fp.GInfoFlags,
                GInfoTag = fp.GInfoTag ?? 0,
                VoidForm = ProductRules.IsVoidFormFace(fp),
            };
            if (fp.Envelope is { Length: 4 } env2)
            {
                double a = Math.Max(0, (env2[2] - env2[0]) * (env2[3] - env2[1]));
                foreach (var il in fp.InnerLoops)
                    if (il is { Length: 4 })
                        a -= Math.Max(0, (il[2] - il[0]) * (il[3] - il[1]));
                geoFace.Area = Math.Max(0, a);
            }

            if (corners != null)
            {
                geoFace.OuterVertices = corners;

                var edgeIndices = includeEdgesAndInstances && (replacedByCorners < 0
                    || geo.Faces[replacedByCorners].Retired && ReplacesRetiredBoundary(fp.GInfoFlags))
                    ? new List<int>() : null;
                if (edgeIndices != null) AddPolygonEdges(corners, edgeIndices);

                if (fp.InnerLoops.Count > 0)
                {
                    geoFace.InnerLoops = fp.InnerLoops;
                    geoFace.InnerVertices = new();
                    foreach (var il in fp.InnerLoops)
                    {
                        var innerCorners = EnvelopeToCorners(il, fp.Origin, fp.XVector, fp.YVector);
                        geoFace.InnerVertices.Add(innerCorners);

                        if (edgeIndices != null) AddPolygonEdges(innerCorners, edgeIndices);
                    }
                }

                geoFace.EdgeIndices = edgeIndices;
            }
            else if (fp.InnerLoops.Count > 0)
            {
                geoFace.InnerLoops = fp.InnerLoops;
            }

            if (replacedByCorners >= 0)
            {
                KeepSuccessor(replacedByCorners, geoFace);
                continue;
            }
            if (grepFaceToGeoFace != null) grepFaceToGeoFace[grepFaceIndex] = geo.Faces.Count;
            geo.Faces.Add(geoFace);
        }

        List<(int Node, int Style, int RenderStyleId)> ghostNodes = [];
        // A node can lose its polygons only if at least one face was deduplicated.
        if (geo.Faces.Count != faces.Count)
        {
            var nodesWithPolygons = new HashSet<int>();
            // Retained faces cover their nodes regardless of visibility. A drawn duplicate covers its own node too.
            foreach (var source in geo.Faces)
            {
                if (source.GeometryNode > 0) nodesWithPolygons.Add(source.GeometryNode);
                if (source.DisplayFace.GeometryNode > 0) nodesWithPolygons.Add(source.DisplayFace.GeometryNode);
            }
            // A hidden source handle does not represent a missing drawable face.
            ghostNodes = faces.Where(face => face.GeometryNode > 0 && !IsUndrawn(face) && !nodesWithPolygons.Contains(face.GeometryNode))
                .GroupBy(face => face.GeometryNode)
                .Where(group => group.Select(face => face.SourceFace).Distinct().Count() >= GRepParserV2.MinSolidFaces)
                .OrderBy(group => group.Key)
                .Select(group => (Node: group.Key, Style: group.First().GeometryStyle,
                    RenderStyleId: group.Select(face => face.RenderStyleId ?? 0).Where(id => id > 0)
                        .GroupBy(id => id).OrderByDescending(ids => ids.Count()).ThenBy(ids => ids.Key)
                        .Select(ids => ids.Key).FirstOrDefault())).ToList();
        }
        if (grep.DisplayOnlyNodes is { Count: > 0 } displayOnlyNodes) ghostNodes.AddRange(displayOnlyNodes);
        if (ghostNodes.Count > 0) geo.GhostNodes = ghostNodes;
        // the curved ghost nodes are written as triangle sets (face meshes need no polygon): the
        // node carries the style of its ghost record
        if (geo.MeshNodes is { Count: > 0 } && ghostNodes.Count > 0 && GhostTriangleNodes)
            geo.MeshNodes = geo.MeshNodes.Select(n => !n.Ghost && ghostNodes.FirstOrDefault(g => g.Node == n.Node) is { Node: > 0 } g
                ? n with { Ghost = true, Style = g.Style, RenderStyleId = g.RenderStyleId } : n).ToList();

        if (solids.Count > 0)
        {
            var shellFaces = preserveSourceFaces || opposedFaces == null || grepFaceToGeoFace == null ? null
                : new OpposedShellFaces(opposedFaces, grepFaceToGeoFace, index =>
                {
                    var face = faces[index];
                    return (face.GInfoFlags is uint flags && (flags & ProductRules.FaceActiveFlag) != 0
                        && GRepParserV2.IsHiddenInstanceVariant(flags),
                        face.GeometryNode >= 0 && !IsUndrawn(face) && !face.CurvedSurface && !ProductRules.IsVoidFormFace(face));
                });
            int MappedFace(int i, List<int> shell)
            {
                if ((uint)i >= (uint)faces.Count) return -1;
                return shellFaces?.Map(i, shell) ?? grepFaceToGeoFace?[i] ?? i;
            }

            geo.BrepSolids = new();
            HashSet<int>? taken = null;
            foreach (var solid in solids)
            {
                var indices = solid.FaceIndices;
                if (indices.Count < 4) continue;
                shellFaces?.BeginShell();
                // A consecutive run of mapped faces is already distinct and in order.
                int first = MappedFace(indices[0], indices);
                if (first >= 0)
                {
                    int length = 1;
                    while (length < indices.Count && MappedFace(indices[length], indices) == first + length) length++;
                    if (length == indices.Count)
                    {
                        geo.BrepSolids.Add(new GeoBrepSolid { FaceIndices = FaceIndexList.Run(first, length), IsClosed = solid.IsClosed });
                        continue;
                    }
                }
                var mapped = new List<int>(indices.Count);
                (taken ??= new()).Clear();
                foreach (int i in indices)
                {
                    int index = MappedFace(i, indices);
                    if (index >= 0 && taken.Add(index)) mapped.Add(index);
                }
                if (mapped.Count >= 4)
                    geo.BrepSolids.Add(new GeoBrepSolid { FaceIndices = Exact(mapped), IsClosed = solid.IsClosed });
            }
            if (geo.BrepSolids.Count == 0) geo.BrepSolids = null;
        }

        if (!grep.IsOpenSurface && geo.BrepSolids == null)
            RemoveInteriorLayerFaces(geo.Faces);

        // Set to null if empty to avoid JSON bloat
        if (geo.Vertices is { Count: 0 }) geo.Vertices = null;
        if (geo.Edges is { Count: 0 }) geo.Edges = null;

        SpareDictionary<List<double[]>, int>.Give(seenFaces);
        return geo;
    }

    /// <summary>
    /// Drop compound-structure layer-interface planes from the face list: a boundary face of a
    /// solid always touches the solid's extent along its own normal, whereas layer interfaces are
    /// parallel planes strictly INSIDE (walls emit one per layer boundary).
    /// </summary>
    private static void RemoveInteriorLayerFaces(List<GeoFace> faces)
    {
        if (faces.Count < 3) return;
        var drop = new bool[faces.Count];
        double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        for (int i = 0; i < faces.Count; i++)
        {
            var fi = faces[i];
            double nli = Math.Sqrt(Dot(fi.Normal, fi.Normal));
            if (nli < 1e-9) continue;
            var ni = new[] { fi.Normal[0] / nli, fi.Normal[1] / nli, fi.Normal[2] / nli };
            double di = Dot(fi.Origin, ni);
            bool above = false, below = false;
            for (int j = 0; j < faces.Count && !(above && below); j++)
            {
                if (j == i) continue;
                var fj = faces[j];
                double nlj = Math.Sqrt(Dot(fj.Normal, fj.Normal));
                if (nlj < 1e-9) continue;
                double cos = Math.Abs(Dot(fi.Normal, fj.Normal) / (nli * nlj));
                if (cos < 0.996) continue; // not parallel (>5 deg)
                double dj = Dot(fj.Origin, ni);
                if (dj > di + 0.01) above = true;
                else if (dj < di - 0.01) below = true;
            }
            if (above && below) drop[i] = true;
        }
        for (int i = faces.Count - 1; i >= 0; i--)
            if (drop[i]) faces.RemoveAt(i);
    }

    public static void AddComputedBipsFromGeometry(Element elem, GRepData grep, ParsingState state)
    {
        if (grep.FaceCount == 0) return;
        // Face-derived quantities hold only for slab-like categories (floors/ceilings/roofs/foundations).
        bool slabLike = elem.CategoryId is -2000032 or -2000038 or -2000035 or -2001300;
        if (!slabLike) return;
        if (elem.CategoryId == -2000032 && state.SystemOccurrenceTypeIds.GetValueOrDefault((uint)elem.Id)
            is { BlockCount: 1, ClassId: 1913, TypeId: > 0 })
            ApplyCutFloorQuantities(elem);
        var existingBips = new HashSet<int>(elem.Parameters.Select(p => p.Id));

        GRepFace? primaryFace = null;
        double maxArea = 0;
        GRepFace? largestWithInner = null;
        double maxAreaWithInner = 0;
        foreach (var f in grep.Faces)
        {
            if (f.Envelope.Length != 4) continue;
            double area = (f.Envelope[2] - f.Envelope[0]) * (f.Envelope[3] - f.Envelope[1]);
            if (area > maxArea) { maxArea = area; primaryFace = f; }
            if (f.InnerLoops.Count > 0 && area > maxAreaWithInner) { maxAreaWithInner = area; largestWithInner = f; }
        }
        if (largestWithInner != null && maxAreaWithInner >= maxArea * 0.5)
        { primaryFace = largestWithInner; maxArea = maxAreaWithInner; }
        if (primaryFace == null || maxArea < 1e-6) return;

        // HOST_AREA_COMPUTED: for walls with openings, Revit includes gross side area + top/bottom
        // faces + opening reveal faces. For walls without openings: just gross side area (= length
        // x height).
        double grossArea = maxArea; // primary face gross area (no opening deduction)
        double hostArea = grossArea;

        if (primaryFace.InnerLoops.Count > 0)
        {
            // Wall has openings - add top, bottom, and opening front/back faces
            double faceW = primaryFace.Envelope[2] - primaryFace.Envelope[0];
            double faceH = primaryFace.Envelope[3] - primaryFace.Envelope[1];

            double thickness = 0;
            foreach (var p in elem.Parameters)
            {
                if (p.Id is -1001000 or -1001900 or -1001902 or -1001601 or -1001302 or -1002206)
                {
                    if (p.Value is double d && d > 1e-6 && d < 100) { thickness = d; break; }
                }
            }

            if (thickness > 1e-6)
            {
                // Find the LARGEST face without inner loops (centerline face, full length)
                double longestFaceW = faceW;
                foreach (var f in grep.Faces)
                {
                    if (f.Envelope.Length != 4 || f.InnerLoops.Count > 0) continue;
                    double fw = f.Envelope[2] - f.Envelope[0];
                    double fh = f.Envelope[3] - f.Envelope[1];
                    // Must be a side face (similar height to primary face)
                    if (Math.Abs(fh - faceH) < 0.1 && fw > longestFaceW)
                        longestFaceW = fw;
                }

                grossArea = longestFaceW * faceH;
                hostArea = grossArea;

                hostArea += 2 * thickness * longestFaceW;

                foreach (var il in primaryFace.InnerLoops)
                {
                    if (il.Length == 4)
                        hostArea += (il[2] - il[0]) * (il[3] - il[1]);
                }
            }
        }

        if (hostArea < 1e-6) return;

        if (!existingBips.Contains(-1012805))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1012805, "HOST_AREA_COMPUTED", StorageType.Double, hostArea));

        // HOST_VOLUME_COMPUTED intentionally NOT derived here: hostArea x thickness is wrong for
        // slab-like elements: slabs slope or vary in section.

        if (!existingBips.Contains(-1001953))
        {
            double w = primaryFace.Envelope[2] - primaryFace.Envelope[0];
            double h = primaryFace.Envelope[3] - primaryFace.Envelope[1];
            if (w > 1e-6 && h > 1e-6)
                elem.Parameters.Add(BipHelpers.MakeBipParam(-1001953, "HOST_PERIMETER_COMPUTED", StorageType.Double, 2 * (w + h)));
        }

        string cat = elem.Category ?? "";
        bool isCurveBased = cat.Contains("Wall") || cat.Contains("Framing") || cat.Contains("Column")
            || cat.Contains("Pipe") || cat.Contains("Duct") || cat.Contains("CableTray") || cat.Contains("Conduit");
        if (isCurveBased && !existingBips.Contains(-1004005))
        {
            GRepFace? largestFace = null;
            double largestArea2 = 0;
            foreach (var f in grep.Faces)
            {
                if (f.Envelope.Length != 4) continue;
                double a = (f.Envelope[2] - f.Envelope[0]) * (f.Envelope[3] - f.Envelope[1]);
                if (a > largestArea2) { largestArea2 = a; largestFace = f; }
            }
            if (largestFace != null)
            {
                double faceW = largestFace.Envelope[2] - largestFace.Envelope[0];
                if (faceW > 1e-6)
                    elem.Parameters.Add(BipHelpers.MakeBipParam(-1004005, "CURVE_ELEM_LENGTH", StorageType.Double, faceW));
            }
        }
    }

    /// <summary>
    /// For FamilyInstance elements (doors, windows, furniture, etc.) that lack dimension params,
    /// compute GENERIC_WIDTH/HEIGHT/THICKNESS from the tight box of the element's own geometry
    /// record (the same source the estimates had before the header outline took the element box).
    /// </summary>
    public static void AddBboxDimensionsIfMissing(Element elem, ParsingState state)
    {
        // The tight box of the decoded geometry, else the element's own box (the header outline):
        // the estimates the rules measured before the outline took Element.BoundingBox over.
        var box = state.GrepBlocks.TryGetBoundingBox((uint)elem.Id, out var savedBox) ? savedBox : elem.BoundingBox;
        if (box == null || box.Length != 6) return;
        string cat = elem.Category ?? "";
        if (!cat.Contains("Door") && !cat.Contains("Window") && !cat.Contains("Furniture")
            && !cat.Contains("Generic") && !cat.Contains("Casework")
            && !cat.Contains("Plumbing") && !cat.Contains("Lighting")
            && !cat.Contains("Specialty") && !cat.Contains("Entourage"))
            return;

        double dx = box[3] - box[0];
        double dy = box[4] - box[1];
        double dz = box[5] - box[2];
        if (dx < 1e-6 || dy < 1e-6 || dz < 1e-6) return;

        // Width = max of dx/dy (horizontal), Height = dz, Thickness = min of dx/dy
        double width = Math.Max(dx, dy);
        double thickness = Math.Min(dx, dy);
        double height = dz;

        // Bounding-box estimates: recorded so exact rules never consume them.
        List<int> estimates = [.. elem.BoundingBoxDimensionParamIds ?? []];
        void AddApproximate(int id, string name, double value)
        {
            elem.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.Double, value));
            if (!estimates.Contains(id)) estimates.Add(id);
        }
        // Each id is tested once, before its own add, so a live scan sees what a snapshot of the ids would.
        bool Has(int id)
        {
            foreach (var p in elem.Parameters) if (p.Id == id) return true;
            return false;
        }
        if (!Has(-1001301) && width > 1e-6) // GENERIC_WIDTH
            AddApproximate(-1001301, "GENERIC_WIDTH", width);
        if (!Has(-1001300) && height > 1e-6) // GENERIC_HEIGHT
            AddApproximate(-1001300, "GENERIC_HEIGHT", height);
        if (!Has(-1001302) && thickness > 1e-6) // GENERIC_THICKNESS
            AddApproximate(-1001302, "GENERIC_THICKNESS", thickness);
        if (estimates.Count > 0) elem.BoundingBoxDimensionParamIds = state.Vectors.Share(estimates.ToArray());
    }

    /// <summary>
    /// Resolve the family name of a symbol via the name-table chain: symbol's name entry ->
    /// trailing parent-holder id -> holder's target (the family) -> family name.
    /// </summary>
    private static bool TryResolveFamilyNameViaTable(uint symbolId, ParsingState state, out string famName)
        => TryResolveFamilyNameViaTable(symbolId, state, out famName, out _);

    /// <summary>
    /// Same chain as above, plus a diagnostic <paramref name="stopReason"/> naming the link where
    /// the chain broke ("no-parent-holder" / "no-holder-target" / "no-table-name") when it returns
    /// false. Empty on success.
    /// </summary>
    private static bool TryResolveFamilyNameViaTable(
        uint symbolId, ParsingState state, out string famName, out string stopReason)
    {
        famName = ""; stopReason = "";
        if (!state.NameEntryParentHolder.TryGetValue(symbolId, out var parentHolder))
        { stopReason = "no-parent-holder"; return false; }
        if (!state.NameHolderTarget.TryGetValue(parentHolder, out var familyId))
        { stopReason = "no-holder-target"; return false; }
        if (!state.ElementNameTable.TryGetValue(familyId, out var name))
        { stopReason = "no-table-name"; return false; }
        famName = name;
        return true;
    }

    /// <summary>
    /// Resolve an element's name. Priority: 1. Name table 2. The name its record stores 3. Native 0xFFFF-block or schema-walk
    /// name 4. Block strings (heuristic) 5. Scan strings (heuristic, may be contaminated).
    /// </summary>
    internal static string? ResolveElementName(uint eid, ParsingState state)
    {
        // The class declares no name in any release: whatever the tables below hold for it is a string of a neighbour
        if (state.StoresNoName(eid)) return null;
        if (state.ElementNameTable.TryGetValue(eid, out var tableName))
            return tableName;
        // the class stores no name, so only the name table can have one for it
        if (state.IsGraphicStyle(eid)) return null;
        // a category element has the name its Category stores
        if (state.CategoryNames.TryGetValue(eid, out var category) && category is { BlockCount: 1, Name: not null })
            return category.Name.Length > 0 ? category.Name : null;
        // In a file read by its own schema the name the record stores comes before one taken from its block: that is a
        // string of a type parameter or of a neighbour (a window symbol read as LowE1 instead of its stored AW4)
        if (state.ReadsOwnLayout && state.WideNames.TryGetValue(eid, out var storedWideName) && !string.IsNullOrWhiteSpace(storedWideName))
            return storedWideName;
        // an area scheme is named by the AreaMeasureElem.m_areaElemName it stores (AREA_SCHEME_NAME); the description
        // string in its block comes before the name and is not it
        if (state.ReadsOwnLayout && state.NativeRootClassNames.GetValueOrDefault(eid) == "AreaMeasureElem"
            && state.NativeParams.TryGetValue(eid, out var scheme)
            && scheme.StringFields.GetValueOrDefault("388:m_areaElemName") is { } schemeName && !string.IsNullOrWhiteSpace(schemeName))
            return schemeName;
        // a sketch declares no name; the block bytes the native name is cut from are not a string of its own
        if (state.ReadsOwnLayout && state.IsSketch(eid)) return null;
        // a binding stores the parameter it binds and no name: a string found near its id is that of a sibling binding
        if (state.ReadsOwnLayout && BoundParameterName(eid, state) is { } boundName) return boundName;
        // a symbol, a dimension style and a font name themselves in the record they store; the names below are the first string of a
        // block, which for a system type can be its Type Comments or Keynote, or a string found near the id
        // (a name that the block strings below would give comes from them without its outer spaces, any other one as it is stored)
        if (StoredRecordName(eid, state) is { } recordName)
        {
            if (recordName.StartsWith(WideNativeParams.InternalNamePrefix, StringComparison.Ordinal)) return null;
            return state.ReadsOwnLayout && StringScanner.IsValidElementName(recordName.Trim()) ? recordName.Trim() : recordName;
        }
        if (state.NativeElementNames.TryGetValue(eid, out var nativeName))
            return nativeName;
        if (state.WideNames.TryGetValue(eid, out var wideName) && !string.IsNullOrWhiteSpace(wideName))
            return wideName;
        // A viewport and its drawing store no name: a string found near their id is the number of the sheet or a neighbour's
        // string. In a file read by its own schema a drawing takes the stored name of the view its viewport shows; a viewport
        // is named by its type (set later), so one without a stored type has no name.
        if (state.ReadsOwnLayout && state.NativeRootClassNames.GetValueOrDefault(eid) is "Viewport" or "DBDrawing")
            return state.NativeRootClassNames[eid] == "DBDrawing" ? ShownViewName(eid, state) : null;
        // a 3D viewer stores no name either; it is named by the view it belongs to, which it stores (Viewer.m_dbViewId)
        if (state.ReadsOwnLayout && state.NativeRootClassNames.GetValueOrDefault(eid) == "Viewer3d"
            && StoredViewName(eid, eid, WideNativeParams.ViewerViewKey, state) is { } viewName)
            return viewName;
        // what is left is a string found near the id of a category element: that of another element
        if (state.IsCategoryElement(eid)) return null;
        // a sketch and the classes below declare no name in their schema; a string found near the id is another element's
        if (state.IsSketch(eid)) return null;
        if (state.ReadsOwnLayout && state.NativeRootClassNames.GetValueOrDefault(eid) is { } rootClass
            && (ClassesWithoutName.Contains(rootClass)
                || ClassesNamedByTheirRecord.Contains(rootClass) && StoredRecordName(eid, state) == null && !HasBlockName(eid, state)))
            return null;
        // a part is named by the type of the element it was cut from, which it stores; a string near its id is another element's
        if (state.ReadsOwnLayout && state.NativeParams.TryGetValue(eid, out var part)
            && part.CapturedStringFields?.GetValueOrDefault("1024:m_dPartOriginalTypeName") is { } partName && !string.IsNullOrWhiteSpace(partName))
            return partName;
        if (state.SceneFallbackNames is { } sceneNames)
        {
            // the same order as the read that keeps the strings: block strings, then a string near the id
            if (sceneNames.TryGetValue(eid, out var sceneName)) return sceneName;
            if (state.ElemClassIdx.GetValueOrDefault(eid) is 3607 or 4065 && !state.ElemTable.ContainsKey(eid)) return null;
            return state.SceneFallbackScanNames?.GetValueOrDefault(eid);
        }
        string? foundName = null;
        if (state.ElemStrings.TryGetValue(eid, out var blkStrs))
            foundName = blkStrs.FirstOrDefault(StringScanner.IsValidElementName);
        if (foundName != null) return foundName;
        // SketchPlane (3607) and VarSketch (4065) declare no name; outside the element table nothing else names such a
        // record, so a string near its id is another one's
        if (state.ElemClassIdx.GetValueOrDefault(eid) is 3607 or 4065 && !state.ElemTable.ContainsKey(eid)) return null;
        string? scanName = state.ElemScanStrings.TryGetValue(eid, out var scanStrs) ? ScanName(scanStrs, state) : null;
        // a fill pattern stores its name in its own block, so a string that is not there is another element's
        return scanName != null && state.ReadsOwnLayout && state.NativeRootClassNames.GetValueOrDefault(eid) == "FillPatternElem"
            && blkStrs?.Contains(scanName) != true ? null : scanName;
    }

    /// <summary>The first string found near the id of an element that can be a name. In a file read by its own schema the key of the color
    /// fill data, which the record of a room or area holds, names a storage and no element, and neither do the strings of that storage after it.</summary>
    private static string? ScanName(IEnumerable<string> strings, ParsingState state) =>
        strings.FirstOrDefault(StringScanner.IsValidParamName) is { } name
            && !(state.ReadsOwnLayout && name == "ColorFillSecondaryData") ? name : null;

    /// <summary>Classes whose schema declares no name in any release from 2020 to 2027.</summary>
    private static readonly HashSet<string> ClassesWithoutName = new(StringComparer.Ordinal)
    {
        "CurveElem", "Hub", "ReferencePoint", "AreaTypeElem", "TextNote", "SketchPlane", "VarSketch",
        "CurtainGridLine", "AnalyticalMember", "AnalyticalModelBeam", "AnalyticalModelColumn", "AnalyticalModelIsolatedFoundation",
        "ExtentElem", "SketchGrid", "PostedWarningElem", "WallSweep", "PenWidthTableElem", "PartMaker", "AllPlanTopologies",
        "Path3d", "ContourSpacingElem", "PropertyLineSegment", "DaylightSourceIdSet", "StructSettingsElem", "AutoJoinTracker",
        "CoordinateSystemDisplayElem", "AutoCamSettingsElem", "RvtLinkInstanceAppearanceParentElem", "RevisionCloudsOnSheetsTracker",
        "ExternalParamLock", "EnergyDataSettings", "FabricationSettings", "BaseLevelTracker", "AnalyticalSetTracker",
        "AnalyticalOctreeTracker", "AnalyticalSupportTracker", "GraphSchedColumnTable", "LightSchemeElement",
        "ConnectorElem", "ExtrusionElem", "LegendComponent", "LegendComponentGRepHolder", "Alignment",
        "BlendElem", "FormElem", "FreeFormElement", "RevolutionElem", "SweepElem", "SweptBlendElem", "FamilyGeomCombination",
        "FaceSplitter", "AreaLoad", "LineLoad", "PointLoad", "ReactionsUpToDateElem",
        "RebarShapeFamilyGraphicsElem", "AnalyticalPanel", "AnalyticalOpening",
    };

    /// <summary>Classes that store a name which may be empty; an element without one has no name.</summary>
    private static readonly HashSet<string> ClassesNamedByTheirRecord = new(StringComparer.Ordinal)
    {
        "RefPlane", "SysMullionFamSym", "SysPanelFamSym", "ConceptualConstructionType", "ConceptualSurfaceType",
        "HVACLoadBuildingTypeElem",
    };

    /// <summary>True when the block of a building type for loads holds its name: its reader does not keep that field, so the
    /// name is taken from the strings of its own block.</summary>
    private static bool HasBlockName(uint eid, ParsingState state) =>
        state.NativeRootClassNames.GetValueOrDefault(eid) == "HVACLoadBuildingTypeElem"
        && (state.SceneFallbackNames is { } sceneNames ? sceneNames.ContainsKey(eid)
            : state.ElemStrings.TryGetValue(eid, out var strings) && strings.Any(StringScanner.IsValidElementName));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParsingState, Dictionary<uint, uint>> DrawingViewports = new();

    /// <summary>The stored name of the view a viewport (Viewport.m_dbViewId) shows; a drawing (DBDrawing) belongs to the viewport that
    /// names it in Viewport.m_dbDrawingId. Null when the link or the view's own name is not stored.</summary>
    private static string? ShownViewName(uint eid, ParsingState state)
    {
        uint viewportId = eid;
        if (state.NativeRootClassNames.GetValueOrDefault(eid) == "DBDrawing" && !ViewportsOfDrawings(state).TryGetValue(eid, out viewportId)) return null;
        return StoredViewName(eid, viewportId, "1990:m_dbViewId", state);
    }

    /// <summary>The viewport that names each drawing in Viewport.m_dbDrawingId.</summary>
    private static Dictionary<uint, uint> ViewportsOfDrawings(ParsingState state) => DrawingViewports.GetValue(state, s =>
    {
        var map = new Dictionary<uint, uint>();
        foreach (var (id, record) in s.NativeParams.Having(NativeParameterStore.Features.ViewportDrawing))
            if (record.Fields.TryGetValue("1990:m_dbDrawingId", out int drawing) && drawing > 0) map.TryAdd((uint)drawing, id);
        return map;
    });

    /// <summary>The stored name of the view whose identifier <paramref name="field"/> of <paramref name="holder"/> holds.</summary>
    private static string? StoredViewName(uint eid, uint holder, string field, ParsingState state)
    {
        if (!state.NativeParams.TryGetValue(holder, out var record)
            || !record.Fields.TryGetValue(field, out int viewId) || viewId <= 0 || (uint)viewId == eid) return null;
        return NameOfView((uint)viewId, state);
    }

    /// <summary>The name of a view, for the view and for what stands for it: the one its record stores (DBView.m_viewName), else that of the
    /// name table. The record is asked as well: the name of a view is not always among the names collected from the blocks.</summary>
    private static string? NameOfView(uint viewId, ParsingState state) =>
        state.WideNames.GetValueOrDefault(viewId) is { } stored && !string.IsNullOrWhiteSpace(stored) ? stored
        : ViewNameOfRecord(viewId, state) is { } recorded && !string.IsNullOrWhiteSpace(recorded) ? recorded
        : state.ElementNameTable.GetValueOrDefault(viewId) is { } listed && !string.IsNullOrWhiteSpace(listed) ? listed : null;

    /// <summary>The record of the view stores a blank name, so a string found for the view is not its name either.</summary>
    private static bool StoresBlankViewName(uint viewId, ParsingState state) =>
        NameOfView(viewId, state) == null && ViewNameOfRecord(viewId, state) != null;

    /// <summary>DBView.m_viewName as the record of a view stores it, blank or not; null where the record has none.</summary>
    private static string? ViewNameOfRecord(uint viewId, ParsingState state) =>
        state.NativeParams.TryGetValue(viewId, out var record) ? record.CapturedStringFields?.GetValueOrDefault(WideNativeParams.ViewNameKey) : null;

    /// <summary>The name in the element's own record: SymbolInfo.m_name of a Symbol (106), Font.m_name of a FontElem (1926).
    /// Another class holds a symbol info or a font as a value, whose name is not the name of the element.</summary>
    private static string? StoredRecordName(uint eid, ParsingState state)
    {
        ushort recordClass = state.ElemClassIdx.GetValueOrDefault(eid);
        string? rootClass = state.ReadsOwnLayout ? state.NativeRootClassNames.GetValueOrDefault(eid) : null;
        // a dimension style of a file read by its own schema is a SymbolInfo as well; a string found near its id is a font or another element's text
        string? field = recordClass == 1926 ? "1923:m_name"
            : TfBlockDeserializer.IsSubclassOf(recordClass, 106) || rootClass == "DimensionStyle" ? "3905:m_name" : null;
        // The class decides before the record is decoded: most elements are none of these.
        if (field == null && rootClass != "TilePatternType" || !state.NativeParams.TryGetValue(eid, out var record)) return null;
        // a tile pattern type leaves its symbol info empty and is named by the pattern it holds (1/3 Step)
        if (rootClass == "TilePatternType" && record.StringFields.GetValueOrDefault("tile:m_name") is { } pattern && !string.IsNullOrWhiteSpace(pattern))
            return pattern;
        string? name = field == null ? null : record.StringFields.GetValueOrDefault(field);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>Resolves authored names of project types after the direct reader has established instance-to-type links.</summary>
    internal static int ApplySourceIfcOccurrenceNames(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element> byId)
    {
        int applied = 0;
        foreach (var element in elements)
        {
            if (element.Id <= 0 || element.IsBlockOnly || element.NativeIsSymbol == true
                || element.CategoryId is not int category || !byId.ContainsKey(element.Id)
                || state.ElementNameTable.ContainsKey((uint)element.Id)
                || state.NativeElementNames.ContainsKey((uint)element.Id)
                || state.WideNames.ContainsKey((uint)element.Id))
                continue;

            // The root's master symbol and the validated system type are actual source links.
            // TypeId by itself can also come from compatibility inference.
            int? typeId = element.SerializedSystemTypeId ?? element.SerializedStairTypeId ?? element.SerializedStairsRailingAttrId
                ?? element.NativeMasterSymbolId;
            if (typeId is not > 0 || typeId == element.Id || !byId.TryGetValue(typeId.Value, out var type)
                || type.IsBlockOnly || type.NativeIsSymbol != true
                || type.CategoryId != category && !(category == -2000032 && type.CategoryId == -2001300)
                || !state.OwnedElementClassRoots.TryGetValue((uint)type.Id, out var root) || root.BlockCount != 1)
                continue;

            uint key = (uint)type.Id;
            string? name = state.OwnSourceIfcSymbolNames.GetValueOrDefault(key) ?? state.ElementNameTable.GetValueOrDefault(key)
                ?? state.NativeElementNames.GetValueOrDefault(key);
            if (string.IsNullOrWhiteSpace(name) || element.Name == name) continue;
            element.Name = name;
            applied++;
        }
        return applied;
    }

    /// <summary>Once the blocks are scanned: a scene read keeps of the strings of an element's blocks only those its readers
    /// can choose, the first valid element name, the first caption behind an ampersand and the first valid parameter name.
    /// Elements with a parameter id keep all of theirs (see ExtractForgeParamDefs and the caption lookup by id).</summary>
    internal static void CompactBlockStrings(ParsingState state)
    {
        if (state.KeepExportProvenance || !state.SceneOnly) return;

        var texts = new HashSet<string>(StringComparer.Ordinal);
        string Shared(string text)
        {
            if (texts.TryGetValue(text, out string? known)) return known;
            texts.Add(text);
            return text;
        }
        foreach (var (id, strings) in state.ElemStrings)
        {
            if (strings.Exists(text => text.StartsWith("autodesk.parameter."))) continue;
            string? name = strings.Find(StringScanner.IsValidElementName);
            string? caption = strings.Find(text => text.StartsWith('&') && text.Length > 1);
            string? parameter = strings.Find(StringScanner.IsValidParamName);
            // Removal and a change in place keep the enumeration valid.
            strings.RemoveAll(text => !ReferenceEquals(text, name) && !ReferenceEquals(text, caption) && !ReferenceEquals(text, parameter));
            if (strings.Count == 0) state.ElemStrings.Remove(id);
            else
            {
                for (int i = 0; i < strings.Count; i++) strings[i] = Shared(strings[i]);
                strings.Capacity = strings.Count;
            }
        }
        state.ElemStrings.TrimExcess();
        state.ElemBipDoubles.TrimExcess();
    }

    internal static void CompactSceneNameCandidates(ParsingState state)
    {
        if (state.KeepExportProvenance) return;

        // Parameter captions still need the block strings even when an authoritative element name exists.
        state.SceneParameterNames = CollectParameterDefinitionNames(state);
        var names = new Dictionary<uint, string>();
        var scanNames = new Dictionary<uint, string>();
        // Removing the current entry preserves enumeration and releases candidates as they are consumed.
        foreach (var (id, strings) in state.ElemStrings)
        {
            if (strings.FirstOrDefault(StringScanner.IsValidElementName) is { } name)
                names.Add(id, name);
            state.ElemStrings.Remove(id);
        }
        state.ElemStrings = new();
        foreach (var (id, strings) in state.ElemScanStrings)
        {
            if (!names.ContainsKey(id) && ScanName(strings, state) is { } name)
                scanNames.Add(id, name);
            state.ElemScanStrings.Remove(id);
        }
        state.ElemScanStrings = new();
        state.SceneFallbackNames = names;
        state.SceneFallbackScanNames = scanNames;
    }

    internal static Dictionary<int, string> CollectParameterDefinitionNames(ParsingState state)
    {
        if (state.SceneParameterNames is { } sceneNames) return sceneNames;

        // Use ForgeParamDefs or an &-prefixed string from the block, never an element's scan name.
        var names = new Dictionary<int, string>();
        foreach (var (id, definition) in state.ForgeParamDefs)
            if (definition.DisplayName is { } name) names[(int)id] = name;
        foreach (var (id, strings) in state.ElemStrings)
            if (!names.ContainsKey((int)id) && strings.FirstOrDefault(s => s.StartsWith('&') && s.Length > 1) is { } name)
                names[(int)id] = name[1..];
        return names;
    }

    /// <summary>The caption of the parameter a binding (ParamBinding.m_paramId) binds, as the file stores it; null for another class or
    /// when the parameter has no stored name.</summary>
    private static string? BoundParameterName(uint eid, ParsingState state)
    {
        if (state.NativeRootClassNames.GetValueOrDefault(eid) != "ParamBinding"
            || !state.NativeParams.TryGetValue(eid, out var binding)
            || !binding.Fields.TryGetValue("m_paramId", out int parameterId) || parameterId <= 0)
            return null;
        return state.WideNames.TryGetValue((uint)parameterId, out string? caption) && !string.IsNullOrWhiteSpace(caption) ? caption : null;
    }

    public static void BuildElemTableElement(
        uint elemId, uint typeId, ParsingState state, RevitFileInfo rvtInfo, HashSet<int>? parameterIds = null)
        => rvtInfo.Elements.Add(CreateElemTableElement(elemId, typeId, state, parameterIds ?? new()));

    // A loop over the list: Select and ToList over its uint ids run interpreted in the browser build.
    private static List<int> SignedIds(ReadOnlySpan<uint> ids)
    {
        var signed = new List<int>(ids.Length);
        foreach (uint id in ids) signed.Add((int)id);
        return signed;
    }

    internal sealed class TableElementTiming
    {
        internal long Identity;
        internal long RecordParameters;
        internal long GeometryRead;
        internal long GeometryPlacement;
        internal long ValueParameters;
        internal long TransformsAndAttachments;
        internal int Count;
        internal int GeometryCount;

        internal static long Advance(ref long previous)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long elapsed = now - previous;
            previous = now;
            return elapsed;
        }
    }

    internal static Element CreateElemTableElement(
        uint elemId, uint typeId, ParsingState state, HashSet<int> parameterIds, TableElementTiming? timing = null,
        DirectSymbol? directSymbol = null)
    {
        long started = timing == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        var elem = new Element { Id = (int)elemId, TypeId = -1 };
        elem.NativeHeaderCategoryId = state.HeaderCategories.GetValueOrDefault(elemId);
        elem.NativeHeaderDesignOptionId = state.HeaderDesignOption(elemId);
        elem.NativeRootClassName = state.NativeRootClassNames.GetValueOrDefault(elemId);
        elem.RebarBars = state.RebarBars.GetValueOrDefault(elemId);
        elem.SceneReinforcement = state.SceneReinforcement?.GetValueOrDefault(elemId);
        elem.PlanWire = state.PlanWires?.GetValueOrDefault(elemId);
        elem.ElectricalCircuit = state.ElectricalCircuits?.GetValueOrDefault(elemId);
        elem.Matchline = state.Matchlines?.GetValueOrDefault(elemId);
        elem.AreaReinforcementPlane = state.AreaReinforcementPlanes.GetValueOrDefault(elemId);
        elem.JoistSystem = state.JoistSystems.GetValueOrDefault(elemId);
        if (elem.NativeRootClassName is { } rootName) elem.NativeRootClassChain = state.WideSchema?.ChainOf(rootName);
        if (state.WideSchema is { } wideSchema && wideSchema.ByName("Symbol") is { } symbolClass
            && elem.NativeRootClassName != null && wideSchema.ByName(elem.NativeRootClassName) is { } rootClass)
            elem.NativeIsSymbol = wideSchema.IsSubclassOf(rootClass.Id, symbolClass.Id);

        elem.UniqueId = BuildUniqueId(elemId, state);

        int? wideHeaderCategory = elem.NativeHeaderCategoryId is int header && header != -1
            ? header
            : elem.NativeRootClassName == "ProjectPhase" || state.ElemClassIdx.GetValueOrDefault(elemId) == 0x0BF9
                ? -2000112
                : null;
        if (state.WideSchema != null && !state.R22View)
        {
            // a file with 64-bit ids: the rest of this method is the Revit 2022 record and stream
            // heuristics. The element is what the file's own tables and the schema-driven block
            // walk give: the header category is exact.
            if (elem.NativeRootClassName is "Rebar" or "RebarInSystem"
                && elem.RebarBars is { BarTypeId: > 0, IsFreeForm: false } bars
                && state.NativeRootClassNames.GetValueOrDefault((uint)bars.BarTypeId) == "RebarBarType")
                elem.TypeId = bars.BarTypeId;
            if (wideHeaderCategory is int resolvedHeader)
            {
                elem.CategoryId = resolvedHeader;
                if (BuiltInCategoryNames.Lookup.TryGetValue(resolvedHeader, out var headerName)) elem.Category = headerName;
                if (resolvedHeader == -2000112 && state.WideNames.TryGetValue(elemId, out var widePhaseName) && !string.IsNullOrWhiteSpace(widePhaseName))
                    elem.Name = widePhaseName;
                if (elemId == 0 && resolvedHeader == -2000112)
                {
                    if (elem.ParameterById(-1140362) == null)
                        elem.Parameters.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, resolvedHeader));
                    if (elem.ParameterById(-1140363) == null)
                        elem.Parameters.Add(BipHelpers.MakeBipParam(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, resolvedHeader));
                }
            }
            // No name table or string scan reaches this layout: a duct or piping system type has the name its own record
            // stores, which the IFC export gives as the object type of its systems
            if (state.IsSystemType(elemId) && StoredRecordName(elemId, state) is { } systemTypeName)
                elem.Name = systemTypeName;
            // A scene measures the perimeter of a slab only where the history says that nothing cuts it.
            if (state.NativeRootClassNames.GetValueOrDefault(elemId) is "Floor" or "Ceiling" or "RoofSoffit" or "BuildingPad"
                && state.HostCutOutSteps.TryGetValue(elemId, out var slabCuts))
                elem.CutOutSteps = slabCuts;
            if (state.ReadSourceSceneGeometry)
            {
                elem.Name ??= ResolveElementName(elemId, state);
                if (timing != null) timing.Identity += TableElementTiming.Advance(ref started);
                bool hasSourceGeometry = state.GrepBlocks.TryGetValue(elemId, out var sourceGeometry);
                if (timing != null) timing.GeometryRead += TableElementTiming.Advance(ref started);
                if (hasSourceGeometry && sourceGeometry != null)
                {
                    elem.PlacementOriginZ = PlacementOriginZ(sourceGeometry);
                    AttachGRepGeometry(elem, sourceGeometry, state, directSymbol);
                    if (timing != null) timing.GeometryCount++;
                }
                if (timing != null) timing.GeometryPlacement += TableElementTiming.Advance(ref started);
                if (state.KeepExportProvenance)
                {
                    AttachFamilyCutGeometry(elem, elemId, state);
                    if (state.OwnWallLocationLines.TryGetValue(elemId, out var wallLine))
                        SetLocationCurve(elem, wallLine, state.Directions);
                    if (elem.CategoryId is -2000023 or -2000014 or -2000171)
                        BuildInstanceTransform(elem, elemId, state);
                }
            }
            if (timing != null)
            {
                if (state.ReadSourceSceneGeometry)
                    timing.TransformsAndAttachments += TableElementTiming.Advance(ref started);
                else
                    timing.Identity += TableElementTiming.Advance(ref started);
                timing.Count++;
            }
            return elem;
        }

        elem.Name = ResolveElementName(elemId, state);
        // a bar of a file with its own schema stores the bar type it is made of; the name is that of the type, which the
        // type link gives later, not a string found near its id
        if (state.ReadsOwnLayout && elem.NativeRootClassName is "Rebar" or "RebarInSystem"
            && elem.RebarBars is { BarTypeId: > 0, IsFreeForm: false } schemaBars
            && state.NativeRootClassNames.GetValueOrDefault((uint)schemaBars.BarTypeId) == "RebarBarType")
        {
            elem.TypeId = schemaBars.BarTypeId;
            if (!state.ElementNameTable.ContainsKey(elemId) && !state.WideNames.ContainsKey(elemId)) elem.Name = null;
        }
        parameterIds.Clear();
        if (timing != null) timing.Identity += TableElementTiming.Advance(ref started);

        GRepData? grepDataForElem = null;
        if (state.Records.TryGetValue(elemId, out var rec))
        {
            if (rec.CategoryId.HasValue)
            {
                elem.CategoryId = rec.CategoryId.Value;
                if (BuiltInCategoryNames.Lookup.TryGetValue(rec.CategoryId.Value, out var catName))
                    elem.Category = catName;
            }

            if (rec.References.Count > 0)
            {
                elem.SetReferences(SignedIds(rec.ReferenceIds), state.KeepExportProvenance);
                elem.ReferencesBehindDoubles = rec.ReferencesBehindDoubles;
                if (state.KeepExportProvenance)
                {
                    var refStrings = new Dictionary<string, List<string>>();
                    foreach (var refId in rec.References)
                    {
                        if (refId == elemId) continue;
                        if (!state.ElemTable.ContainsKey(refId)) continue;
                        if (state.ElemStrings.TryGetValue(refId, out var refStrs) && refStrs.Count > 0)
                        {
                            string label = state.ElemClassIdx.TryGetValue(refId, out var refClassId)
                                ? $"Ref_T{refClassId}" : $"Ref_E{refId}";
                            if (!refStrings.ContainsKey(label))
                                refStrings[label] = refStrs.Take(5).ToList();
                        }
                    }
                    if (refStrings.Count > 0) elem.RefStrings = refStrings;
                }
            }

            AddBodyBipParams(elem, rec, elemId, state, parameterIds);
            AddUserParams(elem, rec, elemId, state, parameterIds);
        }

        if (!elem.CategoryId.HasValue && wideHeaderCategory is int wideCat)
        {
            elem.CategoryId = wideCat;
            if (BuiltInCategoryNames.Lookup.TryGetValue(wideCat, out var catName))
                elem.Category = catName;
        }

        if (timing != null) timing.RecordParameters += TableElementTiming.Advance(ref started);
        bool hasGeometry = state.GrepBlocks.TryGetValue(elemId, out grepDataForElem);
        if (timing != null) timing.GeometryRead += TableElementTiming.Advance(ref started);
        if (hasGeometry && grepDataForElem != null)
        {
            // The tight box of the record stays on the geometry; the element box comes from the
            // header outline (ApplyHeaderBoundingBoxes).
            elem.Geometry = OwnGeometry(elemId, grepDataForElem, state);
            elem.LightSourceGeometry = BuildLightSourceGeometry(grepDataForElem, state);
            ExpandInstanceGeometry(elem, grepDataForElem, state, directSymbol: directSymbol, deferFor: elemId);
            if (timing != null) timing.GeometryCount++;
        }
        if (timing != null) timing.GeometryPlacement += TableElementTiming.Advance(ref started);

        AddBipDoubles(elem, elemId, state, parameterIds);
        AddBipInts(elem, elemId, state, parameterIds);
        AddBaseFields(elem, elemId, state, parameterIds);
        AddComputedElementParams(elem, parameterIds);

        AttachFamilyCutGeometry(elem, elemId, state);

        if (grepDataForElem != null)
            AddComputedBipsFromGeometry(elem, grepDataForElem, state);
        if (timing != null) timing.ValueParameters += TableElementTiming.Advance(ref started);

        AddBboxDimensionsIfMissing(elem, state);
        BuildLocationCurve(elem, elemId, state);
        BuildInstanceTransform(elem, elemId, state);
        ExpandTransformOnlyInstanceGeometry(elem, elemId, state);
        AttachComputedSymbolGeometry(elem, elemId, state);
        AttachDimension(elem, elemId, state);
        AttachSketchCurve(elem, elemId, state);

        ApplyOwnWallPlanarBody(elem, state);
        LeavePlacedFacesToDemand(elem, elemId, grepDataForElem, state, transformOnly: true);
        LeaveUndrawnFacesToDemand(elem, elemId, state);
        if (timing != null)
        {
            timing.TransformsAndAttachments += TableElementTiming.Advance(ref started);
            timing.Count++;
        }
        return elem;
    }

    /// <summary>
    /// Attach decoded 0x091F dimension/constraint geometry, defaulting the category to
    /// OST_Dimensions when no more specific category was found.
    /// </summary>
    private static void AttachDimension(Element elem, uint id, ParsingState state)
    {
        if (!state.Dimensions.TryGetValue(id, out var dim)) return;
        elem.Dimension = dim;
        if (!elem.CategoryId.HasValue)
        {
            elem.CategoryId = -2000260; // OST_Dimensions
            if (BuiltInCategoryNames.Lookup.TryGetValue(-2000260, out var dn)) elem.Category = dn;
        }

        // Dimension bookkeeping params: DIM_REFERENCE_COUNT = number of decoded reference points
        // (matches Revit exactly), DIM_LEADER default = 1.
        bool hasRefCount = false, hasLeader = false;
        foreach (var p in elem.Parameters)
        {
            if (p.Id == -1006520) hasRefCount = true;
            else if (p.Id == -1004515) hasLeader = true;
        }
        if (!hasRefCount && dim.Points.Count > 0)
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1006520, "DIM_REFERENCE_COUNT", StorageType.Integer, dim.Points.Count));
        if (!hasLeader)
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1004515, "DIM_LEADER", StorageType.Integer, 1));
    }

    /// <summary>Attach a decoded 0x0346 sketch-line curve (Line/Arc) as the element location.</summary>
    private static void AttachSketchCurve(Element elem, uint id, ParsingState state)
    {
        if (elem.Location == null && state.SketchCurves.TryGetValue(id, out var lc))
            elem.Location = lc;
        elem.NativeModelArc ??= state.CurveGeometry.GetValueOrDefault(id).Arc;
    }

    /// <summary>In a file read by its own schema, the symbol an element refers to where its type was guessed to be a viewport, which is no
    /// type; the guess itself where it refers to none. A viewer refers to its viewport and to the view type. The same holds for a viewer whose
    /// own category was only guessed from its family (<paramref name="categoryOfFamily"/>) and whose type was guessed to be a view by it. Of
    /// the symbols it refers to, the view type stored for the element or for its view comes first, also before a guessed view type, then any
    /// view type, then another symbol. A symbol of another category is none of them: the element refers to the types of its texts and lines
    /// too. A view type it does not refer to is no type of it either (a drawing has none).</summary>
    internal static int SymbolBeforeViewport(Element e, int guess, IReadOnlyDictionary<int, Element> byId, ParsingState? state,
        bool categoryOfFamily = false)
    {
        if (state?.ReadsOwnLayout != true || byId.GetValueOrDefault(guess) is not { } target) return guess;
        if ((target.IsViewport || target.IsViewType) && ReferencedViewType(e, byId, state) is int stored) return stored;
        if (!target.IsViewport
            && !(categoryOfFamily && e.NativeRootClassName == "Viewer" && target.NativeIsSymbol == false)) return guess;
        int found = guess;
        foreach (int r in e.ReadReferences ?? [])
        {
            if (r == e.Id || byId.GetValueOrDefault(r) is not { NativeIsSymbol: true } symbol || !e.CanTakeTypeFrom(symbol)
                || !categoryOfFamily && e.CategoryId.HasValue && symbol.CategoryId.HasValue && symbol.CategoryId != e.CategoryId) continue;
            if (symbol.IsViewType) return r;
            if (found == guess) found = r;
        }
        return found;
    }

    /// <summary>The view type the file stores for an element or for its view (<see cref="StoredViewType"/>), where it is one the element can
    /// have and refers to. Null otherwise.</summary>
    private static int? ReferencedViewType(Element e, IReadOnlyDictionary<int, Element> byId, ParsingState state) =>
        StoredViewType(e, state) is int stored && byId.GetValueOrDefault(stored) is { NativeIsSymbol: true } type && type.IsViewType
        && e.CanTakeTypeFrom(type) && e.ReadReferences?.Contains(stored) == true ? stored : null;

    /// <summary>The type the file stores for an element, where the element refers to it: its view type (<see cref="ReferencedViewType"/>), or
    /// the one its own record names (a wall, a floor, a duct). Null otherwise.</summary>
    internal static int? StoredType(Element e, IReadOnlyDictionary<int, Element> byId, ParsingState state) =>
        ReferencedViewType(e, byId, state) ?? (state.SystemOccurrenceTypeIds.TryGetValue((uint)e.Id, out var own)
            && own is { BlockCount: 1, TypeId: > 0 } && byId.GetValueOrDefault(own.TypeId.Value) is { NativeIsSymbol: true } type
            && e.CanTakeTypeFrom(type) && e.ReadReferences?.Contains(own.TypeId.Value) == true ? own.TypeId : null);

    /// <summary>The view an element is or stands for: a view itself, the view a viewer belongs to, or the one shown by the viewport of a drawing.
    /// Null for any other element and where the link is not stored.</summary>
    internal static uint? ViewOf(Element e, ParsingState state)
    {
        uint id = (uint)e.Id;
        // An element outside the element table is built without its class, which is known all the same.
        string? className = e.NativeRootClassName ?? state.NativeRootClassNames.GetValueOrDefault(id);
        if (className == null) return null;
        if (className == "DBDrawing")
            return ViewportsOfDrawings(state).TryGetValue(id, out uint viewport) ? Linked(viewport, "1990:m_dbViewId") : null;
        var chain = e.NativeRootClassChain ?? state.WideSchema?.ChainOf(className);
        if (className == "DBView" || chain?.Contains("DBView") == true) return id;
        // The record of an element can lie in scratch storage: only that of a viewer is read.
        return className == "Viewer" || chain?.Contains("Viewer") == true ? Linked(id, WideNativeParams.ViewerViewKey) : null;

        uint? Linked(uint holder, string field) => state.NativeParams.TryGetValue(holder, out var record)
            && record.Fields.TryGetValue(field, out int view) && view > 0 && (uint)view != id ? (uint)view : null;
    }

    /// <summary>The link of a viewport to the view it shows (Viewport.m_dbViewId), and whether the file stores one: an empty link says that the viewport shows no view, and
    /// nothing else may stand in for it.</summary>
    private static (bool Stored, uint? View) ViewLinkOfViewport(Element e, ParsingState state) =>
        IsViewport(e, state) && state.NativeParams.TryGetValue((uint)e.Id, out var record) && record.Fields.TryGetValue("1990:m_dbViewId", out int view)
            ? (true, view > 0 && view != e.Id ? (uint)view : null) : (false, null);

    private static bool IsViewport(Element e, ParsingState state)
    {
        // An element outside the element table is built without its class, which is known all the same.
        string? className = e.NativeRootClassName ?? state.NativeRootClassNames.GetValueOrDefault((uint)e.Id);
        return className != null && (className == "Viewport" || (e.NativeRootClassChain ?? state.WideSchema?.ChainOf(className))?.Contains("Viewport") == true);
    }

    /// <summary>The view type stored by the view an element is or stands for (<see cref="ViewOf"/>).</summary>
    private static int? StoredViewType(Element e, ParsingState state) =>
        ViewOf(e, state) is uint view && state.NativeParams.TryGetValue(view, out var record)
        && record.Fields.TryGetValue("m_dbViewTypeId", out int type) && type > 0 ? type : null;

    /// <summary>The element can take its type from the other one: it is a type for it, or it stands for the symbol the element refers to
    /// (<see cref="SymbolBeforeViewport"/>).</summary>
    private static bool LeadsToType(Element e, Element other, IReadOnlyDictionary<int, Element> byId, ParsingState? state,
        bool categoryOfFamily = false) => e.CanTakeTypeFrom(other)
            || e.NativeIsSymbol != true && e.CanInferTypeFrom(other) && SymbolBeforeViewport(e, other.Id, byId, state, categoryOfFamily) != other.Id;

    /// <summary>In a file read by its own schema: a viewport or the drawing of its view, with an element that is no symbol guessed as its
    /// type. The two refer to each other and to their view, and none of these is a type.</summary>
    private static bool IsViewportWithoutType(Element e, int guess, IReadOnlyDictionary<int, Element> byId, ParsingState? state) =>
        state?.ReadsOwnLayout == true && (e.IsViewport || e.NativeRootClassName == "DBDrawing")
        && byId.GetValueOrDefault(guess)?.NativeIsSymbol == false;

    /// <summary>The vote for the type of an element that names none: which of the elements it refers to the others of its category refer to
    /// as well, or have as their type.</summary>
    private sealed class TypeVotes
    {
        private readonly IReadOnlyDictionary<int, Element> _byId;
        private readonly ParsingState? _state;
        // Type element ids that some element already carries (from the binary body).
        private readonly HashSet<int> _seed = new();
        // For each candidate id, how many distinct elements of each category reference it. A type
        // element is referenced predominantly by its instances (one category).
        private readonly Dictionary<int, (int Category, int Count, int Total)> _refCat = new();
        private readonly Dictionary<(int Reference, int Category), int> _otherCategories = new();

        internal TypeVotes(RevitFileInfo info, IReadOnlyDictionary<int, Element> byId, ParsingState? state)
        {
            (_byId, _state) = (byId, state);
            var seenRefs = new HashSet<int>();
            foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
            {
                int t = e.FirstTypeVote;
                if (t > 0) _seed.Add(t);
                if (e.TypeGuessOnNoType > 1000) _seed.Add(e.TypeGuessOnNoType);
                // Symbol definitions reference other symbols without being occurrences of them.
                if (e.SymbolFamilyId.HasValue || e.ReadReferences is not { Count: > 0 } || e.CategoryId is not int c) continue;
                seenRefs.Clear();
                foreach (var r in e.ReadReferences)
                {
                    if (r <= 1000 || !seenRefs.Add(r) || byId.TryGetValue(r, out var target) && !e.CanInferTypeFrom(target)) continue;
                    ref var votes = ref CollectionsMarshal.GetValueRefOrAddDefault(_refCat, r, out bool exists);
                    if (!exists) votes.Category = c;
                    votes.Total++;
                    if (votes.Category == c) votes.Count++;
                    else CollectionsMarshal.GetValueRefOrAddDefault(_otherCategories, (r, c), out _)++;
                }
            }
        }

        /// <summary>The element the vote takes for the type, or -1.</summary>
        internal int Choose(Element e)
        {
            int chosen = -1;
            if (e.ReadReferences is not { } references) return chosen;
            if (e.CategoryId is not int category)
            {
                // No category to disambiguate by - only trust a referenced known type.
                foreach (var r in references)
                    if (r > 1000 && r != e.Id && _seed.Contains(r) && (!_byId.TryGetValue(r, out var known) || LeadsToType(e, known, _byId, _state))) return r;
                return chosen;
            }
            int bestScore = -1;
            // Votes are fixed. A repeated candidate has the same score and cannot win a tie.
            foreach (var r in references)
            {
                if (r <= 1000 || r == e.Id) continue;
                // candidate's own category must be compatible (null or same) - excludes
                // levels/phases.
                if (_byId.TryGetValue(r, out var re) && (!LeadsToType(e, re, _byId, _state) || re.CategoryId.HasValue && re.CategoryId != category)) continue;

                _refCat.TryGetValue(r, out var votes);
                int n = votes.Category == category ? votes.Count : _otherCategories.GetValueOrDefault((r, category));
                bool knownType = _seed.Contains(r);
                bool qualifies = (n >= 2 && votes.Total > 0 && (double)n / votes.Total >= 0.6) || knownType;
                if (!qualifies) continue;

                int score = n + (knownType ? 100 : 0);
                if (score > bestScore) { bestScore = score; chosen = r; }
            }
            return chosen;
        }
    }

    /// <summary>
    /// Resolve ELEM_TYPE_PARAM / ELEM_FAMILY_AND_TYPE_PARAM / SYMBOL_ID_PARAM to the real type
    /// element id for instances whose binary body didn't carry it.
    /// </summary>
    internal static void ResolveTypeParams(RevitFileInfo info, IReadOnlyDictionary<int, Element> byId,
        ParsingState? state = null, Action<Element>? archiveParameters = null)
    {
        // A graphic style and a category element are no type: a guess that lands on one makes none. The type parameters then follow
        // the type id of the element where that names a type of its category and the guess is of another one, as the later fix of
        // the type parameters (EnrichTypeLevelBips) makes them follow it; otherwise the element has none.
        bool NoType(int id) => state?.StoresNoType((uint)id) == true;
        bool Excluded(Element e, int id) => byId.TryGetValue(id, out var target) && !e.CanInferTypeFrom(target);
        int TypeOfGuess(Element e, int guess)
        {
            if (!NoType(guess) && !IsViewportWithoutType(e, guess, byId, state)) return guess;
            if (e.TypeId > 0 && byId.TryGetValue(e.TypeId, out var typeOfId) && typeOfId.CategoryId == e.CategoryId
                && byId.TryGetValue(guess, out var landedOn) && landedOn.CategoryId != e.CategoryId) return e.TypeId;
            e.TypeGuessOnNoType = guess;
            return -1;
        }

        var additions = new List<Parameter>(4);
        void AddMissingTypeParameters(Element element, int typeId, bool includeFamily)
        {
            additions.Clear();
            var archived = archiveParameters == null ? null : element.ReadParameters as Element.IArchivedParameters;
            Add(BuiltIns.BuiltInParameter.ELEM_TYPE_PARAM, "ELEM_TYPE_PARAM");
            Add(BuiltIns.BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM, "ELEM_FAMILY_AND_TYPE_PARAM");
            Add(BuiltIns.BuiltInParameter.SYMBOL_ID_PARAM, "SYMBOL_ID_PARAM");
            if (includeFamily && !(archived?.HasFamilyParameter ?? element.ReadParameters.Any(p => p.Id == -1002051)))
                additions.Add(BipHelpers.MakeBipParam(-1002051, "ELEM_FAMILY_PARAM", StorageType.ElementId, typeId));
            if (additions.Count == 0) return;
            if (archived != null) archived.AppendDefaults(CollectionsMarshal.AsSpan(additions));
            else element.Parameters.AddRange(additions);

            void Add(BuiltIns.BuiltInParameter id, string name)
            {
                if (!element.ReadTypeParameterReference(id).IsPresent)
                    additions.Add(BipHelpers.MakeBipParam((int)id, name, StorageType.ElementId, typeId));
            }
        }

        // Weak (automatic) dimensions reference their dim style FIRST - a small built-in element id
        // (e.g. 277), below the >1000 cutoff of the voting heuristic underneath.
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            if (e.CategoryId != -2000261 || e.SymbolFamilyId.HasValue || e.ReadReferences is not { Count: > 0 }) continue;
            int t = e.ReadReferences[0];
            if (t <= 0 || e.FirstTypeVote > 0 || Excluded(e, t)) continue;
            t = TypeOfGuess(e, t);
            if (t <= 0) continue;
            AddMissingTypeParameters(e, t, includeFamily: true);
        }

        var votes = new TypeVotes(info, byId, state);
        var unresolved = new List<Element>();
        foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
            if (e.FirstTypeVote <= 0 && !e.SymbolFamilyId.HasValue && e.ReadReferences is { Count: > 0 }
                && e.TypeGuessOnNoType == 0 && state?.HasNoType((uint)e.Id) != true) unresolved.Add(e); // a style or a category element has no type

        foreach (var e in ElementsWithParameterEdits(unresolved, archiveParameters))
        {
            if (e.ReadReferences is null) continue;
            // The element can be known by a type already: the parameters name that one, not another symbol the element refers to (the hook
            // of a bar). An element whose header stores no category (a font, a warning) is none that has a type: where that was only picked
            // among its references, the vote has to find one as well, and the parameters still name the one the element is known by.
            int typeById = state?.ReadsOwnLayout == true && e.TypeId > 0 && byId.TryGetValue(e.TypeId, out var typeOfElement)
                && typeOfElement.NativeIsSymbol == true && e.CanTakeTypeFrom(typeOfElement) ? e.TypeId : -1;
            bool needsVote = typeById > 0 && state!.PickedTypes.Contains((uint)e.Id)
                && e.NativeHeaderCategoryId is null or Compact.CompactHeaderCategory.NullCategory;
            int chosen = typeById > 0 && !needsVote ? typeById : votes.Choose(e);
            if (needsVote && chosen > 0) chosen = typeById;
            if (chosen < 0) continue;
            chosen = TypeOfGuess(e, SymbolBeforeViewport(e, chosen, byId, state));
            if (chosen <= 0) continue;
            AddMissingTypeParameters(e, chosen, includeFamily: false);
        }
    }

    /// <summary>
    /// "Design Option" (DESIGN_OPTION_PARAM, string) is "Main Model" for an element outside any
    /// design option (DESIGN_OPTION_ID -1, or -4 on Material elements), and "set : option" for one in an option.
    /// </summary>
    internal static void ApplyDerivedDesignOptionName(RevitFileInfo info, Action<Element>? archiveParameters)
    {
        DesignOptions? options = null;
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            // The element header names the option; DESIGN_OPTION_ID can still hold the default -1, so it cannot say "Main Model" here.
            if (e.NativeHeaderDesignOptionId is int optionId && optionId != -1)
            {
                options ??= DesignOptions.Of(info.Elements);
                if (options.SetOf(optionId) is int set && options.NameOf(set) is { } setName && options.NameOf(optionId) is { } optionName
                    && !e.ReadParameters.Any(parameter => parameter.Id == -1013200))
                    e.Parameters.Add(DesignOptionName(setName + " : " + optionName));
                continue;
            }
            if (e.TryApplyArchivedMainModelDesignOptionName()) continue;
            Parameter? option = null;
            bool hasName = false;
            foreach (var parameter in e.ReadParameters)
            {
                if (parameter.Id == -1013200)
                {
                    hasName = true;
                    break;
                }
                if (parameter.Id == -1013201) option ??= parameter;
            }
            if (!hasName && option?.Value is int id && id is -1 or -4)
                e.Parameters.Add(MainModelDesignOptionName());
        }
    }

    internal static Parameter MainModelDesignOptionName() => DesignOptionName("Main Model");

    private static Parameter DesignOptionName(string name) =>
        BipHelpers.MakeBipParam(-1013200, "DESIGN_OPTION_PARAM", StorageType.String, name);

    /// <summary>
    /// Storage type of a file-defined parameter from its data spec (None when the file has no
    /// spec).
    /// </summary>
    internal static StorageType FamilyParamStorageFromSpec(ParsingState state, int pid)
    {
        // A file with its own schema stores the kind of every parameter it defines. The scan behind ForgeParamSpecs pairs a spec string
        // with the wrong definition there (a Yes/No parameter gets a length spec), so the stored kind goes first.
        if (state.ReadsOwnLayout && StoredDefinitionStorage(state, pid) is var stored && stored != StorageType.None) return stored;
        if (!state.ForgeParamDefs.TryGetValue((uint)pid, out var def)
            || !state.ForgeParamSpecs.TryGetValue(def.ForgeId, out var spec))
        {
            // No spec: the kind of the parameter element's own ParamDef object
            // (ParamElem.m_pParamDef).
            return state.NativeParams.FamilyParameterStorage((uint)pid);
        }
        return StorageFromSpec(spec);
    }

    /// <summary>The storage kind a file with its own schema stores for a parameter it defines: the spec the definition object holds, else
    /// the kind of its ParamDef class (text, URL, number, element id; a number needs the measurable spec). None when it stores neither.</summary>
    private static StorageType StoredDefinitionStorage(ParsingState state, int pid)
    {
        if (!state.NativeParams.TryGetValue((uint)pid, out var definition)
            || !definition.Fields.TryGetValue("2870:m_pParamDef.class", out int definitionClass)) return StorageType.None;
        if (definition.StringFields.TryGetValue(definitionClass.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":m_specTypeId", out var ownSpec)
            && ownSpec.Length > 0)
            return StorageFromSpec(ownSpec);
        bool measured = definition.StringFields.TryGetValue(TfClassNames.Key("ParamDefValue", "m_specTypeId"), out string? measuredSpec)
            && measuredSpec.Length > 0
            || UserParameterCatalog.NumbersByUnitType(state);
        return UserParameterDefinition.StorageOf(definitionClass, measured);
    }

    private static StorageType StorageFromSpec(string spec)
    {
        if (spec.Contains("bool") || spec.Contains("int")) return StorageType.Integer;
        if (spec.Contains("material") || spec.Contains("reference") || spec.Contains("category")) return StorageType.ElementId;
        if (spec.StartsWith("autodesk.spec.aec") || spec.Contains("number") || spec.Contains("length")
            || spec.Contains("area") || spec.Contains("volume") || spec.Contains("currency")) return StorageType.Double;
        return StorageType.String;
    }

    /// <summary>Z of each end of the FamInstCurveDriver drive line: origin + dirVec * endParam. Null for an end with no position.</summary>
    internal static (double? StartZ, double? EndZ) CurveDriverEndZ(Dictionary<string, double>? fields)
    {
        if (fields == null || !fields.TryGetValue("87:m_pCrv.origin@2", out double originZ)
            || !fields.TryGetValue("87:m_pCrv.dirVec@2", out double directionZ)
            // An unset value (1e30 in Revit) is checked before projection: a zero direction would hide an unset parameter.
            || !Parameter.IsSetDouble(originZ) || !Parameter.IsSetDouble(directionZ))
            return default;
        return (fields.TryGetValue("87:m_pCrv.endParams@0", out double start) ? At(start) : null,
            fields.TryGetValue("87:m_pCrv.endParams@1", out double end) ? At(end) : null);

        double? At(double parameter) => Parameter.IsSetDouble(parameter)
            && originZ + directionZ * parameter is var z && Parameter.IsSetDouble(z) ? z : null;
    }

    // An archived null includes a missing or malformed first LEVEL_ELEV. Later duplicates never replace it.
    private static double? FirstLevelElevation(Element level) =>
        level.ArchivedParameterNameFacts is { } facts ? facts.FirstElevation
            : level.ReadParameters.FirstOrDefault(p => p.Id == -1007102)?.Value as double?;

    /// <summary>
    /// Curve-driven family instances (FamInstCurveDriver: beams, braces): Reference Level
    /// (INSTANCE_REFERENCE_LEVEL_PARAM) is the driver's stored m_refLevelId, else the Level the
    /// instance's sketch plane lies on (SketchPlane OnDatumPlaneRef.m_datumPlaneId).
    /// </summary>
    internal static void ApplyCurveDriverLevelParams(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in info.Elements)
        {
            if (e.CurveDriverRefLevelId is not int stored) continue;
            int level = stored > 0 ? stored : -1;
            if (level <= 0 && e.AssocSketchPlaneId is int plane && plane > 0
                && byId.TryGetValue(plane, out var sketchPlane) && sketchPlane.SketchPlaneDatumId is int datum
                && byId.TryGetValue(datum, out var datumElement) && datumElement.IsNativeLevel)
                level = datum;
            var reference = e.ParameterByIdForEdit(-1001383);
            if (level <= 0)
            {
                if (reference is { Value: int unknown } && unknown <= 0) e.Parameters.Remove(reference);
                continue;
            }
            if (reference != null) { reference.Value = level; reference.StorageType = StorageType.ElementId; }
            else e.Parameters.Add(BipHelpers.MakeBipParam(-1001383, "INSTANCE_REFERENCE_LEVEL_PARAM", StorageType.ElementId, level));
            if (!byId.TryGetValue(level, out var levelElement) || FirstLevelElevation(levelElement) is not double elevation)
                continue;
            SetDouble(e, -1001653, "STRUCTURAL_REFERENCE_LEVEL_ELEVATION", elevation);
            var (startZ, endZ) = e.CurveDriverEndZ;
            if (startZ is { } start) SetDouble(e, -1001571, "STRUCTURAL_BEAM_END0_ELEVATION", start - elevation);
            if (endZ is { } end) SetDouble(e, -1001572, "STRUCTURAL_BEAM_END1_ELEVATION", end - elevation);
        }

        static void SetDouble(Element e, int id, string name, double value)
        {
            var existing = e.ParameterByIdForEdit(id);
            if (existing != null) { existing.Value = value; existing.StorageType = StorageType.Double; }
            else e.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.Double, value));
        }
    }

    // A rule of the reader over a value the file can store: a scene read keeps the stored one. The exports take the value of the rule,
    // and the parameter then says that it no longer holds the stored one.
    private static bool ReplaceValue(Parameter parameter, object value, bool sceneOnly)
    {
        if (parameter.FromNativeFields || parameter.EqualsNativeFields)
        {
            if (sceneOnly) return false;
            parameter.ReplacesNativeFields = true;
        }
        parameter.Value = value;
        return true;
    }

    /// <summary>
    /// Resolves the host, origin offsets and level elevation before archiving the instance parameters.
    /// </summary>
    internal static void ApplyInstancePlacementParameters(RevitFileInfo info, IReadOnlyDictionary<uint, ushort>? classByElement,
        IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null, bool sceneOnly = false)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            ApplyHostId(e);
            ApplyOffsets(e);
        }

        void ApplyHostId(Element e)
        {
            if (e.SerializedHostId is not int host || host <= 0) return;
            int? value = null;
            if (e.IsCurtainMemberInstance) value = host;
            else if (byId.TryGetValue(host, out var hostElement)
                && hostElement.Category is "OST_StructuralFramingSystem" or "OST_StructuralTruss")
                value = host; // members of a beam system or truss report the system that owns them
            else if (e.NativeMasterSymbolId is int symbol && byId.TryGetValue(symbol, out var symbolElement)
                && symbolElement.SymbolFamilyId is int family && byId.TryGetValue(family, out var familyElement)
                && familyElement.FamilyIsHostBased is bool hostBased)
            {
                bool workPlane = classByElement != null && classByElement.TryGetValue((uint)host, out var hostClass) && hostClass == 3607;
                value = hostBased && !workPlane ? host : -1;
            }
            if (value is not int hostId) return;
            if (archiveParameters != null && e.ReadParameters is Element.IArchivedParameters archived
                && archived.HasGeometryParameter(-1002108) == false)
            {
                archived.AppendDefaults([BipHelpers.MakeBipParam(-1002108, "HOST_ID_PARAM", StorageType.ElementId, hostId)]);
                return;
            }
            var existing = e.Parameters.FirstOrDefault(p => p.Id == -1002108);
            if (existing != null) { existing.Value = hostId; existing.StorageType = StorageType.ElementId; }
            else e.Parameters.Add(BipHelpers.MakeBipParam(-1002108, "HOST_ID_PARAM", StorageType.ElementId, hostId));
        }

        void ApplyOffsets(Element e)
        {
            if (e.NativeMasterSymbolId == null) return;
            var originZ = e.InstanceOriginZ;
            if (originZ is double z && e.CategoryId == -2001300) // OST_StructuralFoundation
            {
                e.Parameters.RemoveAll(p => p.Id is -1001364 or -1001360);
                var height = e.ParameterByIdForEdit(-1001951);
                if (height == null) e.Parameters.Add(BipHelpers.MakeBipParam(-1001951, "FLOOR_HEIGHTABOVELEVEL_PARAM", StorageType.Double, z));
                else if (ReplaceValue(height, z, sceneOnly)) height.StorageType = StorageType.Double;
                return;
            }
            var origin = e.Transform?.Origin;
            if (originZ == null && origin is not { Length: 3 }) return;
            // A stored instance can only need an edit for its own offset or an unhosted elevation.
            if (archiveParameters != null && e.ReadParameters is Element.IArchivedParameters archived
                && (originZ == null || archived.HasGeometryParameter(-1001364) == false)
                && (origin is not { Length: 3 } || archived.HasGeometryParameter(-1001360) == false
                    || archived.HasGeometryParameter(-1002108) == false)) return;

            // Read the first occurrence of each field together. Copy an archived list only for an edit.
            int offsetIndex = -1, elevationIndex = -1, index = 0;
            Parameter? host = null, level = null;
            foreach (var parameter in e.ReadParameters)
            {
                switch (parameter.Id)
                {
                    case -1001364 when offsetIndex < 0: offsetIndex = index; break;
                    case -1001360 when elevationIndex < 0: elevationIndex = index; break;
                    case -1002108: host ??= parameter; break;
                    case -1001352: level ??= parameter; break;
                }
                index++;
            }
            if (offsetIndex >= 0 && originZ is double offsetZ)
            {
                var offset = e.Parameters[offsetIndex];
                if (ReplaceValue(offset, offsetZ, sceneOnly)) offset.StorageType = StorageType.Double;
            }
            if (elevationIndex < 0 || origin is not { Length: 3 } || host?.Value is not -1
                || level?.Value is not int levelId || levelId <= 0
                || !byId.TryGetValue(levelId, out var levelElement) || FirstLevelElevation(levelElement) is not double levelElevation)
                return;
            var elevationParam = e.Parameters[elevationIndex];
            if (ReplaceValue(elevationParam, origin[2] - levelElevation, sceneOnly)) elevationParam.StorageType = StorageType.Double;
        }
    }

    /// <summary>
    /// Columns (structural OST_StructuralColumns -2001330 and architectural OST_Columns -2000100)
    /// from their stored FamilyLevelRef pair (base, top) and m_bVertical: Base
    /// Offset (SCHEDULE_BASE_LEVEL_OFFSET_PARAM and FAMILY_BASE_LEVEL_OFFSET_PARAM) is the base
    /// offset.
    /// </summary>
    internal static void ApplyStructuralColumnParams(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            if (e.CategoryId is not (-2001330 or -2000100) || e.NativeMasterSymbolId == null || e.FamilyLevelRefs is not { } refs) continue;
            SetParam(e, -1002065, "SCHEDULE_BASE_LEVEL_OFFSET_PARAM", StorageType.Double, refs.BaseOffset);
            SetParam(e, -1001357, "FAMILY_BASE_LEVEL_OFFSET_PARAM", StorageType.Double, refs.BaseOffset);
            if (e.InstanceIsVertical != true) continue;
            if (e.CategoryId == -2001330)
                SetParam(e, -1150171, "SLANTED_COLUMN_TYPE_PARAM", StorageType.Integer, 0);
            if (LevelElevation(refs.BaseLevel) is double baseElevation && LevelElevation(refs.TopLevel) is double topElevation)
                SetParam(e, -1001375, "INSTANCE_LENGTH_PARAM", StorageType.Double,
                    topElevation + refs.TopOffset - (baseElevation + refs.BaseOffset));
        }

        double? LevelElevation(int id) =>
            byId.TryGetValue(id, out var level) ? FirstLevelElevation(level) : null;
    }

    internal static void ApplyFramingSymbolLength(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in info.Elements)
        {
            if (e.CategoryId != -2001320 || e.NativeMasterSymbolId == null || e.InstanceSymbolId is not int symbolId
                || !byId.TryGetValue(symbolId, out var symbol) || symbol.SymbolFramingLength is not double length) continue;
            SetParam(e, -1001375, "INSTANCE_LENGTH_PARAM", StorageType.Double, length);
            archiveParameters?.Invoke(e);
        }
    }

    internal static void ApplyHeadHeight(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null,
        bool sceneOnly = false)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in info.Elements)
        {
            if (e.CategoryId is not (-2000014 or -2000023) || e.NativeMasterSymbolId is not int typeId) continue;
            var sillParameter = e.ParameterById(-1001361);
            if (sillParameter?.Value is not double sill) continue;
            bool usableSill = !e.SillLevelUnknown && Usable(sillParameter);
            if (sceneOnly && !usableSill) continue;

            var height = Height(e);
            if ((sceneOnly ? !Usable(height) : height?.Value == null) && byId.TryGetValue(typeId, out var type))
                height = Height(type);
            bool exact = usableSill && Usable(height);
            if (height?.Value is double h && (exact || !sceneOnly))
            {
                var head = e.ParameterByIdForEdit(-1001362);
                if (head == null)
                {
                    head = BipHelpers.MakeBipParam(-1001362, "INSTANCE_HEAD_HEIGHT_PARAM", StorageType.Double, sill + h);
                    e.Parameters.Add(head);
                }
                else if (!ReplaceValue(head, sill + h, sceneOnly))
                {
                    archiveParameters?.Invoke(e);
                    continue;
                }
                head.StorageType = StorageType.Double;
                // A combined export keeps the legacy sum without presenting it as exact in the scene.
                if (!exact) head.ReplacesNativeFields = true;
                archiveParameters?.Invoke(e);
            }
        }

        static Parameter? Height(Element element) => element.BoundingBoxDimensionParamIds?.Contains(-1001300) == true
            ? null : element.ParameterById(-1001300);
        static bool Usable(Parameter? parameter) => parameter is { HasRevitValue: true, ReplacesNativeFields: false };
    }

    /// <summary>
    /// "Host" text (INSTANCE_FREE_HOST_PARAM) of free-hosted instances, in the file's saved locale:
    /// "&lt;Level family&gt;: &lt;level name&gt;" without a stored host, "Surface"/"Subregion" on a
    /// topography surface/subregion.
    /// </summary>
    internal static void ApplyHostLabels(RevitFileInfo info, Lookup.RevitSystemFamilyNames? names,
        IReadOnlyDictionary<uint, ushort>? classByElement, IReadOnlyDictionary<int, Element>? byId = null,
        Action<Element>? archiveParameters = null, bool useStoredLevelHosts = false)
    {
        if (names == null) return;
        foreach (var group in info.Elements)
        {
            if (group.CategoryId == -2000095) group.SerializedGroupFamilyLabel = names.Get(Lookup.RevitUiText.ModelGroup);
            else if (group.IsNativeLevel) group.SerializedUiFamilyLabel = names.Get(Lookup.RevitUiText.LevelFamily);
            else if (group.CategoryId == -2001340) group.SerializedUiFamilyLabel = names.Get(Lookup.RevitUiText.TopographySurface);
        }
        byId ??= IndexElements(info.Elements);
        var levelLabels = new Dictionary<Element, string?>(ReferenceEqualityComparer.Instance);
        var hostLabels = new Dictionary<Element, string?>(ReferenceEqualityComparer.Instance);
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            Parameter host;
            if (e.HasFreeHostParameter)
                host = e.Parameters.First(p => p.Id == -1001363);
            else
            {
                if (e.CategoryId is -2001330 or -2001320 or -2000100 || e.NativeMasterSymbolId == null)
                    continue;
                // A schedule-only level can differ from the associated level of an unhosted instance.
                if (useStoredLevelHosts && e.SerializedHostId == -1 && e.ScheduleLevelFromStoredFields)
                {
                    int? associatedLevel = null, familyLevel = null;
                    foreach (var parameter in e.ReadParameters)
                    {
                        if (parameter.Id == -1001952) associatedLevel ??= parameter.Value as int?;
                        else if (parameter.Id == -1001352) familyLevel ??= parameter.Value as int?;
                        if (associatedLevel.HasValue && familyLevel.HasValue) break;
                    }
                    if (familyLevel is int storedLevel && associatedLevel == storedLevel && LevelLabel(storedLevel) is string storedLabel)
                        SetParam(e, -1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, storedLabel);
                    continue;
                }
                if (e.SerializedHostId is not > 0 || e.ReadParameters.FirstOrDefault(p => p.Id == -1002108)?.Value is not -1)
                    continue;
                host = BipHelpers.MakeBipParam(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, "");
                e.Parameters.Add(host);
            }
            if (e.CategoryId is -2001330 or -2001320 or -2000100) { e.Parameters.Remove(host); continue; }
            string? label = null;
            if (e.SerializedHostId is int hostId && hostId > 0)
            {
                // A site surface hosted on another surface (SiteSurface.m_hostId) is a subregion.
                if (byId.TryGetValue(hostId, out var hostElement) && hostElement.CategoryId == -2001340 // OST_Topography
                    && classByElement != null && classByElement.TryGetValue((uint)hostId, out var hostClass) && hostClass == 3595)
                    label = names.Get(hostElement.SerializedHostId is > 0
                        ? Lookup.RevitUiText.Subregion : Lookup.RevitUiText.TopographySurface);
                else if (byId.TryGetValue(hostId, out hostElement) && hostElement.CategoryId == -2005301) // OST_BoundaryConditions
                    label = names.Get(Lookup.RevitUiText.BoundaryConditions);
                else if (e.ReadParameters.FirstOrDefault(p => p.Id == -1002108)?.Value is -1 && hostElement != null)
                {
                    // On a work plane the host is the element whose face the plane lies on (GeomRef
                    // of the plane reference); a plane on a level or a reference plane has none.
                    if (classByElement != null && classByElement.TryGetValue((uint)hostId, out var planeClass) && planeClass == 3607)
                        hostElement = hostElement.SketchPlaneDatumId is int faceOwner && byId.TryGetValue(faceOwner, out var owner)
                            && !owner.IsNativeLevel && owner.CategoryId != ReferencePlaneCategoryId && owner.CategoryId != GridsCategoryId
                            ? owner : null;
                    // Panels of one type can have different names.
                    if (hostElement != null && !hostLabels.TryGetValue(hostElement, out label))
                    {
                        label = FamilyAndTypeLabel(hostElement, byId);
                        hostLabels.Add(hostElement, label);
                    }
                }
            }
            else if (e.NativeMasterSymbolId != null && e.ReadParameters.FirstOrDefault(p => p.Id == -1001352)?.Value is int levelId)
                label = LevelLabel(levelId);
            if (label != null) { host.Value = label; host.StorageType = StorageType.String; }
            else e.Parameters.Remove(host);
        }

        string? LevelLabel(int levelId) =>
            levelId > 0 && byId.TryGetValue(levelId, out var level) && level.IsNativeLevel
                ? ReadLevelLabel(level, names, levelLabels) : null;
    }

    // Neither label pass changes LEVEL_NAME. Interleaved instance reads would otherwise
    // evict the same level's parameter list from the archive on every lookup.
    private static string? ReadLevelLabel(Element level, Lookup.RevitSystemFamilyNames names, Dictionary<Element, string?> labels)
    {
        if (labels.TryGetValue(level, out var label)) return label;
        label = level.ReadParameters.FirstOrDefault(p => p.Id == -1007101)?.Value is string { Length: > 0 } levelName
            && names.Get(Lookup.RevitUiText.LevelFamily) is string levelFamily ? levelFamily + " : " + levelName : null;
        labels.Add(level, label);
        return label;
    }

    /// <summary>
    /// "Work Plane" text (SKETCH_PLANE_PARAM) of an instance placed on a datum: its sketch plane
    /// lies on a level, or the reference plane is its stored host.
    /// </summary>
    internal static void ApplyWorkPlaneLabels(RevitFileInfo info, Lookup.RevitSystemFamilyNames? names,
        IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        if (names == null) return;
        byId ??= IndexElements(info.Elements);
        var levelLabels = new Dictionary<Element, string?>(ReferenceEqualityComparer.Instance);
        string? DatumLabel(Element datum)
        {
            if (datum.IsNativeLevel) return ReadLevelLabel(datum, names, levelLabels);
            return datum.CategoryId == ReferencePlaneCategoryId && !string.IsNullOrEmpty(datum.Name)
                && names.Get(Lookup.RevitUiText.ReferencePlane) is string planeFamily ? planeFamily + " : " + datum.Name : null;
        }
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            string? label = null;
            if (e.AssocSketchPlaneId is > 0 && byId.TryGetValue(e.AssocSketchPlaneId.Value, out var sketchPlane)
                && sketchPlane.SketchPlaneDatumId is int datum && byId.TryGetValue(datum, out var datumElement))
                label = DatumLabel(datumElement);
            else if (e.NativeMasterSymbolId != null && e.SerializedHostId is > 0 && byId.TryGetValue(e.SerializedHostId.Value, out var host))
            {
                // Placed on a reference plane, or on a level plane (Revit makes a hidden sketch
                // plane on the level as the work plane).
                if (host.CategoryId == ReferencePlaneCategoryId) label = DatumLabel(host);
                else if (host.SketchPlaneDatumId is int hostDatum && byId.TryGetValue(hostDatum, out var hostDatumElement))
                    label = DatumLabel(hostDatumElement);
            }
            if (label != null) SetParam(e, -1001380, "SKETCH_PLANE_PARAM", StorageType.String, label);
        }
    }

    private const int ReferencePlaneCategoryId = -2000530; // OST_CLines

    /// <summary>
    /// "&lt;family&gt;: &lt;type&gt;" of an element as the Host text shows it: the system family
    /// name Revit supplies for the type's root class, else the family of the type; null when the
    /// type or a name is unknown.
    /// </summary>
    private static string? FamilyAndTypeLabel(Element element, IReadOnlyDictionary<int, Element> byId)
    {
        if (element.TypeId <= 0 || !byId.TryGetValue(element.TypeId, out var type)) return null;
        static string? NonEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;
        // The name of an electrical panel is its Panel Name (RBS_ELEC_PANEL_NAME, the element name
        // of electrical equipment), not the name of its type; the name of any other element is not
        // read here (the stored element name is not reliable for floors).
        string? panelName = NonEmpty(element.ReadParameters.FirstOrDefault(p => p.Id == -1140078)?.Value as string);
        string? ownName = NonEmpty(type.ReadParameters.FirstOrDefault(p => p.Id == -1002001)?.Value as string) ?? NonEmpty(type.Name);
        if (panelName == null && element.CategoryId == -2001040 && NonEmpty(element.Name) is { } instanceName && instanceName != ownName)
            panelName = instanceName;
        // Electrical equipment is named by its panel name; where the file gives none that is known
        // here, the type name would be wrong.
        if (panelName == null && element.CategoryId == -2001040) return null;
        string? typeName = panelName ?? ownName;
        string? family = NonEmpty(type.ValidatedSystemFamilyName)
            ?? NonEmpty(type.ReadParameters.FirstOrDefault(p => p.Id == -1002002)?.Value as string)
            ?? NonEmpty(type.FamilyName) ?? NonEmpty(element.FamilyName)
            // A read without the name tables still knows the family a symbol stores (FamilySymbol.m_familyId).
            ?? (type.SymbolFamilyId is int familyId && byId.TryGetValue(familyId, out var owner)
                && owner.NativeRootClassName == "Family" ? NonEmpty(owner.Name) : null);
        return typeName == null || family == null ? null : family + " : " + typeName;
    }

    /// <summary>
    /// The base equipment of an electrical circuit. The circuit's own connector manager lists its connectors, each with a
    /// number (m_nIndex) and references; the connector that holds the reference of connection type 4 with an index of 50000
    /// or more to an element other than the circuit is the one of the panel. The base equipment is the first reference
    /// to another element of the connector that sits at array position equal to that number. The number equals the
    /// position unless a connector was removed; then the first reference of the connector at that position names a load, not the panel.
    /// The rule was measured on the circuits of seven files of Revit 2021 to 2025 (see the changelog). Null when there is no panel
    /// connector, no connector at that position or no other element in it.
    /// </summary>
    private static int? CircuitBaseEquipmentId(int circuitId, TfBlockDeserializer.NativeParams np)
    {
        for (int k = 0; np.Fields.ContainsKey($"771#{k}:m_nIndex"); k++)
            for (int i = 0, count = np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs#"); i < count; i++)
                if (np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:type") == 4
                    && np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:index") >= 50000
                    && np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:id") is var panelId && panelId > 0 && panelId != circuitId)
                {
                    int position = np.Fields[$"771#{k}:m_nIndex"];
                    for (int j = 0, refs = np.Fields.GetValueOrDefault($"771#{position}:m_arrRefs#"); j < refs; j++)
                        if (np.Fields.GetValueOrDefault($"771#{position}:m_arrRefs@{j}:id") is var id && id > 0 && id != circuitId)
                            return id;
                    return null;
                }
        return null;
    }

    // Many pipes and fittings refer to the same systems, types and segments.
    // Keep only the fields used in this pass. Resident records remain live.
    private sealed class MepParameterLookup(NativeParameterStore store)
    {
        private readonly Dictionary<int, (string Name, int TypeId)?>? systems = store.UsesScratch ? [] : null;
        private readonly Dictionary<int, (string Abbreviation, int? BasicType)>? types = store.UsesScratch ? [] : null;
        private readonly Dictionary<int, Segment>? segments = store.UsesScratch ? [] : null;

        internal (string Name, int TypeId)? System(int id)
        {
            if (systems != null && systems.TryGetValue(id, out var cached)) return cached;
            if (!store.TryGetValue((uint)id, out var system)) return null;
            (string Name, int TypeId)? result = system.StringFields.TryGetValue("3170:m_strName", out var name)
                && system.Fields.TryGetValue("3170:m_typeId", out int typeId) ? (name, typeId) : null;
            systems?.Add(id, result);
            return result;
        }

        internal (string Abbreviation, int? BasicType) SystemType(int id)
        {
            if (types != null && types.TryGetValue(id, out var cached)) return cached;
            if (!store.TryGetValue((uint)id, out var type)) return ("", null);
            (string Abbreviation, int? BasicType) result = (type.StringFields.GetValueOrDefault("3190:m_abbreviation") ?? "",
                type.Fields.TryGetValue("3190:m_basicSystemType", out int basic) ? basic : null);
            types?.Add(id, result);
            return result;
        }

        internal readonly record struct Segment(int? Material, int? Schedule, double? Roughness,
            bool HasDescription, string? Description);

        internal Segment PipeSegment(int id)
        {
            if (segments != null && segments.TryGetValue(id, out var cached)) return cached;
            if (!store.TryGetValue((uint)id, out var segment)) return default;
            var result = new Segment(
                segment.Fields.TryGetValue("2968:m_materialId", out int material) ? material : null,
                segment.Fields.TryGetValue("2967:m_scheduleTypeId", out int schedule) ? schedule : null,
                segment.DoubleFields.TryGetValue("2968:m_roughness", out double roughness) ? roughness : null,
                segment.StringFields.TryGetValue("2968:m_description", out var description), description);
            segments?.Add(id, result);
            return result;
        }
    }

    /// <summary>MEP system membership of ducts (3148) and pipes (3210).</summary>
    internal static void ApplyMepSystemParams(RevitFileInfo info, ParsingState state, Lookup.RevitSystemFamilyNames? names)
    {
        var lookup = new MepParameterLookup(state.NativeParams);
        bool tracePorts = Environment.GetEnvironmentVariable("RVTIO_PORT_DBG") != null;
        foreach (var e in ElementsWithParameterEdits(info.Elements, state.ArchiveSceneParameters))
        {
            ushort curveClass = state.ElemClassIdx.GetValueOrDefault((uint)e.Id);
            var required = curveClass switch
            {
                // Reprocessing an instance with saved connectors must still clear stale results.
                1794 when !tracePorts && e.SerializedMepConnectors == null => NativeParameterStore.Features.FamilyMep,
                1794 or 3148 or 3210 => NativeParameterStore.Features.None,
                _ => NativeParameterStore.Features.MepSystem,
            };
            if (!state.NativeParams.TryGetValueHaving((uint)e.Id, required, out var np)) continue;
            if (np.Fields.TryGetValue("3190:m_basicSystemType", out int basicType))
            {
                if (Lookup.RevitSystemFamilyNames.SystemClassification(basicType) is { } kind && names?.Get(kind) is string text)
                    SetParam(e, -1140325, "RBS_SYSTEM_CLASSIFICATION_PARAM", StorageType.String, text);
                continue;
            }
            if (np.Fields.TryGetValue("4215:m_bDefault", out int zoneDefault))
            {
                e.SerializedZoneIsDefault = zoneDefault != 0;
                continue;
            }
            if (np.Fields.TryGetValue("3471:m_zoneElementId", out int spaceZone) && spaceZone > 0)
                e.SerializedSpaceZoneId = spaceZone;
            if (np.CapturedStringFields?.TryGetValue("3170:m_strName", out string? ownName) == true)
            {
                SetParam(e, -1140324, "RBS_SYSTEM_NAME_PARAM", StorageType.String, ownName);
                e.SerializedMepSystem = (ownName, np.Fields.GetValueOrDefault("3170:m_typeId"));
                if (e.CategoryId == -2008037 || e.RootClassName == "RbsElectricalSystem") e.SerializedCircuitBaseEquipmentId = CircuitBaseEquipmentId(e.Id, np);
                continue;
            }
            if (curveClass == 1794)
            {
                ApplyFamilyInstanceConnectors(e, np);
                ApplyFamilyInstanceSystemParams(e, np, lookup, names);
                continue;
            }
            if (curveClass is not (3148 or 3210)) continue;
            if (curveClass == 3148)
            {
                // Duct taps keep their own results; the API reports the largest pressure drop of
                // them (and its loss coefficient), the stored duct values when there is no tap.
                var taps = new List<(double PressureDrop, double Coefficient)>();
                for (int k = 0; np.DoubleFields.TryGetValue($"3950#{k}:m_pressureDrop", out double tapDrop); k++)
                    taps.Add((tapDrop, np.DoubleFields.GetValueOrDefault($"3950#{k}:m_coefficient")));
                if (taps.Count > 0)
                {
                    var largest = taps.MaxBy(tap => tap.PressureDrop);
                    SetParam(e, -1114108, "RBS_PRESSURE_DROP", StorageType.Double, largest.PressureDrop);
                    SetParam(e, -1114124, "RBS_LOSS_COEFFICIENT", StorageType.Double, largest.Coefficient);
                }
                else if (np.DoubleFields.TryGetValue("1219:m_dPressureDrop", out double storedDrop)
                    && np.DoubleFields.TryGetValue("1219:m_dLossCoefficient", out double storedCoefficient))
                {
                    SetParam(e, -1114108, "RBS_PRESSURE_DROP", StorageType.Double, storedDrop);
                    SetParam(e, -1114124, "RBS_LOSS_COEFFICIENT", StorageType.Double, storedCoefficient);
                }
            }
            else if (np.Fields.TryGetValue("602:m_idSegment", out int segmentId) && segmentId > 0)
            {
                var segment = lookup.PipeSegment(segmentId);
                if (segment.Material is int material)
                    SetParam(e, -1140202, "RBS_PIPE_MATERIAL_PARAM", StorageType.ElementId, material);
                if (segment.Schedule is int schedule)
                    SetParam(e, -1140200, "RBS_PIPE_CLASS_PARAM", StorageType.ElementId, schedule);
                if (segment.Roughness is double roughness)
                    SetParam(e, -1140204, "RBS_PIPE_ROUGHNESS_PARAM", StorageType.Double, roughness);
                if (segment.HasDescription)
                    SetParam(e, -1140279, "RBS_SEGMENT_DESCRIPTION_PARAM", StorageType.String, segment.Description!);
            }
            var connectors = new List<(int System, int Section, int Direction)>();
            for (int k = 0; np.Fields.TryGetValue($"3556#{k}:m_idSystem", out int connectorSystem); k++)
                connectors.Add((connectorSystem, np.Fields.GetValueOrDefault($"3556#{k}:m_nSection"),
                    np.Fields.GetValueOrDefault($"3556#{k}:m_eDirection")));
            if (connectors.Count == 0) continue;
            int typeParam = curveClass == 3148 ? -1140333 : -1140334;
            string typeParamName = curveClass == 3148 ? "RBS_DUCT_SYSTEM_TYPE_PARAM" : "RBS_PIPING_SYSTEM_TYPE_PARAM";
            int systemId = connectors[0].System;
            if (systemId > 0 && lookup.System(systemId) is { } system)
            {
                SetParam(e, -1140324, "RBS_SYSTEM_NAME_PARAM", StorageType.String, system.Name);
                SetParam(e, typeParam, typeParamName, StorageType.ElementId, system.TypeId);
                var type = lookup.SystemType(system.TypeId);
                if (type.BasicType is int systemBasic
                    && Lookup.RevitSystemFamilyNames.SystemClassification(systemBasic) is { } classification
                    && names?.Get(classification) is string classificationText)
                    SetParam(e, -1140325, "RBS_SYSTEM_CLASSIFICATION_PARAM", StorageType.String, classificationText);
                SetParam(e, -1150468, "RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM", StorageType.String, type.Abbreviation);
                int section;
                if (curveClass == 3148)
                {
                    var ends = connectors.Take(2).ToList();
                    section = ends.Count(c => c.Direction == 1) == 1 ? ends.First(c => c.Direction == 1).Section : ends[0].Section;
                }
                else section = connectors[0].Section;
                if (curveClass == 3148 || section > 0)
                    SetParam(e, -1114125, "RBS_SECTION", StorageType.Integer, section);
            }
            else
            {
                e.Parameters.RemoveAll(p => p.Id == -1140324);
                SetParam(e, typeParam, typeParamName, StorageType.ElementId, -1);
                SetParam(e, -1150468, "RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM", StorageType.String, "");
                if (names?.Get(Lookup.RevitUiText.SystemUndefined) is string undefined)
                    SetParam(e, -1140325, "RBS_SYSTEM_CLASSIFICATION_PARAM", StorageType.String, undefined);
                if (curveClass == 3148)
                    SetParam(e, -1114125, "RBS_SECTION", StorageType.Integer,
                        connectors.Count == 2 ? connectors[0].Section : 0);
            }
        }
    }

    /// <summary>
    /// The connectors of every element with a connector manager and the elements they are connected
    /// to.
    /// </summary>
    internal static void ApplyConnectorGraph(RevitFileInfo info, ParsingState state)
    {
        foreach (var e in info.Elements)
        {
            e.SerializedConnectorGraph = null;
            e.SerializedConnectorSystems = null;
            e.SerializedConnectorModes = null;
            e.SerializedCurveSystemTypeId = null;
            if (!state.NativeParams.TryGetValueHaving((uint)e.Id, NativeParameterStore.Features.ConnectorGraph, out var np)) continue;
            if (np.Fields.TryGetValue("1219:m_idSystemType", out int storedSystemType))
                e.SerializedCurveSystemTypeId = storedSystemType;
            if (!np.Fields.ContainsKey("771#0:m_nIndex")) continue;
            var connectors = new List<(int Index, int Direction, IReadOnlyList<(int Id, int Index, int Type)> Refs)>();
            // The system of a connector sits in the same calculation as its direction: the segment
            // calculation of a curve, the hvac or piping one of a family instance (not read when
            // the calculations of the domains are mixed).
            string? calculation = np.Fields.ContainsKey("3556#0:m_idSystem") ? "3556"
                : e.SerializedMepConnectors == null ? null
                : np.Fields.ContainsKey("2381#0:m_idSystem") ? "2381"
                : np.Fields.ContainsKey("2382#0:m_idSystem") ? "2382" : null;
            var systems = new List<int>();
            var modes = new List<int>();
            // Instances that mix the electrical domain with piping or hvac keep one calculation per
            // connector in connector order across the classes ("calc#n").
            int connectorCount = 0;
            while (np.Fields.ContainsKey($"771#{connectorCount}:m_nIndex")) connectorCount++;
            bool mixedCalculations = calculation == null && e.SerializedMepConnectors == null && connectorCount > 0
                && np.Fields.ContainsKey($"calc#{connectorCount - 1}:class") && !np.Fields.ContainsKey($"calc#{connectorCount}:class");
            for (int k = 0; np.Fields.TryGetValue($"771#{k}:m_nIndex", out int index); k++)
            {
                // A walk that knows the objects each connector queued names the calculation of that connector itself.
                if (np.Fields.TryGetValue($"771#{k}:m_mode", out int mode))
                {
                    modes.Add(mode);
                    string? ownKey = np.Fields.TryGetValue($"771#{k}:calcClass", out int calcClass)
                        ? $"{calcClass.ToString(System.Globalization.CultureInfo.InvariantCulture)}#{np.Fields.GetValueOrDefault($"771#{k}:calcOccurrence").ToString(System.Globalization.CultureInfo.InvariantCulture)}:"
                        : null;
                    systems.Add(ownKey == null ? 0 : np.Fields.GetValueOrDefault(ownKey + "m_idSystem"));
                    int ownCount = np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs#");
                    var ownRefs = new List<(int Id, int Index, int Type)>(ownCount);
                    for (int i = 0; i < ownCount; i++)
                        ownRefs.Add((np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:id"),
                            np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:index"),
                            np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:type")));
                    connectors.Add((index, ownKey == null ? 0 : calcClass == 2380 ? -1 : np.Fields.GetValueOrDefault(ownKey + "m_eDirection"), ownRefs));
                    continue;
                }
                (string Class, string Occurrence)? ownCalculation = mixedCalculations
                    ? (np.Fields[$"calc#{k}:class"].ToString(System.Globalization.CultureInfo.InvariantCulture),
                        np.Fields[$"calc#{k}:occurrence"].ToString(System.Globalization.CultureInfo.InvariantCulture)) : null;
                systems.Add(ownCalculation is { } own ? np.Fields.GetValueOrDefault($"{own.Class}#{own.Occurrence}:m_idSystem")
                    : calculation == null ? 0 : np.Fields.GetValueOrDefault($"{calculation}#{k}:m_idSystem"));
                int count = np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs#");
                var refs = new List<(int Id, int Index, int Type)>(count);
                for (int i = 0; i < count; i++)
                    refs.Add((np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:id"),
                        np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:index"),
                        np.Fields.GetValueOrDefault($"771#{k}:m_arrRefs@{i}:type")));
                // A family instance keeps the direction in its hvac/piping connector calculation
                // (an electrical one is -1), a duct/pipe/tray curve in its segment calculation; a
                // connector without either is bidirectional.
                int direction = e.SerializedMepConnectors is { } mep && k < mep.Count && mep[k].Index == index
                    ? mep[k].Direction
                    : ownCalculation is { } mixed ? (mixed.Class == "2380" ? -1 : np.Fields.GetValueOrDefault($"{mixed.Class}#{mixed.Occurrence}:m_eDirection"))
                    : np.Fields.GetValueOrDefault($"3556#{k}:m_eDirection");
                connectors.Add((index, direction, refs));
            }
            e.SerializedConnectorGraph = connectors;
            e.SerializedConnectorSystems = systems;
            if (modes.Count == connectors.Count) e.SerializedConnectorModes = modes;
        }
    }

    /// <summary>
    /// System data of duct/pipe fittings, terminals, accessories, sprinklers and plumbing fixtures:
    /// the stored hvac (2381) or piping (2382) connector calculations in connector order give the
    /// system of each connector and its basic system type.
    /// </summary>
    private static void ApplyFamilyInstanceConnectors(Element e, TfBlockDeserializer.NativeParams np)
    {
        e.SerializedMepConnectors = null;
        if (Environment.GetEnvironmentVariable("RVTIO_PORT_DBG") is { } dbgIds && dbgIds.Split(',').Contains(e.Id.ToString()))
            DiagnosticSink.WriteLine($"portdbg {e.Id} " + string.Join(" ", np.Fields.Where(pair => pair.Key.StartsWith("771#") || pair.Key.StartsWith("2380#") || pair.Key.StartsWith("2381#") || pair.Key.StartsWith("2382#")).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value)));        string[] present = new[] { ("2381", "m_eDirection"), ("2382", "m_eDirection"), ("2380", "m_idDownstreamCircuit") }
            .Where(candidate => np.Fields.ContainsKey($"{candidate.Item1}#0:{candidate.Item2}")).Select(candidate => candidate.Item1).ToArray();
        if (present.Length != 1) return;
        string prefix = present[0];
        string probe = prefix == "2380" ? "m_idDownstreamCircuit" : "m_eDirection";
        var connectors = new List<(int Index, int Direction, int SystemType)>();
        for (int k = 0; np.Fields.TryGetValue($"{prefix}#{k}:{probe}", out int direction); k++)
        {
            if (!np.Fields.TryGetValue($"771#{k}:m_nIndex", out int index)) return;
            connectors.Add((index, prefix == "2380" ? -1 : direction, np.Fields.GetValueOrDefault($"{prefix}#{k}:m_eSystemType")));
        }
        if (np.Fields.ContainsKey($"771#{connectors.Count}:m_nIndex")) return; // more connectors than calculations
        if (connectors.Count > 0) e.SerializedMepConnectors = connectors;
    }

    private static void ApplyFamilyInstanceSystemParams(Element e, TfBlockDeserializer.NativeParams np, MepParameterLookup lookup,
        Lookup.RevitSystemFamilyNames? names)
    {
        if (e.CategoryId is not (-2008010 or -2008013 or -2008016 or -2008049 or -2008055 or -2008099 or -2001160)) return;
        string prefix = np.Fields.ContainsKey("2381#0:m_idSystem") ? "2381" : np.Fields.ContainsKey("2382#0:m_idSystem") ? "2382" : "";
        if (prefix.Length == 0 || (prefix == "2381" ? "2382" : "2381") is var other && np.Fields.ContainsKey(other + "#0:m_idSystem")) return;
        var connectors = new List<(int System, int Kind)>();
        for (int k = 0; np.Fields.TryGetValue($"{prefix}#{k}:m_idSystem", out int system); k++)
            connectors.Add((system, np.Fields.GetValueOrDefault($"{prefix}#{k}:m_eSystemType")));
        var systems = connectors.Select(c => c.System).Where(s => s > 0).Distinct().ToList();
        var systemNames = new List<string>();
        var types = new List<int>();
        foreach (int systemId in systems)
        {
            if (lookup.System(systemId) is not { } system) return;
            if (!systemNames.Contains(system.Name)) systemNames.Add(system.Name);
            types.Add(system.TypeId);
        }
        SetParam(e, -1140324, "RBS_SYSTEM_NAME_PARAM", StorageType.String, string.Join(",", systemNames));
        int typeParam = prefix == "2381" ? -1140333 : -1140334;
        SetParam(e, typeParam, prefix == "2381" ? "RBS_DUCT_SYSTEM_TYPE_PARAM" : "RBS_PIPING_SYSTEM_TYPE_PARAM",
            StorageType.ElementId, systems.Count == 1 ? types[0] : -1);
        var abbreviations = types.Select(t => lookup.SystemType(t).Abbreviation).Distinct();
        SetParam(e, -1150468, "RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM", StorageType.String, string.Join(",", abbreviations));
        var texts = new List<string>();
        foreach (var (_, kind) in connectors)
        {
            string? text = Lookup.RevitSystemFamilyNames.SystemClassification(kind) is { } classification ? names?.Get(classification) : null;
            if (text == null) return;
            if (texts.Count == 0 || texts[^1] != text) texts.Add(text);
        }
        SetParam(e, -1140325, "RBS_SYSTEM_CLASSIFICATION_PARAM", StorageType.String, string.Join(",", texts));
    }

    private static void TraceElement(RevitFileInfo info, string stage)
    {
        if (Environment.GetEnvironmentVariable("RVTIO_TRACE_ID") is not { } id) return;
        foreach (var e in info.Elements.Where(x => x.Id.ToString() == id))
            DiagnosticSink.WriteLine($"TRACE {stage} id={e.Id} cat={e.CategoryId} phase={string.Join(",", e.Parameters.Where(p => p.Id == -1012100).Select(p => p.Value))} count={e.Parameters.Count}");
    }

    // The classes of the walls the table rows were verified on (SWall) and of the arc walls (ArcWall): both derive from Wall.
    private const ushort StraightWallClass = 3524, ArcWallClass = 361;

    // The class of a family (Family) and the domain the table rows of its flags were verified on, where the references of the
    // family's own document ended on a material.
    private const ushort FamilyClass = 1772;
    private const string FamilyRowsDomain = "1772/-2000700";

    /// <summary>Runs after categories are final.</summary>
    /// <param name="ownSchema">A file read by its own schema: the rows verified for straight walls (SWall) also apply to arc
    /// walls (ArcWall), whose record stores the same fields declared by their common base class Wall. A family has no
    /// category of its own at this point, only the one its references led to, which depends on how the file stores them: the rows
    /// verified on the category such references usually led to apply as well, so the flags of a family do not depend on that guess.</param>
    /// <param name="withoutGuess">The category the file states for an element, null for none, where the one it has now can be a guess from
    /// what it refers to: the rows verified for that category apply as well.</param>
    internal static void PruneNativeFieldTableOutsideDomains(RevitFileInfo info, IReadOnlyDictionary<uint, ushort>? classByElement,
        Action<Element>? archiveParameters = null, NativeTableEffectsScratch? effectsScratch = null, bool ownSchema = false,
        Func<Element, int?>? withoutGuess = null)
    {
        if (classByElement == null) return;
        var domains = new NativeTableDomains(classByElement, ownSchema, withoutGuess);
        effectsScratch?.Seal();
        foreach (var e in info.Elements)
        {
            effectsScratch?.Restore(e);
            if (e.NativeTableAddedParams is not { Length: > 0 } added) continue;
            domains.Prune(e, added);
            e.NativeTableAddedParams = null;
            archiveParameters?.Invoke(e);
        }
    }

    private sealed class NativeTableDomains(IReadOnlyDictionary<uint, ushort> classByElement, bool ownSchema = false,
        Func<Element, int?>? withoutGuess = null)
    {
        private readonly Dictionary<int, (int First, int Last, int Matching)> byParameter = new();
        private readonly Dictionary<(ushort? Class, int? Category), (string Root, string Domain)> domainNames = new();
        private readonly HashSet<int> removeIds = new();
        private Predicate<Parameter>? removeParameter;

        internal void Prune(Element e, ReadOnlySpan<NativeTableRow> added)
        {
            var domainKey = (Class: classByElement.TryGetValue((uint)e.Id, out var cls) ? (ushort?)cls : null, Category: e.CategoryId);
            if (ownSchema && domainKey.Class == ArcWallClass) domainKey.Class = StraightWallClass;
            if (!domainNames.TryGetValue(domainKey, out var names))
            {
                string root = domainKey.Class?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None";
                string category = domainKey.Category?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None";
                names = (root, root + "/" + category);
                domainNames.Add(domainKey, names);
            }
            string? finalDomain = withoutGuess != null && withoutGuess(e) is var final && final != e.CategoryId
                ? names.Root + "/" + (final?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None") : null;
            string? familyDomain = ownSchema && domainKey.Class == FamilyClass && domainKey.Category != null ? FamilyRowsDomain : null;
            byParameter.Clear();
            removeIds.Clear();
            for (int i = 0; i < added.Length; i++)
            {
                var row = added[i];
                ref var indices = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
                    byParameter, row.ParamId, out bool exists);
                if (!exists) indices = (i, i, -1);
                indices.Last = i;
                // PHASE_CREATED is what the IFC exporter takes as a placed element without a
                // category (a project phase reference): a class-wide table row must not hand it to
                // elements the legacy phase pass left without.
                if ((row.ParamId != -1012100 || e.CategoryId != null)
                    && (Array.IndexOf(row.Domains, names.Domain) >= 0 || Array.IndexOf(row.Domains, names.Root) >= 0
                        || finalDomain != null && Array.IndexOf(row.Domains, finalDomain) >= 0
                        || familyDomain != null && Array.IndexOf(row.Domains, familyDomain) >= 0))
                    indices.Matching = i;
            }
            for (int i = 0; i < added.Length; i++)
            {
                int paramId = added[i].ParamId;
                var indices = byParameter[paramId];
                if (indices.First != i) continue;
                var last = added[indices.Last];
                if (indices.Matching < 0)
                {
                    // No row of the table applies to this element: drop what the table created,
                    // give back what it overwrote (unless a later pass already replaced the table's
                    // value).
                    var previous = added[i].Original;
                    if (previous.Created) removeIds.Add(paramId);
                    else if (previous.Storage is { } previousStorage)
                    {
                        var overwritten = FindParameterById(e.Parameters, paramId);
                        if (overwritten != null && Equals(overwritten.Value, last.Value))
                        {
                            overwritten.Value = previous.Value;
                            overwritten.StorageType = previousStorage;
                            overwritten.HasNoRevitValue = previous.HasNoRevitValue;
                        }
                    }
                    continue;
                }
                // Rows are applied in table order, an out-of-domain row may have overwritten the
                // in-domain value.
                if (indices.Matching != indices.Last
                    && FindParameterById(e.Parameters, paramId) is { } parameter && Equals(parameter.Value, last.Value))
                {
                    var matching = added[indices.Matching];
                    parameter.Value = matching.Value;
                    parameter.StorageType = matching.Storage;
                    parameter.HasNoRevitValue = matching.HasNoRevitValue;
                }
            }
            if (removeIds.Count != 0) e.Parameters.RemoveAll(removeParameter ??= parameter => removeIds.Contains(parameter.Id));
        }
    }

    /// <summary>
    /// Duct (3148), pipe (3210), conduit (3134) and cable tray (598) from the stored location line
    /// (the RbsCurveDriver's GLine: origin, unit direction, end parameters): Length is the
    /// parameter span, Area the surface.
    /// </summary>
    internal static void ApplyMepCurveGeometry(TfBlockDeserializer.NativeParams np, ushort curveClass,
        Action<int, StorageType, object, bool> apply, Element? element = null)
    {
        var d = np.DoubleFields;
        double[] origin = new double[3], direction = new double[3];
        for (int i = 0; i < 3; i++)
            if (!d.TryGetValue("87:m_pCrv.origin@" + i, out origin[i]) || !d.TryGetValue("87:m_pCrv.dirVec@" + i, out direction[i])
                || !double.IsFinite(origin[i]) || !double.IsFinite(direction[i])) return;
        if (!d.TryGetValue("87:m_pCrv.endParams@0", out double endParam0) || !d.TryGetValue("87:m_pCrv.endParams@1", out double endParam1)
            || !double.IsFinite(endParam0) || !double.IsFinite(endParam1)) return;
        double directionLength = Math.Sqrt(direction[0] * direction[0] + direction[1] * direction[1] + direction[2] * direction[2]);
        if (directionLength < 1e-9) return;
        double length = Math.Abs(endParam1 - endParam0) * directionLength;
        double horizontal = Math.Sqrt(direction[0] * direction[0] + direction[1] * direction[1]) / directionLength;
        double zStart = origin[2] + direction[2] * endParam0, zEnd = origin[2] + direction[2] * endParam1;
        if (element != null && curveClass is 3148 or 3210 or 3134 or 598 && double.IsFinite(length) && length > 0)
        {
            double[] start = [origin[0] + direction[0] * endParam0, origin[1] + direction[1] * endParam0, zStart];
            double[] end = [origin[0] + direction[0] * endParam1, origin[1] + direction[1] * endParam1, zEnd];
            if (start.All(double.IsFinite) && end.All(double.IsFinite))
            {
                if (curveClass is 3134 or 598)
                {
                    element.CarrierStrokes = [new(start, end, -1)];
                    element.CarrierLinesReplaceBody = true;
                }
                else element.MechanicalPlanStrokes = [new(start, end, -1)];
            }
        }
        apply(-1004005, StorageType.Double, length, true); // CURVE_ELEM_LENGTH
        if (!d.TryGetValue("602:m_dOffsetStart", out double offsetStart) || !d.TryGetValue("602:m_dOffsetEnd", out double offsetEnd)
            || !d.TryGetValue("602:m_dWidthOrDiameter", out double width)) return;
        d.TryGetValue("602:m_dHeight", out double height);
        double top = Math.Max(offsetStart, offsetEnd), bottom = Math.Min(offsetStart, offsetEnd);
        double slope = horizontal > 1e-6 ? Math.Abs(offsetStart - offsetEnd) / (length * horizontal) : double.NaN;
        switch (curveClass)
        {
            case 3148: // Duct: the stored height is the diameter of a round duct
            {
                bool round = d.TryGetValue("1219:m_dEqDiameter", out double equivalent) && Math.Abs(equivalent - width) <= 1e-9 * Math.Max(1, width);
                apply(-1114120, StorageType.Double, round ? Math.PI * width * length : 2 * (width + height) * length, true);
                apply(-1140239, StorageType.Double, top + height / 2 * horizontal, true);
                apply(-1140240, StorageType.Double, bottom - height / 2 * horizontal, true);
                if (!double.IsNaN(slope)) apply(-1140255, StorageType.Double, slope, true);
                break;
            }
            case 3210: // Pipe
            {
                apply(-1114120, StorageType.Double, Math.PI * width * length, true);
                if (d.TryGetValue("2964:m_dOuterDiameter", out double outer))
                {
                    apply(-1155114, StorageType.Double, top + outer / 2 * horizontal, true);
                    apply(-1155115, StorageType.Double, bottom - outer / 2 * horizontal, true);
                }
                if (d.TryGetValue("2964:m_dInnerDiameter", out double inner))
                    apply(-1140237, StorageType.Double, Math.Min(zStart, zEnd) - inner / 2 * horizontal, true);
                if (!double.IsNaN(slope)) apply(-1140256, StorageType.Double, slope, true);
                break;
            }
            case 3134 when d.TryGetValue("749:m_dOuterDiameter", out double conduitOuter): // Conduit
                apply(-1140124, StorageType.Double, top + conduitOuter / 2 * horizontal, true);
                apply(-1140125, StorageType.Double, bottom - conduitOuter / 2 * horizontal, true);
                break;
            case 598: // Cable tray
                apply(-1140124, StorageType.Double, top + height / 2 * horizontal, true);
                apply(-1140125, StorageType.Double, bottom - height / 2 * horizontal, true);
                break;
        }
        if (curveClass is 3148 or 3210) apply(-1114132, StorageType.Double, offsetStart, true); // RBS_OFFSET_PARAM
    }

    /// <summary>Flexible duct (3177) and flexible pipe (3180): Length is the arc length of the drive spline.</summary>
    internal static void ApplyFlexCurveGeometry(TfBlockDeserializer.NativeParams np, ushort curveClass,
        Action<int, StorageType, object, bool> apply, Element? element = null)
    {
        if (curveClass is not (3177 or 3180) || ReadFlexCurveNodes(np) is not { } nodes) return;
        if (curveClass == 3177 && element != null) element.FlexDuctAxisNodes = nodes;
        apply(-1004005, StorageType.Double, FlexCurveLength(nodes), true); // CURVE_ELEM_LENGTH
    }

    /// <summary>
    /// Length (feet) of a flexible duct or pipe curve: the arc length of its drive curve, a piecewise cubic
    /// Hermite spline through the stored nodes.
    /// </summary>
    internal static double? FlexCurveLength(TfBlockDeserializer.NativeParams np) =>
        ReadFlexCurveNodes(np) is { } nodes ? FlexCurveLength(nodes) : null;

    private static double[][]? ReadFlexCurveNodes(TfBlockDeserializer.NativeParams np)
    {
        var d = np.DoubleFields;
        if (!d.TryGetValue("87:m_pCrv.nodes", out double count) || count < 2 || count > 10_000
            || count != (int)count) return null;
        var nodes = new double[(int)count][];
        for (int i = 0; i < nodes.Length; i++)
        {
            nodes[i] = new double[7];
            for (int k = 0; k < 7; k++)
                if (!d.TryGetValue($"87:m_pCrv.node{i}@{k}", out nodes[i][k]) || !double.IsFinite(nodes[i][k])) return null;
            if (i > 0 && nodes[i][0] <= nodes[i - 1][0]) return null;
        }
        return nodes;
    }

    private static double FlexCurveLength(double[][] nodes)
    {
        // 16-point Gauss-Legendre on [-1, 1].
        double[] abscissas = [0.0950125098376374, 0.2816035507792589, 0.4580167776572274, 0.6178762444026438,
            0.7554044083550030, 0.8656312023878318, 0.9445750230732326, 0.9894009349916499];
        double[] weights = [0.1894506104550685, 0.1826034150449236, 0.1691565193950025, 0.1495959888165767,
            0.1246289712555339, 0.0951585116824928, 0.0622535239386479, 0.0271524594117541];
        double total = 0;
        for (int segment = 0; segment + 1 < nodes.Length; segment++)
        {
            double[] a = nodes[segment], b = nodes[segment + 1];
            double span = b[0] - a[0];
            double Speed(double t)
            {
                double h00 = 6 * t * t - 6 * t, h10 = 3 * t * t - 4 * t + 1, h01 = -h00, h11 = 3 * t * t - 2 * t;
                double sum = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    double derivative = h00 * a[1 + axis] + h10 * a[4 + axis] * span + h01 * b[1 + axis] + h11 * b[4 + axis] * span;
                    sum += derivative * derivative;
                }
                return Math.Sqrt(sum);
            }
            // Two panels of 16 points keep the quadrature error far below 1e-12 for the smooth
            // cubic.
            for (int panel = 0; panel < 2; panel++)
            {
                double low = panel * 0.5, half = 0.25;
                for (int i = 0; i < abscissas.Length; i++)
                    total += half * weights[i] * (Speed(low + half * (1 - abscissas[i])) + Speed(low + half * (1 + abscissas[i])));
            }
        }
        return total;
    }

    /// <summary>
    /// "Detail Line" (CURVE_IS_DETAIL) of a curve element is 1 exactly when the curve is owned by a
    /// view (Element.m_ownerDBViewId set).
    /// </summary>
    internal static void ApplyDetailCurveFlag(RevitFileInfo info, IReadOnlyDictionary<uint, ushort>? classByElement,
        Action<Element>? archiveParameters = null)
    {
        if (classByElement == null) return;
        foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
        {
            if (e.SerializedOwnerDbViewId is not int ownerView
                || !classByElement.TryGetValue((uint)e.Id, out var cls) || cls != 838) continue; // CurveElem
            int detail = ownerView > 0 ? 1 : 0;
            if (archiveParameters != null && e.ReadParameters is Element.IArchivedParameters archived
                && archived.HasGeometryParameter(-1004011) == false)
            {
                archived.AppendDefaults([BipHelpers.MakeBipParam(-1004011, "CURVE_IS_DETAIL", StorageType.Integer, detail)]);
                e.RemoveBoundingBoxDimension(-1004011);
            }
            else SetParam(e, -1004011, "CURVE_IS_DETAIL", StorageType.Integer, detail);
            archiveParameters?.Invoke(e);
        }
    }

    internal static void ApplyCrossSectionRotation(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in info.Elements)
        {
            if (e.CurveDriverRotation is not double rotation) continue;
            bool trussMember = e.SerializedHostId is int host && host > 0
                && byId.TryGetValue(host, out var hostElement) && hostElement.Category == "OST_StructuralTruss";
            if (trussMember) e.Parameters.RemoveAll(p => p.Id == -1001586);
            else
            {
                // The curve driver of a brace (m_structType 2) counts the angle from a quarter turn before Revit's zero.
                if (e.NativeStructuralType == 2)
                    rotation += rotation > Math.PI / 2 + 1e-9 ? -3 * Math.PI / 2 : Math.PI / 2;
                SetParam(e, -1001586, "STRUCTURAL_BEND_DIR_ANGLE", StorageType.Double, rotation);
            }
            archiveParameters?.Invoke(e);
        }
    }

    /// <summary>
    /// Phase Created / Phase Demolished are the stored phase ids whenever they name a ProjectPhase
    /// element, including id 0 (phases of older files keep low ids such as 0 and 2).
    /// </summary>
    internal static void ApplyStoredPhases(RevitFileInfo info, IReadOnlyDictionary<uint, ushort>? classByElement,
        IReadOnlyCollection<int>? projectPhaseOrder = null, Action<Element>? archiveParameters = null)
    {
        if (classByElement == null) return;
        // A phase is a ProjectPhase element or an entry of the project's single phase-order record.
        bool IsPhase(int id) => id >= 0 && ((classByElement.TryGetValue((uint)id, out var cls) && cls == 3065)
            || projectPhaseOrder?.Contains(id) == true);
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            int? created = e.SerializedCreatedPhaseId;
            int? demolished = e.SerializedDemolishedPhaseId;
            bool setCreated = created is int cp && IsPhase(cp);
            bool setDemolished = demolished is int dp && (dp == -1 || IsPhase(dp));
            if (!setCreated && !setDemolished) continue;
            if (e.TryGetArchivedPhases(out var storedCreated, out var storedDemolished))
            {
                if (setCreated && storedCreated.IsPresent)
                    ApplyPhase(e, storedCreated.Index, -1012100, created!.Value, storedCreated.ElementId != created);
                if (setDemolished && storedDemolished.IsPresent)
                    ApplyPhase(e, storedDemolished.Index, -1012101, demolished!.Value, storedDemolished.ElementId != demolished);
                continue;
            }

            int index = -1;
            foreach (var parameter in e.ReadParameters)
            {
                index++;
                int value;
                if (parameter.Id == -1012100 && setCreated)
                {
                    value = created!.Value;
                    setCreated = false;
                }
                else if (parameter.Id == -1012101 && setDemolished)
                {
                    value = demolished!.Value;
                    setDemolished = false;
                }
                else continue;

                ApplyPhase(e, index, parameter.Id, value, NeedsIntegerUpdate(parameter, value, StorageType.ElementId));
                if (!setCreated && !setDemolished) break;
            }
        }

        void ApplyPhase(Element element, int index, int parameterId, int value, bool needsUpdate)
        {
            if (needsUpdate && (archiveParameters == null || !element.TryReplaceArchivedPhase(parameterId == -1012100, value)))
            {
                var editable = element.Parameters[index];
                editable.Value = Parameter.BoxParsedValue(value);
                editable.StorageType = StorageType.ElementId;
            }
            element.RemoveBoundingBoxDimension(parameterId);
        }
    }

    /// <summary>
    /// Structural framing and column connection parameters (Start/End Connection, Base/Top
    /// Connection) exist when the family's Symbolic Representation is 1 (from project settings) and
    /// carry the stored m_connectionType ids.
    /// </summary>
    internal static void ApplyStructuralConnectionParams(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in info.Elements)
        {
            if (e.StructuralConnectionTypes is not { } connections || e.NativeMasterSymbolId is not int symbolId
                || !byId.TryGetValue(symbolId, out var symbol) || symbol.SymbolFamilyId is not int familyId
                || !byId.TryGetValue(familyId, out var family)
                || (family.FamilySymbolicRepresentation ?? family.ParameterById(-1005197)?.Value) is not 1) continue;
            if (e.CategoryId == -2001320)
            {
                SetParam(e, -1018801, "STRUCT_CONNECTION_BEAM_START", StorageType.ElementId, connections.First);
                SetParam(e, -1018802, "STRUCT_CONNECTION_BEAM_END", StorageType.ElementId, connections.Second);
            }
            // Only a column of steel has them (the group of -1018804 in CompactParameterListRules).
            else if (e.CategoryId == -2001330 && family.FamilyStructuralMaterialType is null or 1)
            {
                SetParam(e, -1018804, "STRUCT_CONNECTION_COLUMN_BASE", StorageType.ElementId, connections.First);
                SetParam(e, -1018803, "STRUCT_CONNECTION_COLUMN_TOP", StorageType.ElementId, connections.Second);
            }
            archiveParameters?.Invoke(e);
        }
    }

    private static readonly int[] RoomBuildingTypeLoadParams =
    [
        -1114175, // ROOM_AREA_PER_PERSON_PARAM
        -1114189, // ROOM_PEOPLE_LATENT_HEAT_GAIN_PER_PERSON_PARAM
        -1114239, // ROOM_PEOPLE_SENSIBLE_HEAT_GAIN_PER_PERSON_PARAM
        -1114219, // ROOM_DESIGN_POWER_LOAD_PER_AREA_PARAM
        -1114220, // ROOM_DESIGN_LIGHTING_LOAD_PER_AREA_PARAM
        -1150188, // ROOM_PLENUM_LIGHTING_PARAM
    ];

    internal static void ApplyRoomBuildingTypeLoads(RevitFileInfo info, Action<Element>? archiveParameters = null)
    {
        var settings = info.Elements.Where(e => e.EnergyBuildingTypeId != null).ToList();
        if (settings.Count != 1) return;
        var buildingType = info.Elements.FirstOrDefault(e => e.Id == settings[0].EnergyBuildingTypeId);
        if (buildingType == null) return;
        var values = new Dictionary<int, double>();
        foreach (int id in RoomBuildingTypeLoadParams)
            if (buildingType.ParameterById(id)?.Value is double value) values[id] = value;
        foreach (var room in info.Elements)
        {
            if (room.CategoryId != -2000160) continue; // OST_Rooms
            foreach (var (id, value) in values)
            {
                BipNames.Lookup.TryGetValue(id, out string? name);
                SetParam(room, id, name ?? id.ToString(System.Globalization.CultureInfo.InvariantCulture), StorageType.Double, value);
            }
            if (values.TryGetValue(-1114239, out double sensible) && values.TryGetValue(-1114189, out double latent))
                SetParam(room, -1114188, "ROOM_PEOPLE_TOTAL_HEAT_GAIN_PER_PERSON_PARAM", StorageType.Double, sensible + latent);
            archiveParameters?.Invoke(room);
        }
    }

    internal static void ApplyRoomLevelParams(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        byId ??= IndexElements(info.Elements);
        foreach (var e in info.Elements)
        {
            if (e.CategoryId is not (-2000160 or -2003200)) continue; // OST_Rooms, OST_Areas
            if (e.ReadParameters.FirstOrDefault(p => p.Id == -1006916)?.Value is not int levelId || levelId <= 0
                || !byId.TryGetValue(levelId, out var level) || !level.IsNativeLevel) continue;
            if (level.ParameterById(-1007101)?.Value is string levelName && levelName.Length > 0)
                SetParam(e, -1007101, "LEVEL_NAME", StorageType.String, levelName);
            if (level.ParameterById(-1006939)?.Value is double computationHeight)
                SetParam(e, -1006928, "ROOM_COMPUTATION_HEIGHT", StorageType.Double, computationHeight);
            archiveParameters?.Invoke(e);
        }
    }

    private static Dictionary<int, Element> IndexElements(List<Element> elements, bool keepLast = false)
    {
        var byId = new Dictionary<int, Element>(elements.Count);
        foreach (var element in elements)
        {
            if (keepLast) byId[element.Id] = element;
            else byId.TryAdd(element.Id, element);
        }
        return byId;
    }

    private static bool AddGeometryDefault<T>(Element e, Action<Element>? archive, int id, string name,
        StorageType storage, T value, bool approximate = false) where T : struct
    {
        var archived = archive != null ? e.ReadParameters as Element.IArchivedParameters : null;
        bool? present = archived?.HasGeometryParameter(id);
        if (present == true) return false;
        if (present == null)
            foreach (var existing in e.ReadParameters)
                if (existing.Id == id) return false;

        var parameter = BipHelpers.MakeBipParam(id, name, storage, value);
        parameter.IsApproximate = approximate;
        if (present == false) archived!.AppendDefaults([parameter]);
        else e.Parameters.Add(parameter);
        return true;
    }

    private static void SetParam(Element e, int id, string name, StorageType storage, object value)
    {
        var existing = e.ParameterByIdForEdit(id);
        if (existing != null) { existing.Value = value; existing.StorageType = storage; }
        else e.Parameters.Add(BipHelpers.MakeBipParam(id, name, storage, value));
        e.RemoveBoundingBoxDimension(id);
    }

    /// <summary>Gives a listed parameter that holds no stored value yet the value; a parameter with a value keeps it.</summary>
    private static void FillPlaceholder(Element e, int id, StorageType storage, object value)
    {
        if (!e.ReadParameters.Any(p => p.Id == id && p.HasNoRevitValue && !p.FromNativeFields)) return;
        var held = e.Parameters.First(p => p.Id == id && p.HasNoRevitValue && !p.FromNativeFields);
        held.StorageType = storage;
        held.Value = Parameter.BoxParsedValue(value);
        held.HasNoRevitValue = false;
    }

    private static IEnumerable<Element> ElementsWithParameterEdits(List<Element> elements, Action<Element>? archive)
    {
        return archive == null ? elements : StoreEach(elements, archive);

        static IEnumerable<Element> StoreEach(List<Element> elements, Action<Element> store)
        {
            foreach (var element in elements)
            {
                // The caller's loop edits this element before requesting the next one.
                yield return element;
                store(element);
            }
        }
    }

    /// <summary>
    /// System/annotation categories assigned via the empirical block-class registry whose elements
    /// report unhosted defaults (HOST_ID=-1, INSTANCE_OFFSET_POS=0) in the Revit API - same
    /// defaults the no-category branch used to give them.
    /// </summary>
    private static readonly HashSet<int> SystemCatsWithUnhostedDefaults = new()
    {
        -2009645, -2009640, -2009609, -2000263, -2000576, -2000573, -2008148, -2000055,
        -2000300, -2000278, -2008121, -2000924, -2000191, -2000262, -2008163, -2000552,
        -2008143, -2005210, -2000530, -2003201, -2000480, -2000051, -2008119, -2008120,
        -2000510, -2000240, -2000279, -2000045, -2000700,
    };

    /// <summary>
    /// What the Revit API reports as ELEM_CATEGORY_PARAM for elements whose category we assigned
    /// heuristically (they never went through AddComputedElementParams).
    /// </summary>
    private static readonly Dictionary<int, int> HeuristicCatParamFix = new()
    {
        [-2000014] = -2000450, // windows-propagated -> OST_WindowTags
        [-2000011] = -2000011,
        [-2000045] = -2000045, // heuristic sketch lines: own id
        [-2000171] = -2000171, // heuristic mullions: own id
        [-2000023] = -2000460, // doors-propagated -> OST_DoorTags
        [-2001360] = -2005021, // planting -> OST_PlantingTags
        [-2001268] = -2001269, // property-line segment -> its tags
        [-2000515] = -2000510, // viewport labels reported as OST_Viewports
        [-2001271] = -2009609, // "base point"-propagated sun-path elements -> OST_SunStudy
        [-2000260] = -2000260, // dimensions report their own category
        [-2000150] = -2000150, // generic annotation: correct as-is
        [-2000280] = -1, // title blocks: -1 dominates
        [-2000700] = -1, // heuristic materials ( report -1)
        [-2000510] = -1, // viewports
        [-2000576] = -1, // preview legend components
        [-2000220] = -1, // grids
        [-2005100] = -2000263, // "spot elev symbols" are SpotDimension elements -> OST_SpotElevations
        [-2009645] = -2009645, // analytical nodes (Hub/ReferencePoint): own id
        [-2003201] = -1, // area schemes
        [-2000038] = -1, // heuristic ceilings
        [-2000400] = -1, // section heads
        [-2000946] = -1, // railing top rail
        [-2000573] = -1, // schedules
        [-2006045] = -1, // elevation marks
        [-2000278] = -1, // viewers
        [-2009609] = -1, // sun study
        [-2000550] = -1, // color fill legends
        [-2009636] = -1, // analytical columns
    };

    /// <summary>A material stores that it has no family (m_famId = -1), so an ELEM_FAMILY_PARAM that holds another id, such
    /// as its appearance asset, is emptied. The parameter is not added where the material has none.</summary>
    private static void ClearMaterialFamilyLinks(List<Element> elements, ParsingState state)
    {
        foreach (var e in elements)
            if (e.NativeRootClassName == "MaterialElem" && e.ParameterById(-1002051) is { Value: int id } parameter && id != -1
                && state.NativeParams.GetValueOrDefault((uint)e.Id)?.Fields.TryGetValue("m_famId", out int family) == true
                && family == -1)
            {
                parameter.Value = -1;
                parameter.HasNoRevitValue = true;
            }
    }

    /// <summary>
    /// Post-resolution parameter fills: (1) elements with
    /// NO category get ELEM_CATEGORY_PARAM(-1140362)/_MT(-1140363) = -1 - this is exactly what the
    /// Revit API returns for uncategorized (internal) elements.
    /// </summary>
    internal record struct CategoryFamilyParameterState
    {
        private bool hasCategory, hasCategoryMt, hasFamily, hasHost, hasOffset;
        private int emittedCategory;
        private bool hasEditedBy;
        private byte geometryParameters;

        // Presence decides whether a derived value can be appended or a placement edit is possible.
        private static byte GeometryBit(int id) => id switch
        {
            -1004005 => 1,  // CURVE_ELEM_LENGTH
            -1004011 => 2,  // CURVE_IS_DETAIL
            -1006210 => 4,  // BUILDING_CURVE_GSTYLE
            -1006211 => 8,  // BUILDING_CURVE_GSTYLE_PLUS_INVISIBLE
            -1012805 => 16, // HOST_AREA_COMPUTED
            -1012806 => 32, // HOST_VOLUME_COMPUTED
            -1001364 => 64, // INSTANCE_FREE_HOST_OFFSET_PARAM
            -1001360 => 128, // INSTANCE_ELEVATION_PARAM
            _ => 0,
        };

        internal readonly bool? HasGeometryParameter(int id)
        {
            if (id == -1002108) return hasHost;
            byte bit = GeometryBit(id);
            return bit == 0 ? null : (geometryParameters & bit) != 0;
        }

        internal bool HasDesignOption { get; private set; }
        internal bool HasDesignOptionName { get; private set; }
        private bool hasDemolishedPhase;
        private int typeValue;
        internal int FamilyNameReferenceId { get; private set; }
        internal readonly bool HasFamilyParameter => hasFamily;

        internal void Observe(Parameter parameter)
        {
            switch (parameter.Id)
            {
                case -1140362 when !hasCategory:
                    hasCategory = true;
                    emittedCategory = parameter.Value is int category ? category : -1;
                    break;
                case -1140363: hasCategoryMt = true; break;
                case -1002067: hasEditedBy = true; break;
                case -1002051 when !hasFamily:
                    hasFamily = true;
                    if (parameter.Value is int familyId && familyId > 0) FamilyNameReferenceId = familyId;
                    break;
                case -1002050: if (parameter.Value is int id && id > 1000) typeValue = id; break;
                case -1002108: hasHost = true; break;
                case -1001370: hasOffset = true; break;
                case -1013201: HasDesignOption = true; break;
                case -1013200: HasDesignOptionName = true; break;
                case -1012101: hasDemolishedPhase = true; break;
                default: geometryParameters |= GeometryBit(parameter.Id); break;
            }
        }

        internal readonly string? MissingEditedBy(string user) =>
            hasCategory && !hasEditedBy ? DefaultEditedBy(emittedCategory, user) : null;

        internal readonly void AddMissing(int? category, List<Parameter> additions, bool familyDefinition = false)
        {
            if (!category.HasValue || SystemCatsWithUnhostedDefaults.Contains(category.Value))
            {
                // Uncategorized and system annotation elements have unhosted defaults.
                if (!hasHost)
                    additions.Add(BipHelpers.MakeBipParam(-1002108, "HOST_ID_PARAM", StorageType.ElementId, -1));
                if (!hasOffset)
                    additions.Add(BipHelpers.MakeBipParam(-1001370, "INSTANCE_OFFSET_POS_PARAM", StorageType.Integer, 0, hasNoRevitValue: true));
            }

            if (!HasDesignOption)
                additions.Add(BipHelpers.MakeBipParam(-1013201, "DESIGN_OPTION_ID", StorageType.ElementId, -1));
            if (!hasDemolishedPhase)
                additions.Add(BipHelpers.MakeBipParam(-1012101, "PHASE_DEMOLISHED", StorageType.ElementId, -1));

            int categoryValue = int.MinValue;
            // A family reports the category of its header in both, see SetFamilyCategoryParams: a guess from its category
            // must not stand in for a header that was not read.
            if (!familyDefinition)
            {
                if (!category.HasValue) categoryValue = -1;
                else if (HeuristicCatParamFix.TryGetValue(category.Value, out int fix)) categoryValue = fix;
            }
            if (categoryValue != int.MinValue)
            {
                if (!hasCategory)
                    additions.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, categoryValue, hasNoRevitValue: categoryValue == -1));
                if (!hasCategoryMt)
                    additions.Add(BipHelpers.MakeBipParam(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, categoryValue, hasNoRevitValue: categoryValue == -1));
            }

            if (!hasFamily && typeValue > 0)
                additions.Add(BipHelpers.MakeBipParam(-1002051, "ELEM_FAMILY_PARAM", StorageType.ElementId, typeValue));
        }
    }

    internal static void AddCategoryAndFamilyParams(RevitFileInfo info, Action<Element>? archiveParameters)
    {
        var additions = new List<Parameter>(7);
        foreach (var element in info.Elements)
        {
            additions.Clear();
            // The archived defaults do not know a family definition, whose category parameters are left alone.
            if (archiveParameters != null && !element.IsFamilyDefinition
                && element.TryApplyArchivedCategoryAndFamilyDefaults(additions)) continue;

            var state = new CategoryFamilyParameterState();
            foreach (var parameter in element.ReadParameters) state.Observe(parameter);
            state.AddMissing(element.CategoryId, additions, element.IsFamilyDefinition);
            if (additions.Count != 0) element.Parameters.AddRange(additions);
            archiveParameters?.Invoke(element);
        }
    }

    internal static Element.ParameterNameFacts ResolveParameterNamesAndLevelFacts(Element element,
        IReadOnlyDictionary<int, string> names)
    {
        var archived = element.ArchivedParameterNameFacts;
        if (archived is { } stored && (!stored.HasUnnamedDefinition || names.Count == 0)) return stored;

        var facts = new Element.ParameterNameFacts();
        int index = 0;
        foreach (var parameter in element.ReadParameters)
        {
            if (facts.Observe(parameter) && names.TryGetValue(parameter.Id, out var name))
            {
                var editable = element.Parameters[index];
                editable.Definition ??= new Definition();
                editable.Definition.Id = parameter.Id;
                editable.Definition.Name = name;
            }
            index++;
        }
        return facts;
    }

    /// <summary>
    /// Apply decoded 0x09B6 material shading appearance (color/shininess/transparency/ glow) as
    /// parameters on the owning OST_Materials element.
    /// </summary>
    internal static void ApplyMaterialAppearance(RevitFileInfo info, ParsingState? state,
        Dictionary<int, Element>? byId = null)
    {
        if (state == null) return;
        if (byId == null)
        {
            byId = new Dictionary<int, Element>();
            foreach (var e in info.Elements) byId[e.Id] = e;
        }

        var colored = new HashSet<int>();
        foreach (var (eid, m) in state.MaterialAppearances)
        {
            if (!byId.TryGetValue((int)eid, out var e)) continue;
            var existing = new HashSet<int>();
            foreach (var p in e.Parameters) existing.Add(p.Id);

            void Add(int id, string name, StorageType st, object val)
            {
                if (existing.Contains(id)) return;
                e.Parameters.Add(BipHelpers.MakeBipParam(id, name, st, val));
            }
            // Shading values come from fixed fields. MATERIAL_NAME is emitted only when the keyed
            // display-name signature was decoded; the IFC resolver rejects Revit's explicit
            // unupgraded-appearance sentinel before using it as a display name.
            Add(-1002550, "MATERIAL_PARAM_COLOR", StorageType.Integer, m.Color);
            Add(-1002554, "MATERIAL_PARAM_SHININESS", StorageType.Integer, m.Shininess);
            // -1 = float not decodable in this block layout -> emit the Revit default (0), which is
            // correct for the vast majority; decoded non-zero values pass the integer-percent guard
            // in ExtractMaterialAppearance.
            Add(-1002551, "MATERIAL_PARAM_TRANSPARENCY", StorageType.Integer, Math.Max(0, m.Transparency));
            if (m.TransparencyFraction >= 0) e.SerializedMaterialTransparency = m.TransparencyFraction;
            if (state.NativeParams.GetValueOrDefault(eid)?.Fields.TryGetValue("2479:m_bUseRenderAppearance", out int useRender) == true
                && useRender is 0 or 1)
                e.SerializedMaterialUsesRenderAppearance = useRender == 1;
            // Both finish properties are decoded together. Zero smoothness is a saved matte finish.
            Add(-1002553, "MATERIAL_PARAM_SMOOTHNESS", StorageType.Integer, m.Transparency >= 0 ? m.Smoothness : 50);
            if (!string.IsNullOrEmpty(m.Name))
                Add(-1140355, "MATERIAL_NAME", StorageType.String, m.Name);
            Add(-1002552, "MATERIAL_PARAM_GLOW", StorageType.Integer, 0);
            colored.Add(e.Id);
            e.HasShadingAppearance = true;

            // These are materials. Fix the category - the 0x09B6 classIdx fallback
            // mislabels them as OST_CurtaSystem (-2000340).
            if (!e.CategoryId.HasValue || e.CategoryId == -2000340)
            {
                e.CategoryId = -2000700; // OST_Materials
                if (BuiltInCategoryNames.Lookup.TryGetValue(-2000700, out var cn)) e.Category = cn;
            }
        }

        foreach (var (assetId, assetColor) in state.MaterialAssetColors)
            if (byId.TryGetValue((int)assetId, out var assetMaterial)) assetMaterial.SerializedMaterialAssetColor = assetColor;

        // A material whose own block holds a transparency but no shading entry (the colour of those
        // comes from the native record or the holder vote below) keeps that transparency.
        foreach (var (finishId, finish) in state.MaterialFinishes)
            if (!state.MaterialAppearances.ContainsKey(finishId) && byId.TryGetValue((int)finishId, out var finished)
                && finished.CategoryId == -2000700 && !finished.ReadParameters.Any(parameter => parameter.Id == -1002551))
                finished.Parameters.Add(BipHelpers.MakeBipParam(-1002551, "MATERIAL_PARAM_TRANSPARENCY", StorageType.Integer, finish.Transparency));

        // Fallback for OST_Materials elements without a decoded appearance: link through the record
        // references to a shading-holder.
        if (state.ShadingEntries.Count == 0) return;
        var materials = new List<Element>();
        foreach (var e in info.Elements)
            if (e.CategoryId == -2000700 && !colored.Contains(e.Id)) materials.Add(e);
        if (materials.Count == 0) return;

        // holder -> number of materials referencing it (uniqueness test)
        var holderRefCount = new Dictionary<int, int>();
        foreach (var e in info.Elements)
        {
            if (e.CategoryId != -2000700 || e.ReadReferences == null) continue;
            var seen = new HashSet<int>();
            foreach (var r in e.ReadReferences)
                if (seen.Add(r) && state.ShadingEntries.ContainsKey((uint)r))
                { holderRefCount.TryGetValue(r, out int n); holderRefCount[r] = n + 1; }
        }

        foreach (var e in materials)
        {
            if (e.ReadReferences == null) continue;
            var holders = new List<int>();
            var seen = new HashSet<int>();
            foreach (var r in e.ReadReferences)
                if (seen.Add(r) && state.ShadingEntries.ContainsKey((uint)r)) holders.Add(r);
            if (holders.Count == 0) continue;

            var unique = holders.FindAll(h => holderRefCount.GetValueOrDefault(h) == 1);
            var pool = unique.Count > 0 ? unique : holders;

            var votes = new Dictionary<(int, int), int>();
            foreach (var h in pool)
                foreach (var (cs, n) in state.ShadingEntries[(uint)h])
                { votes.TryGetValue(cs, out int v); votes[cs] = v + n; }
            if (votes.Count == 0) continue;

            (int Color, int Shininess) best = default; int bestN = -1;
            foreach (var (cs, n) in votes)
                if (n > bestN) { best = cs; bestN = n; }

            var existing = new HashSet<int>();
            foreach (var p in e.Parameters) existing.Add(p.Id);
            if (!existing.Contains(-1002550))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1002550, "MATERIAL_PARAM_COLOR", StorageType.Integer, best.Color));
            if (!existing.Contains(-1002554))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1002554, "MATERIAL_PARAM_SHININESS", StorageType.Integer, best.Shininess));
            e.HasShadingAppearance = true;
        }
    }

    /// <summary>The public physical Geometry property is deliberately unchanged.</summary>
    internal static void ApplySerializedSpaceBoundaries(
        IEnumerable<Element> elements,
        IReadOnlyDictionary<uint, (int BlockCount, string? Name)> roots,
        IReadOnlyDictionary<uint, (int BlockCount, GRepData? Boundary)> boundaries,
        IReadOnlyDictionary<uint, GRepData>? literalBoundaries = null,
        bool separateFacesWithDistinctOpenings = false)
    {
        foreach (var element in elements)
        {
            element.SerializedSpaceBoundary = null;
            element.SerializedCurvedSpaceBoundary = null;
            element.SerializedLiteralSpaceBoundary = null;
            if (element.CategoryId is not (-2000160 or -2003600) || element.Id <= 0 // OST_Rooms, OST_MEPSpaces
                || !roots.TryGetValue((uint)element.Id, out var root)
                || root.BlockCount != 1 || string.IsNullOrEmpty(root.Name)
                || !boundaries.TryGetValue((uint)element.Id, out var source)
                || source.BlockCount != 1)
                continue;
            if (literalBoundaries != null && literalBoundaries.TryGetValue((uint)element.Id, out var literal)
                && BuildGeometryData(literal, separateFacesWithDistinctOpenings) is { } literalGeometry && literalGeometry.Faces.Count == literal.Faces.Count)
                element.SerializedLiteralSpaceBoundary = literalGeometry;
            if (source.Boundary is not { } boundary) continue;
            var geometry = BuildGeometryData(boundary, separateFacesWithDistinctOpenings);
            if (geometry?.Faces.Count != boundary.Faces.Count) continue;
            if (boundary.CurvedSpaceBoundary) element.SerializedCurvedSpaceBoundary = geometry;
            else element.SerializedSpaceBoundary = geometry;
        }
    }

    internal static void ApplySerializedSpatialPhases(RevitFileInfo info, ParsingState state)
    {
        var source = state.ProjectPhaseOrderSource;
        bool wide = state.WideSchema != null;
        info.SerializedProjectPhaseIds = source.BlockCount == 1
            && source.PhaseIds is { Length: > 0 } phases
            && phases.All(id => id >= 0 && state.ElemClassIdx.GetValueOrDefault((uint)id) == 3065)
            && phases.Distinct().Count() == phases.Length ? phases.ToArray() : null;
        info.SerializedDefaultExportPhaseId = info.SerializedProjectPhaseIds?[^1];
        foreach (var element in info.Elements)
        {
            element.SerializedRoomPhaseId = (element.CategoryId == -2000160 || wide && element.CategoryId == -2003600) && element.Id > 0
                && (wide || state.RoomNameSource.TryGetValue((uint)element.Id, out var root)
                    && root.BlockCount == 1 && !string.IsNullOrEmpty(root.Name))
                && state.ExactRoomPhaseIds.TryGetValue((uint)element.Id, out int phase)
                && (phase > 0 || phase == 0 && (wide || info.SerializedProjectPhaseIds?.Contains(0) == true))
                    ? phase : null;
            if (element.CategoryId == -2000160 && element.Id > 0
                && state.RoomNameSource.TryGetValue((uint)element.Id, out var validation)
                && validation.BlockCount == 1 && !string.IsNullOrEmpty(validation.Name)
                && state.ExactRoomLocationless.TryGetValue((uint)element.Id, out bool locationless))
                element.SerializedRoomIsLocationless = locationless;
        }
    }

    private static readonly bool PlanBoundaryLog = Environment.GetEnvironmentVariable("RVTIO_PLAN_LOG") == "1";

    /// <summary>
    /// RVTIO_X_PLANBODY=0 switches the bodies from the room plan off: the loop healing of <see
    /// cref="RoomPlanBoundary"/> (the crossing cut, the connector, the closing connector first) was
    /// read off the Revit output, not off the decompiled code.
    /// </summary>
    private static readonly bool PlanBodyEnabled = Environment.GetEnvironmentVariable("RVTIO_X_PLANBODY") != "0";

    private static Dictionary<int, List<TfBlockDeserializer.RoomPlanTopology>> RoomPlansByRoom(ParsingState state)
    {
        var plansByRoom = new Dictionary<int, List<TfBlockDeserializer.RoomPlanTopology>>();
        foreach (var source in state.RoomPlanSource.Values)
        {
            if (source is not { BlockCount: 1, Plan: { } plan }) continue;
            foreach (int room in plan.Rooms)
            {
                if (!plansByRoom.TryGetValue(room, out var plans)) plansByRoom[room] = plans = new();
                plans.Add(plan);
            }
        }
        return plansByRoom;
    }

    /// <summary>
    /// The plan area of each room or area (RoomElem.m_cachedCircuitId in the level room plan that
    /// lists it): only for one with a single valid owner block, a single valid plan block and
    /// exactly one plan holding it.
    /// </summary>
    internal static void ApplySerializedRoomPlanAreas(RevitFileInfo info, ParsingState state)
    {
        var plansByRoom = RoomPlansByRoom(state);
        foreach (var element in info.Elements)
        {
            element.SerializedRoomPlanAreaSquareFeet = null;
            if (element.CategoryId is not (-2000160 or -2003200) || element.Id <= 0
                || !state.RoomNameSource.TryGetValue((uint)element.Id, out var validation)
                || validation.BlockCount != 1
                || !state.ExactRoomCircuitIds.TryGetValue((uint)element.Id, out int circuit)
                || !plansByRoom.TryGetValue(element.Id, out var holding) || holding.Count != 1)
                continue;
            if (holding[0].RoomArea(circuit) is > 0 and double area) element.SerializedRoomPlanAreaSquareFeet = area;
        }
    }

    /// <summary>
    /// The outline of a room or an area with no geometry block of its own, from its circuit in the
    /// level room plan (the body the current profile extrudes for it, see <see
    /// cref="RoomPlanBoundary"/>).
    /// </summary>
    internal static void ApplySerializedPlanBoundaries(RevitFileInfo info, ParsingState state)
    {
        var plansByRoom = RoomPlansByRoom(state);
        foreach (var element in info.Elements)
        {
            element.SerializedPlanBoundary = null;
            if (!PlanBodyEnabled || element.CategoryId is not (-2000160 or -2003200) || element.Id <= 0
                || state.SpaceBoundarySource.ContainsKey((uint)element.Id)
                || !state.RoomNameSource.TryGetValue((uint)element.Id, out var validation) || validation.BlockCount != 1
                || !state.ExactRoomCircuitIds.TryGetValue((uint)element.Id, out int circuit)
                || !plansByRoom.TryGetValue(element.Id, out var holding) || holding.Count != 1)
                continue;
            element.SerializedPlanBoundary = RoomPlanBoundary.OuterLoop(holding[0], circuit, out string? failure);
            if (failure != null && PlanBoundaryLog)
                DiagnosticSink.WriteLine($"[plan] {element.Id}: {failure}");
        }
    }

    /// <summary>Other categories and unvalidated rooms are unchanged.</summary>

    internal static void ApplySerializedRoomNames(
        IEnumerable<Element> elements, IReadOnlyDictionary<uint, (int BlockCount, string? Name)> roomNames)
    {
        foreach (var element in elements)
        {
            if (element.CategoryId is not (-2000160 or -2003600) // OST_Rooms, OST_MEPSpaces
                || !roomNames.TryGetValue((uint)element.Id, out var source)
                || source.BlockCount != 1 || string.IsNullOrEmpty(source.Name))
                continue;
            element.Name = source.Name;
            // ApplyRoomParams adds ROOM_NAME when absent. Replace any earlier scan-derived copy
            // too, so the model and IFC use the same owned value.
            foreach (var parameter in element.Parameters.Where(p => p.Id == -1006900))
            {
                parameter.StorageType = StorageType.String;
                parameter.Value = source.Name;
                parameter.IsApproximate = false;
            }
        }
    }

    /// <summary>
    /// Synthesize room identity/relationship parameters from already decoded data. Exact ROOM_NAME
    /// is applied before this pass; geometric quantities remain omitted.
    /// </summary>
    internal static void ApplyRoomParams(RevitFileInfo info, IReadOnlyDictionary<int, Element>? byId = null, Action<Element>? archiveParameters = null)
    {
        byId ??= IndexElements(info.Elements, keepLast: true);

        foreach (var e in info.Elements)
        {
            if (e.CategoryId != -2000160) continue; // OST_Rooms
            var existing = new HashSet<int>();
            int phase = -1;
            foreach (var p in e.ReadParameters)
            {
                existing.Add(p.Id);
                if (p.Id == -1012100 && p.Value is int ph) phase = ph; // PHASE_CREATED (if present)
            }
            void Add(int id, string name, StorageType st, object val)
            {
                if (!existing.Contains(id)) e.Parameters.Add(BipHelpers.MakeBipParam(id, name, st, val));
            }

            if (!string.IsNullOrEmpty(e.Name))
                Add(-1006900, "ROOM_NAME", StorageType.String, e.Name);
            if (SolidQuantities.RoomPlanArea(e.SerializedSpaceBoundary) is double floorArea && floorArea > 1e-9)
                Add(-1006902, "ROOM_AREA", StorageType.Double, floorArea);

            // Level (OST_Levels) and phase (OST_Phases) from the room's references.
            int levelId = -1;
            if (e.ReadReferences != null)
                foreach (var r in e.ReadReferences)
                {
                    if (!byId.TryGetValue(r, out var re)) continue;
                    if (levelId < 0 && re.CategoryId == -2000240) levelId = r;
                    if (phase < 0 && re.CategoryId == -2000112) phase = r;
                }
            if (levelId <= 0 && e.ReadParameters.FirstOrDefault(p => p.Id is -1001952 or -1002062 && p.Value is int id && id > 0)?.Value is int paramLevelId)
                levelId = paramLevelId;
            if (levelId > 0)
            {
                Add(-1006916, "ROOM_LEVEL_ID", StorageType.ElementId, levelId);
                Add(-1006922, "ROOM_UPPER_LEVEL", StorageType.ElementId, levelId);
            }
            // The room's own record keeps its phase even when no reference resolves it: a phase
            // of id 0 has no element row to resolve against, and a room of a schema-read file
            // carries no phase reference at all.
            int roomPhase = phase > 0 ? phase
                : e.SerializedRoomPhaseId is int serializedPhase && serializedPhase >= 0 ? serializedPhase : -1;
            if (roomPhase >= 0)
            {
                // a -1 of another storage type is no value the file stores for the phase
                if (e.ReadByOwnSchema && e.Parameters.FirstOrDefault(p => p.Id == -1012113) is { Value: -1, StorageType: not StorageType.ElementId } unsetPhase)
                { e.Parameters.Remove(unsetPhase); existing.Remove(-1012113); }
                Add(-1012113, "ROOM_PHASE", StorageType.ElementId, roomPhase);
                Add(-1012112, "ROOM_PHASE_ID", StorageType.ElementId, roomPhase);
            }
            archiveParameters?.Invoke(e);
            // ROOM_VOLUME / ROOM_PERIMETER / ROOM_HEIGHT are deliberately not emitted:
            // volume/perimeter/height are computed by Revit at runtime and are not persisted
            // anywhere in the file.
        }
    }

    /// <summary>
    /// View categories that carry VIEWER_SHEET_NUMBER in the Revit API (plans, sections,
    /// elevations, schedules, viewports, sheets, legends...).
    /// </summary>
    private static readonly HashSet<int> ViewCategories =
        [-2000279, -2000278, -2000500, -2000515, -2000538, -2000573, -2009609, -2003100];

    /// <summary>
    /// Sheet / placement parameters. Sheets (OST_Sheets, -2003100) with decoded 0x03E3 info get
    /// SHEET_NUMBER + SHEET_ISSUE_DATE.
    /// </summary>
    private static void ApplySheetParams(RevitFileInfo info, ParsingState? state, IReadOnlyDictionary<int, Element> byId)
    {
        if (state == null) return;
        var archiveParameters = state.ArchiveSceneParameters;

        void Add(Element e, int id, string name, object val)
        {
            if (e.ReadParameters.Any(parameter => parameter.Id == id))
            {
                // A file read by its own schema creates the parameters its category has before this runs, with no value yet: they take the number
                if (state.ReadsOwnLayout) FillPlaceholder(e, id, StorageType.String, val);
                return;
            }
            e.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.String, val));
        }

        // 1. Sheets: number + issue date; the sheet's own "placement" is its number.
        var sheetNumbers = new Dictionary<int, string>();
        // The number a sheet stores comes before the one found in its block, which can only be a short ASCII string.
        if (state.ReadsOwnLayout)
            foreach (var e in info.Elements)
                if (e.CategoryId == -2003100 && e.ParameterById(-1007401)?.Value is string stored && !string.IsNullOrWhiteSpace(stored))
                    sheetNumbers[e.Id] = stored;
        foreach (var (eid, si) in state.SheetInfo)
        {
            if (!byId.TryGetValue((int)eid, out var e) || e.CategoryId != -2003100) continue;
            sheetNumbers.TryAdd(e.Id, si.Number);
            Add(e, -1007401, "SHEET_NUMBER", si.Number);
            if (!string.IsNullOrEmpty(si.IssueDate))
                Add(e, -1006322, "SHEET_ISSUE_DATE", si.IssueDate);
            Add(e, -1006601, "VIEWER_SHEET_NUMBER", sheetNumbers[e.Id]);
            archiveParameters?.Invoke(e);
        }

        var placed = new HashSet<int>();
        // Read by its own schema a viewport stores its sheet and its view, so these links go before the references below: the view it shows
        // stands on the sheet, not every view it refers to.
        var linkedViewports = new HashSet<int>();
        if (state.ReadsOwnLayout)
        {
            foreach (var (id, number) in sheetNumbers)
                if (!state.SheetInfo.ContainsKey((uint)id)) Place(byId[id], number);
            var numberOfView = new Dictionary<uint, string>();
            foreach (var e in info.Elements)
            {
                if (!IsViewport(e, state)) continue;
                var (stored, view) = ViewLinkOfViewport(e, state);
                e.ViewportViewLink = (int?)view;
                // A stored empty link, to the view or to the sheet, is an answer as well: the references do not overrule it.
                if (stored || e.SerializedOwnerDbViewId is <= 0) linkedViewports.Add(e.Id);
                // A viewport can store no view and stand on a sheet all the same.
                if (SheetOfViewport(e, view) is not int sheet || !sheetNumbers.TryGetValue(sheet, out var number)) continue;
                Place(e, number);
                // A view on several sheets (a legend) reports the first of them.
                if (view is <= int.MaxValue and uint shownId && byId.TryGetValue((int)shownId, out var shown) && shown.CategoryId != -2003100
                    && numberOfView.TryAdd(shownId, number)) Place(shown, number);
            }
            if (numberOfView.Count > 0)
                foreach (var e in info.Elements)
                    if (e.CategoryId is int c && c != -2003100 && ViewCategories.Contains(c) && !placed.Contains(e.Id)
                        && ViewOf(e, state) is uint view && numberOfView.TryGetValue(view, out var number)) Place(e, number);
        }

        void Place(Element e, string number)
        {
            placed.Add(e.Id);
            Add(e, -1006601, "VIEWER_SHEET_NUMBER", number);
            archiveParameters?.Invoke(e);
        }

        // The owner a viewport stores is its sheet, also where that is none or no sheet with a known number: no reference gives it another.
        bool StoresOwner(Element e) => state.ReadsOwnLayout && e.SerializedOwnerDbViewId != null && IsViewport(e, state);

        // The sheet that owns the viewport; without a stored owner the one it refers to. Every view has a viewport, also a sheet, which is
        // not placed on itself.
        int? SheetOfViewport(Element viewport, uint? view)
        {
            if (viewport.SerializedOwnerDbViewId is int owner) return owner > 0 && owner != view ? owner : null;
            foreach (int r in view == null ? [] : viewport.ReadReferences ?? [])
                if (r != view && sheetNumbers.ContainsKey(r)) return r;
            return null;
        }

        // 2. Views referenced directly BY a sheet are placed on it (e.g. ImageViews).
        foreach (var e in info.Elements)
        {
            if (e.CategoryId != -2003100 || e.ReadReferences == null) continue;
            sheetNumbers.TryGetValue(e.Id, out var num);
            foreach (var r in e.ReadReferences)
                if (r != e.Id && byId.TryGetValue(r, out var re)
                    && re.CategoryId is int rc && ViewCategories.Contains(rc) && rc != -2003100 && !StoresOwner(re))
                {
                    // a sheet whose number is not known leaves the view as unplaced, as before the schema read
                    if (num != null || !state.ReadsOwnLayout) placed.Add(r);
                    if (num != null)
                    {
                        Add(re, -1006601, "VIEWER_SHEET_NUMBER", num);
                        archiveParameters?.Invoke(re);
                    }
                }
        }

        // 3. Viewports -> sheet number; views shown by the viewport inherit it.
        foreach (var e in info.Elements)
        {
            if (e.CategoryId != -2000515 || e.ReadReferences == null || linkedViewports.Contains(e.Id)) continue; // OST_Viewports
            string? num = null;
            if (StoresOwner(e)) num = sheetNumbers.GetValueOrDefault(e.SerializedOwnerDbViewId!.Value);
            else
                foreach (var r in e.ReadReferences)
                    if (sheetNumbers.TryGetValue(r, out var n)) { num = n; break; }
            foreach (var r in e.ReadReferences)
                if (r != e.Id && byId.TryGetValue(r, out var re)
                    && re.CategoryId is int rc && ViewCategories.Contains(rc) && rc != -2003100 && !StoresOwner(re))
                {
                    if (num != null || !state.ReadsOwnLayout) placed.Add(r);
                    if (num != null)
                    {
                        Add(re, -1006601, "VIEWER_SHEET_NUMBER", num);
                        archiveParameters?.Invoke(re);
                    }
                }
            if (num != null)
            {
                Add(e, -1006601, "VIEWER_SHEET_NUMBER", num);
                archiveParameters?.Invoke(e);
            }
            if (num != null || !state.ReadsOwnLayout) placed.Add(e.Id);
        }

        // 4.
        foreach (var e in info.Elements)
        {
            if (e.CategoryId is not int c || !ViewCategories.Contains(c)) continue;
            if (c is -2003100 or -2000515 || placed.Contains(e.Id)) continue;
            Add(e, -1006601, "VIEWER_SHEET_NUMBER", "---");
            Add(e, -1006602, "VIEWER_DETAIL_NUMBER", "-");
            archiveParameters?.Invoke(e);
        }

        // 5. VIEW_NAME from the name-field signature in the view's own block; viewports report the
        // name of the view they display (first view-cat ref with a name).
        foreach (var e in info.Elements)
        {
            if (e.CategoryId is not int c) continue;
            // Read by its own schema a viewport has the category of viewports, not that of their labels, and the name of its type.
            bool viewport = c == -2000510 && state.ReadsOwnLayout;
            if (!viewport && !ViewCategories.Contains(c)) continue;
            string? nm = null;
            if (!viewport && state.ViewNames.TryGetValue((uint)e.Id, out var own)) nm = own;
            else if (c == -2000515 && e.ReadReferences != null)
            {
                foreach (var r in e.ReadReferences)
                    if (state.ViewNames.TryGetValue((uint)r, out var shown)
                        && byId.TryGetValue(r, out var re) && re.CategoryId is int rc
                        && ViewCategories.Contains(rc) && rc != -2003100) // not the sheet itself
                    { nm = re.StoredViewName ?? shown; break; }
            }
            // The string of a block and the order of the references are guesses: the view a viewport stores and the name the file stores for
            // a view come before them.
            bool isViewport = state.ReadsOwnLayout && IsViewport(e, state);
            var (storesLink, shownView) = isViewport ? ViewLinkOfViewport(e, state) : (false, null);
            if (storesLink && shownView == null) nm = null;
            else if (state.ReadsOwnLayout && (shownView ?? (nm != null ? ViewOf(e, state) : null)) is uint view)
                nm = NameOfView(view, state) ?? (StoresBlankViewName(view, state) ? null : state.ViewNames.GetValueOrDefault(view));
            if (isViewport)
            {
                // A viewport has the name of its type. One without a named type is called like its view, as a viewer is, whatever name another
                // source has for it; a string found in the block of the view is a guess and gives VIEW_NAME alone, as in the JSON. The type is
                // asked, because not every read has passed its name on by now.
                string? typeName = e.TypeId > 0 && byId.GetValueOrDefault(e.TypeId) is { NativeIsSymbol: not false } type
                    && !string.IsNullOrWhiteSpace(type.Name) ? type.Name : null;
                e.StandsForAView = typeName == null;
                e.StoredViewName = typeName == null && shownView is uint named ? NameOfView(named, state) : null;
                e.Name = typeName ?? e.StoredViewName;
            }
            if (nm == null) continue;
            Add(e, -1005112, "VIEW_NAME", nm);
            if (!isViewport) e.Name = nm;
            archiveParameters?.Invoke(e);
        }
    }

    /// <summary>The plane of a view decoded from its own block: origin and the three axes.</summary>
    private static void ApplyViewPlanes(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.ViewPlanes.Count == 0 && state.SchemaViewPlanes.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (!state.SchemaViewPlanes.TryGetValue((uint)element.Id, out var plane)
                && !state.ViewPlanes.TryGetValue((uint)element.Id, out plane)) continue;
            element.ViewOrigin = plane.Origin;
            element.ViewHorizontalDirection = plane.Horiz;
            element.ViewVerticalDirection = plane.Vert;
            element.ViewDirection = plane.ViewDir;
        }
    }

    /// <summary>The view scale of a viewport, from its own record.</summary>
    private static void ApplyViewportScales(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.ViewportScales.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (state.ViewportScales.TryGetValue((uint)element.Id, out int scale))
                element.ViewportScale = scale;
        }
    }

    /// <summary>The pixel size of an image symbol, from its own block.</summary>
    private static void ApplyImageSizes(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.ImageSizes.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (!state.ImageSizes.TryGetValue((uint)element.Id, out var size)) continue;
            element.ImageWidth = size.Width;
            element.ImageHeight = size.Height;
        }
    }

    /// <summary>The view a viewport displays and the offset of that view on the sheet, from the 0x07C6 blocks.</summary>
    private static void ApplyViewports(RevitFileInfo info, ParsingState? state)
    {
        if (state == null) return;
        info.GraphicalColumnSchedules = state.GraphicalColumnSchedules;
        info.GraphicalColumnPlacements = state.GraphicalColumnPlacements;
        if (state.ViewportPlacements.Count == 0 && state.GraphicalColumnPlacements is not { Count: > 0 }) return;
        foreach (var element in info.Elements)
        {
            if (state.GraphicalColumnPlacements?.GetValueOrDefault(element.Id) is { } graphical)
            {
                element.ViewportViewId = graphical.ViewId;
                element.ViewportOffset = graphical.Offset;
                element.ViewportLabelOrigin = graphical.LabelOrigin;
                element.ViewportLabelLength = graphical.LabelLength;
                continue;
            }
            if (!state.ViewportPlacements.TryGetValue((uint)element.Id, out var placement)) continue;
            element.ViewportViewId = placement.ViewId;
            element.ViewportOffset = [placement.X, placement.Y, placement.Z];
            if (state.ViewportLabels.TryGetValue((uint)element.Id, out var label))
            {
                element.ViewportLabelOrigin = label.Origin;
                element.ViewportLabelLength = label.Length;
            }
        }
    }

    /// <summary>The crop frame of every view whose viewer record held a bounded space: the viewer's crop box joined
    /// to its view through the viewed element id stored after the box. Sides whose bound is inactive fall back to
    /// ±10000 feet (rvt-prt's NO_CROP); a rectangle reaching there counts as off and keeps drawing the whole model,
    /// as does a crop region switched off with live bounds (the flags word is not decoded yet). A view without a
    /// crop frame keeps drawing the whole model in its viewport, as before.</summary>
    internal static void ApplyViewCrops(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || (state.ViewCropBlocks.Count == 0 && state.FramedViewCrops.Count == 0 && state.SectionViews.Count == 0)) return;
        var views = new Dictionary<int, Element>(info.Elements.Count);
        foreach (var e in info.Elements)
        {
            views[e.Id] = e;
            e.SectionDisplay = state.SectionDisplays?.GetValueOrDefault((uint)e.Id);
        }
        // The scan of the chunks can take text before a box for the header of its block. In a file read by its own schema a viewer
        // the file does not have goes last: the first box of a view is kept, and so are the settings of its viewer.
        foreach (var (viewerId, crop) in state.ViewCropBlocks.Concat(state.FramedViewCrops)
            .OrderBy(entry => state.ReadsOwnLayout && !views.ContainsKey((int)entry.Key)))
        {
            if (state.SectionViews.GetValueOrDefault(viewerId).Viewdata?.ReferencedViewId != null) continue;
            // The stored viewed id is kept only when it names a real view: a wrong read offset degrades to no crop.
            if (!views.TryGetValue(crop.RawViewId, out var view) || view.ViewCrop != null) continue;
            double x0 = crop.BoundActive[1] ? crop.Offsets[1] : -10000;
            double y0 = crop.BoundActive[3] ? crop.Offsets[3] : -10000;
            double x1 = crop.BoundActive[0] ? crop.Offsets[0] : 10000;
            double y1 = crop.BoundActive[2] ? crop.Offsets[2] : 10000;
            bool active = x0 > -10000 && y0 > -10000 && x1 < 10000 && y1 < 10000;
            // Far clipping, checked against Revit on elevation, section and detail views only: 1 clips with a line
            // and 2 without one. A stored 0 or -1 leaves it to the far side of the box: with that side active the
            // view clips without a line, with it off the view does not clip. A view that stores no mode does not clip.
            int farClipping = view.RootClassName == "DBViewSection"
                && state.NativeParams.TryGetValue((uint)view.Id, out var viewFields)
                && viewFields.Fields.TryGetValue("108:m_backClipping", out int storedClipping)
                ? storedClipping is 0 or -1 ? crop.BoundActive[4] ? 2 : 0 : storedClipping : 0;
            view.ViewCrop = new ViewCropFrame(
                crop.Origin[0], crop.Origin[1], crop.Origin[2],
                crop.Basis[0], crop.Basis[1], crop.Basis[2],
                x0, y0, x1, y1, active)
            {
                FarClip = farClipping is 1 or 2 ? crop.Offsets[4] : null,
                FarClipLine = farClipping == 1,
                NearClip = crop.Offsets.Length > 5 && crop.Offsets[5] < -1e-6 ? crop.Offsets[5] : null,
            };
            if (view.RootClassName == "DBView3d"
                && state.NativeParams.TryGetValue(viewerId, out var camera)
                && camera.Fields.GetValueOrDefault("621:m_projMethodType") == 1
                && camera.Fields.GetValueOrDefault("4122:m_modelClipBoxId") is > 0 and int boxId
                && state.NativeParams.TryGetValue((uint)boxId, out var box)
                && box.Fields.GetValueOrDefault("2505:m_viewer3dId") == viewerId)
            {
                view.OrthographicModelBounds = box.ModelClipBox;
                view.HasSavedOrthographicProjection = box.ModelClipBoxEnabled == false || box.ModelClipBox != null;
                view.OrthographicDisplay = state.ThreeDimensionalDisplay.GetValueOrDefault((uint)view.Id);
                // The sun of a lighting setting that follows the camera: its angles are relative to the view direction.
                if (view.OrthographicDisplay is { Lighting: { SunAndShadowSettingsId: > 0 and <= int.MaxValue and long sunId } lighting } saved
                    && state.NativeParams.TryGetValue((uint)sunId, out var sun)
                    && sun.Fields.GetValueOrDefault("m_ownerDBViewId") == view.Id
                    && sun.Fields.GetValueOrDefault("3878:m_type") == 3
                    && sun.Fields.GetValueOrDefault("3878:m_bRelativeToView", -1) == 1
                    && sun.DoubleFields.TryGetValue("3878:m_dAzimuth", out double azimuth)
                    && sun.DoubleFields.TryGetValue("3878:m_dAltitude", out double altitude)
                    && double.IsFinite(azimuth) && double.IsFinite(altitude))
                    view.OrthographicDisplay = saved with { Lighting = lighting with { ViewRelativeSun = (azimuth, altitude) } };
            }
            if (view.OrthographicModelBounds != null
                && state.NativeParams.TryGetValue((uint)view.Id, out var display)
                && display.Fields.GetValueOrDefault("4106:m_sunAndShadowSettingsId") is > 0 and int studyId
                && state.NativeParams.TryGetValue((uint)studyId, out var study)
                && study.Fields.GetValueOrDefault("m_ownerDBViewId") == view.Id
                && study.Fields.GetValueOrDefault("3878:m_type") == 2
                && study.Fields.GetValueOrDefault("3878:m_bGroundPlane") == 1
                && study.Fields.GetValueOrDefault("3878:m_sunriseToSunset", -1) == 0
                && study.Fields.GetValueOrDefault("3878:m_sunPathSize") is >= 100 and <= 500 and int size
                && study.Fields.GetValueOrDefault("3878:m_idLevel") is > 0 and int level
                && study.SunStudyOutline is { } outline)
            {
                int annotation = study.Fields.GetValueOrDefault("3878:m_idAnnotation");
                if (!views.TryGetValue(annotation, out var sunAnnotation)
                    || sunAnnotation.RootClassName != "SunAnnotationElem" || sunAnnotation.OwnerViewId != view.Id)
                    annotation = 0;
                int shadowIntensity = display.Fields.GetValueOrDefault("4107:m_lighting") == 1
                    && display.Fields.GetValueOrDefault("4110:m_castShadows") == 1
                    && display.Fields.GetValueOrDefault("4106:m_shadowIntensity") is > 0 and <= 100 and int intensity
                    ? intensity : 0;
                int? sunlightIntensity = display.Fields.GetValueOrDefault("4107:m_lighting") == 1
                    && display.Fields.GetValueOrDefault("4108:m_surfaces") == 4
                    && display.Fields.GetValueOrDefault("4106:m_ambientLightIntensity", -1) == 0
                    && display.Fields.GetValueOrDefault("4106:m_sunlightIntensity", -1) is >= 0 and <= 100 and int sunlight
                    ? sunlight : null;
                view.SolarStudy = new(outline, size, level, annotation,
                    unchecked((uint)study.Fields.GetValueOrDefault("3878:m_startDateTime")),
                    unchecked((uint)study.Fields.GetValueOrDefault("3878:m_endDateTime")),
                    study.Fields.GetValueOrDefault("3878:m_eSunStudyTimeInterval", -1),
                    study.DoubleFields.GetValueOrDefault("3878:m_activeFrame"), shadowIntensity,
                    display.Fields.GetValueOrDefault("4108:m_bShowSurfacePatterns") == 1,
                    display.Fields.GetValueOrDefault("4108:m_edges") == 1, sunlightIntensity);
            }
            if (state.NativeParams.TryGetValue(viewerId, out var viewer)
                && viewer.Fields.TryGetValue("621:m_bAnnotationCropActive", out int annotationActive)
                && annotationActive is 0 or 1)
            {
                view.ViewAnnotationCropActive = annotationActive == 1;
                if (annotationActive == 1
                    && viewer.DoubleFields.TryGetValue("334:m_leftRightTopBottomOffsets@0", out double left)
                    && viewer.DoubleFields.TryGetValue("334:m_leftRightTopBottomOffsets@1", out double right)
                    && viewer.DoubleFields.TryGetValue("334:m_leftRightTopBottomOffsets@2", out double top)
                    && viewer.DoubleFields.TryGetValue("334:m_leftRightTopBottomOffsets@3", out double bottom)
                    && left is >= 0 and < 100 && right is >= 0 and < 100
                    && top is >= 0 and < 100 && bottom is >= 0 and < 100)
                    view.ViewAnnotationCrop = (left, right, top, bottom);
            }
            if (state.SectionViews.TryGetValue(viewerId, out var section))
            {
                view.ViewAnnotationCrop ??= section.Viewdata?.AnnotationCrop;
                if (section.Viewdata is { CalloutHead: { } head } data)
                    view.SectionCallout = (data.ParentViewId, head, data.CalloutElbow);
            }
        }
        foreach (var (markerId, section) in state.SectionViews)
            if (section.Viewdata is { ReferencedViewId: int target, ParentViewId: > 0 and int parent,
                    ReferenceBoundary: { } boundary, CalloutHead: { } head } data
                && views.TryGetValue((int)markerId, out var marker) && marker.OwnerViewId == parent
                && views.ContainsKey(parent) && views.ContainsKey(target))
                marker.ReferenceCallout = (parent, target, boundary, head, data.CalloutElbow);
    }

    /// <summary>Plain text and position of the text notes decoded from their 0x0F83 blocks.</summary>
    private static void ApplyTextNotes(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.TextNotes.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (!state.TextNotes.TryGetValue((uint)element.Id, out var note)) continue;
            element.Text = note.Text;
            element.TextPosition = [note.X, note.Y, 0];
            element.TextFontSizePoints = note.FontSizePoints;
        }
    }

    private static bool IsCurtainMember(int? categoryId) => categoryId is -2000170 or -2000171;

    /// <summary>Computed area/volume for curtain-wall members.</summary>
    internal static void AddCurtainQuantities(RevitFileInfo info, Action<Element>? archiveParameters)
    {
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            if (!IsCurtainMember(e.CategoryId)) continue;
            bool panel = e.CategoryId == -2000170;
            var shell = SolidQuantities.OfSingleClosedShell(e.Geometry);
            if (shell is null && GeometryBox(e) is not { Length: 6 }) continue;

            void Add(int id, string name, double val)
            {
                if (val > 1e-9)
                    AddGeometryDefault(e, archiveParameters, id, name, StorageType.Double, val);
            }

            if (shell is { } exact)
            {
                Add(-1012805, "HOST_AREA_COMPUTED", panel ? exact.LargestFaceArea : exact.SurfaceArea / 2);
                Add(-1012806, "HOST_VOLUME_COMPUTED", exact.Volume);
                continue;
            }

            var bb = GeometryBox(e)!;
            double[] dims = [bb[3] - bb[0], bb[4] - bb[1], bb[5] - bb[2]];
            Array.Sort(dims);
            double w = dims[0], d = dims[1], len = dims[2];
            if (len <= 1e-6) continue;

            if (panel) // must actually be a thin slab
            {
                if (w <= 0.15 * d) // else angled/cubic bbox - formula would be garbage
                {
                    Add(-1012805, "HOST_AREA_COMPUTED", d * len);
                    Add(-1012806, "HOST_VOLUME_COMPUTED", w * d * len);
                }
            }
            else if (len >= 2 * d) // mullion: must actually be an elongated bar, else corner/angled member - bbox length is a diagonal
            {
                Add(-1012805, "HOST_AREA_COMPUTED", (w + d) * len + w * d);
                Add(-1012806, "HOST_VOLUME_COMPUTED", w * d * len);
            }
        }
    }

    // NOTE (known issue): for ROTATED walls the record-body bbox Y pair is not a world bbox (it
    // spans only the wall thickness) while the element's GRep box is correct
    // (Geometry.BoundingBox).

    /// <summary>
    /// The scans for curve blocks also take bytes that only look like the header of one (the owner is then a small number: a phase, a
    /// fill pattern, the table of line weights). A file read by its own schema states the class of the block of each element, and
    /// a block with a curve is one of the class CurveElem.
    /// </summary>
    internal static void DropCurvesOfOtherClasses(ParsingState state)
    {
        if (!state.ReadsOwnLayout) return;
        foreach (var (id, name) in state.NativeRootClassNames)
        {
            if (name == "CurveElem") continue;
            if (state.SketchCurves.Remove(id) && state.IsSketch(id) && !state.DetailCurveStyles.ContainsKey(id)) state.DroppedSketchCurves.Add((int)id);
            state.CurveGeometry.Remove(id);
            state.DetailCurveStyles.Remove(id);
            state.CurveBlockOwners.Remove(id);
        }
    }

    /// <summary>
    /// Detail/model lines: 0x0346 curve blocks whose GStyleElemId is a real line style (not -1).
    /// </summary>
    internal static void ApplyDetailLines(RevitFileInfo info, ParsingState? state)
    {
        if (state == null) return;
        bool applyLineMetadata = state.DetailCurveStyles.Count != 0 || state.CurveBlockOwners.Count != 0;
        if (!applyLineMetadata && state.CurveGeometry.Count == 0) return;
        foreach (var e in info.Elements)
        {
            bool hasGeom = state.CurveGeometry.TryGetValue((uint)e.Id, out var cgeom);
            if (hasGeom && cgeom.GStyle == -1)
                e.DetailCircle = cgeom.Circle;
            if (hasGeom && e.OwnerViewId.HasValue && e.RootClassName == "CurveElem")
                e.NativeModelArc ??= cgeom.Arc;
            if (!applyLineMetadata || e.CategoryId.HasValue) continue; // Sketch profiles keep their category.
            bool hasStyle = state.DetailCurveStyles.TryGetValue((uint)e.Id, out int style);
            // A decoded line style (not -1) marks a detail/model line directly.
            bool isCurveOwner = (state.CurveBlockOwners.Contains((uint)e.Id) || hasGeom)
                                && !state.SketchCurves.ContainsKey((uint)e.Id);
            if (!hasStyle && !isCurveOwner) continue;

            // The CurveElem schema STORES the category (m_categoryId) - authoritative when the
            // deserializer captured it; the -2000051 guess is the fallback.
            int curveCat = -2000051;
            if (state.NativeParams.TryGetValue((uint)e.Id, out var cnp)
                && cnp.Fields.TryGetValue("m_categoryId", out int storedCat)
                && storedCat < -2000000)
                curveCat = storedCat;

            e.CategoryId = curveCat;
            e.Category = BuiltInCategoryNames.Lookup.TryGetValue(curveCat, out var ccn) ? ccn : "OST_Lines";
            var existing = new HashSet<int>(e.ReadParameters.Select(p => p.Id));
            void Add(int id, string name, StorageType st, object val)
            {
                if (!existing.Contains(id)) e.Parameters.Add(BipHelpers.MakeBipParam(id, name, st, val));
            }
            Add(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, curveCat);
            Add(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, curveCat);
            // Line style: the full schema walk (covers arcs) is authoritative; fall back to the
            // GInfoBlob pattern-scan style for lines it didn't reach.
            if (hasGeom && cgeom.GStyle > 0)
                Add(-1006210, "BUILDING_CURVE_GSTYLE", StorageType.ElementId, cgeom.GStyle);
            else if (hasStyle) Add(-1006210, "BUILDING_CURVE_GSTYLE", StorageType.ElementId, style);
            // NOTE: m_detail is NOT the is-detail flag - keep the constant.
            Add(-1004011, "CURVE_IS_DETAIL", StorageType.Integer, 1);
            if (cnp != null && cnp.Fields.TryGetValue("m_showCenterMark", out int cm))
                Add(-1007900, "ARC_CURVE_CNTR_MRK_VISIBLE", StorageType.Integer, cm);
            if (cnp != null && cnp.Fields.TryGetValue("m_sketchPlaneId", out int sp) && sp > 0)
                Add(-1001380, "SKETCH_PLANE_PARAM", StorageType.ElementId, sp);
            // Length: schema walk covers arcs; Location is line-only fallback.
            if (hasGeom && cgeom.Length > 1e-9)
                Add(-1004005, "CURVE_ELEM_LENGTH", StorageType.Double, cgeom.Length);
            else if (e.Location is Model.LocationCurve lc && lc.Length > 1e-9)
                Add(-1004005, "CURVE_ELEM_LENGTH", StorageType.Double, lc.Length);
            // These elements no longer take the no-category default branch - keep the unhosted
            // defaults the export reports for them.
            Add(-1002108, "HOST_ID_PARAM", StorageType.ElementId, -1);
            Add(-1001370, "INSTANCE_OFFSET_POS_PARAM", StorageType.Integer, 0);
        }
    }

    /// <summary>
    /// Categorize otherwise-uncategorized elements from a distinctive block they own (Revit
    /// approach: a block's class identifies the element's category). Currently: the 0x0884
    /// analytical Hub-node block -> OST_AnalyticalNodes.
    /// </summary>
    private static void ApplyBlockSignatureCategories(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.AnalyticalNodeOwners.Count == 0) return;
        foreach (var e in info.Elements)
        {
            if (e.CategoryId.HasValue) continue;
            if (!state.AnalyticalNodeOwners.Contains((uint)e.Id)) continue;
            e.CategoryId = -2009645;
            e.Category = "OST_AnalyticalNodes";
            var existing = new HashSet<int>(e.ReadParameters.Select(p => p.Id));
            if (!existing.Contains(-1140362))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, -2009645));
            if (!existing.Contains(-1140363))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, -2009645));
        }
    }

    /// <summary>Workset id per element, decoded from ElemTable offset-20 (workshared files).</summary>
    private static bool NeedsIntegerUpdate(Parameter parameter, int value, StorageType storage)
        => parameter.Value is not int existing || existing != value || parameter.StorageType != storage
            || parameter.HasNoRevitValue || parameter.HasResolvedZeroElementId;

    private static void ApplyWorksets(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.ElemWorksets.Count == 0) return;
        bool nonWorkshared2027 = state.WideSchema?.Release == 2027 && info.SerializedIsWorkshared == false;
        foreach (var e in ElementsWithParameterEdits(info.Elements, state.ArchiveSceneParameters))
            ApplyWorkset(e, state, nonWorkshared2027);
    }

    private static void ApplyWorkset(Element e, ParsingState state, bool nonWorkshared2027)
    {
        bool hasWorkset = state.ElemWorksets.TryGetValue((uint)e.Id, out uint ws);
        var existing = e.ArchivedWorkset ?? ReadWorksetParameter(e.ReadParameters);
        if (hasWorkset)
        {
            e.WorksetId = (int)ws;
            // In a non-workshared Revit 2027 file, PropertySetElement has a WorksetId but no Workset parameter.
            if (nonWorkshared2027 && e.NativeRootClassName == "PropertySetElement")
            {
                if (existing.Index >= 0) e.Parameters.RemoveAt(existing.Index);
                return;
            }
            // Revit 2027 reports the default local workset as 0 through WorksetId and -1 through the parameter.
            int value = nonWorkshared2027 && ws == 0 ? -1 : (int)ws;
            if (existing.Index < 0)
            {
                if (!e.TryAppendArchivedWorkset(value)) e.Parameters.Add(WorksetParameter(value));
            }
            else if (!existing.HasStoredInteger || existing.Value != value)
            {
                var editable = e.Parameters[existing.Index];
                editable.Value = Parameter.BoxParsedValue(value);
                editable.StorageType = StorageType.Integer;
            }
        }
        else if (existing.Value is int value)
        {
            if (value < 0) e.Parameters.RemoveAt(existing.Index);
            else e.WorksetId = value;
        }

        static Element.WorksetParameter ReadWorksetParameter(IReadOnlyList<Parameter> parameters)
        {
            int index = -1;
            foreach (var parameter in parameters)
            {
                index++;
                if (parameter.Id == -1002053) return Element.WorksetParameter.Read(parameter, index);
            }

            return Element.WorksetParameter.Absent;
        }
    }

    internal static Parameter WorksetParameter(int value) =>
        BipHelpers.MakeBipParam(-1002053, "ELEM_PARTITION_PARAM", StorageType.Integer, value);

    /// <summary>
    /// The model group an element is a member of, from its GroupMembership cell (422:m_groupId).
    /// The cell of a group instance (root class 1322) holds its group type instead.
    /// </summary>
    internal static int? StoredGroupMembership(ushort rootClass, TfBlockDeserializer.NativeParams np)
        => rootClass != 1322 && np.Fields.TryGetValue("422:m_groupId", out int groupId) && groupId > 0 ? groupId : null;

    /// <summary>The MEP hidden-line settings of the document, from its one MEPHiddenLineSettingsElem record (class
    /// 2391). Null when there is no such record or more than one, or when a field is missing or out of range.</summary>
    internal static RevitFileInfo.MepHiddenLineSettings? MepHiddenLineSettings(
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams)
    {
        TfBlockDeserializer.NativeParams? record = null;
        // A store that keeps its records in scratch decodes only the one that can hold the settings.
        IEnumerable<KeyValuePair<uint, TfBlockDeserializer.NativeParams>> candidates =
            nativeParams is NativeParameterStore store ? store.Having(NativeParameterStore.Features.MepHiddenLine) : nativeParams;
        foreach (var (key, value) in candidates)
        {
            if (value.Fields.GetValueOrDefault("m_id") != (int)key || !value.Fields.ContainsKey("2391:m_drawHiddenLine")) continue;
            if (record != null) return null;
            record = value;
        }
        return record != null
            && record.Fields["2391:m_drawHiddenLine"] is (0 or 1) and int draw
            && record.Fields.TryGetValue("2391:m_lineStyleId", out int lineStyle)
            && Gap("2391:m_insideGap") is double insideGap
            && Gap("2391:m_outsideGap") is double outsideGap
            && Gap("2391:m_singleLineGap") is double singleLineGap
            ? new(draw == 1, lineStyle, insideGap, outsideGap, singleLineGap)
            : null;

        double? Gap(string key) => record!.CapturedDoubleFields?.TryGetValue(key, out double gap) == true
            && double.IsFinite(gap) && gap >= 0 ? gap : null;
    }

    /// <summary>
    /// Apply the native parameter stores (schema-deserialized Element m_pParamValueSet* containers)
    /// - the file's authoritative stored params.
    /// </summary>
    private static readonly string[] NativeTypeAttributeFields = ["m_floorAttributesId", "m_roofAttributesId", "m_attrId"];

    internal static void ApplyNativeParams(RevitFileInfo info, ParsingState? state,
        IReadOnlyDictionary<int, Element>? unique = null, bool deferZeroElementIds = false,
        NativeTableEffectsScratch? effectsScratch = null, bool sceneOnly = false)
    {
        if (state == null
            || (state.NativeParams.Count == 0
                && state.NewCurtainWallTypeFunctions.Count == 0
                && state.FamilySymbolFunctions.Count == 0))
            return;
        ApplySerializedCeilingTypeLinks(
            info.Elements, state.NativeParams, state.ElemClassIdx, unique);
        var groupOfMember = new Dictionary<int, int>();
        foreach (var (group, members) in state.GroupMembers.OrderBy(pair => pair.Key))
            foreach (int member in members) groupOfMember.TryAdd(member, (int)group);
        var templateIds = GroupTemplateIds(state);
        bool hasZeroPhase = Parameter.HasZeroProjectPhase(info, state);
        bool hasZeroDimStyle = Parameter.HasZeroDimensionStyle(info, state);
        // Most elements of a class hold the same cell classes, parameter store ids and list fields: one array serves them all.
        var sharedArrays = new SharedArrays();
        // In a file read by its own schema the definition of a parameter names the store of its values: a row of another store is none.
        var definedStorages = state.ReadsOwnLayout ? new System.Collections.Concurrent.ConcurrentDictionary<int, StorageType>() : null;
        bool OtherStore(int pid, StorageType store) => definedStorages != null && pid > 0
            && definedStorages.GetOrAdd(pid, static (id, parsed) => UserParameterCatalog.DefinedStorage(parsed, id), state) is var defined
            && defined != StorageType.None && defined != store;
        // With no host edits or zero-ID resolution before the domain check, an
        // element whose category is final needs no scratch copy of its table edits.
        var earlyDomains = sceneOnly && !state.ReadsOwnLayout && deferZeroElementIds && effectsScratch != null
            && Environment.GetEnvironmentVariable("RVTIO_TRACE_ID") == null
            ? new NativeTableDomains(state.ElemClassIdx) : null;
        var replacedLevelGuesses = info.InferredLevelElevationIds.Count > 0 ? new ConcurrentQueue<int>() : null;
        if (state.ArchiveSceneParameters != null || effectsScratch != null)
            ApplyRange(0, info.Elements.Count);
        else if (info.Elements.Count > 0)
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, info.Elements.Count),
                range => ApplyRange(range.Item1, range.Item2));
        // Keep the shared set read-only while ranges look up inferred levels.
        if (replacedLevelGuesses != null)
            foreach (int id in replacedLevelGuesses)
                info.InferredLevelElevationIds.Remove(id);
        if (!deferZeroElementIds) Parameter.ResolveZeroElementIds(info, state);

        void ApplyRange(int start, int end)
        {
            var byId = new Dictionary<int, Parameter>();
            var nativeFieldRows = new List<int>();
            var nativeFieldValues = new object?[NativeFieldParameters.All.Length];
            var storeIds = new HashSet<int>();
            var rows = new List<NativeTableRow>();
            var originals = new Dictionary<int, NativeTableOriginal>();
            for (int index = start; index < end; index++)
                ApplyElement(info.Elements[index], byId, nativeFieldRows, nativeFieldValues, storeIds, rows, originals);
        }

        void ApplyElement(Element e, Dictionary<int, Parameter> byId, List<int> nativeFieldRows,
            object?[] nativeFieldValues, HashSet<int> storeIds, List<NativeTableRow> rows,
            Dictionary<int, NativeTableOriginal> originals)
        {
            e.SerializedCurtainWallFunction = null;
            if (e.Id > 0 && state.NewCurtainWallTypeFunctions.TryGetValue(
                    (uint)e.Id, out var curtainWallFunction)
                && curtainWallFunction is { BlockCount: 1, Function: >= 0 and <= 5 })
                e.SerializedCurtainWallFunction = curtainWallFunction.Function;
            e.SerializedFamilySymbolFunction = e.Id > 0
                && state.FamilySymbolFunctions.TryGetValue((uint)e.Id, out var symbolFunction)
                && symbolFunction.BlockCount == 1 ? symbolFunction.Function : null;
            e.NativeStoredParameterIds = null;
            e.SerializedWallFlipped = null;
            e.SerializedStairsTypeMinInsideTreadFeet = null;
            e.SerializedStairRunTypeNosingFeet = null;
            e.IsGroupTemplate = templateIds.Contains(e.Id);
            e.SerializedRoomId = null;
            e.SerializedElectricalPanel = null;
            e.SerializedAreaScheme = null;
            e.SerializedRoomIsLocationless = null;
            e.NativePrimaryDesignOptionId = null;
            e.NativeDesignOptionSetId = null;
            e.NativeDesignOptionName = null;
            e.SerializedGroupId = groupOfMember.TryGetValue(e.Id, out int owningGroup) ? owningGroup : null;
            e.NativeRecordClass = state.ElemClassIdx.TryGetValue((uint)e.Id, out ushort recordClass) ? recordClass : null;
            e.ReadByOwnSchema = state.ReadsOwnLayout;
            if (!state.NativeParams.TryGetValue((uint)e.Id, out var np)) return;
            rows.Clear();
            originals.Clear();
            if (e.NativeTableAddedParams is { } pending)
            {
                rows.AddRange(pending);
                foreach (var row in pending)
                    if (row.Original != default) originals.Add(row.ParamId, row.Original);
            }
            IReadOnlyDictionary<string, double> doubleFields = np.CapturedDoubleFields
                ?? (IReadOnlyDictionary<string, double>)FrozenDictionary<string, double>.Empty;
            IReadOnlyDictionary<string, string> stringFields = np.CapturedStringFields
                ?? (IReadOnlyDictionary<string, string>)FrozenDictionary<string, string>.Empty;
            if (np.Fields.TryGetValue("3471:m_bIsLocationless", out int locationless))
                e.SerializedRoomIsLocationless = locationless != 0;
            e.DetailBreak = np.DetailBreak;
            if (np.Fields.GetValueOrDefault("1861:m_sketchId") is > 0 and var sketchId
                && state.FilledRegionSketches.GetValueOrDefault((uint)sketchId) is { } sketch && sketch.OwnerId == e.Id)
                e.FilledRegionSketch = sketch;
            if (np.Fields.TryGetValue("1862:m_background", out int background)
                && np.Fields.TryGetValue("1862:m_fillPatternElemId", out int foregroundId)
                && np.Fields.TryGetValue("1862:m_backgroundPatternElemId", out int backgroundId)
                && np.Fields.TryGetValue("625:m_categoryId", out int regionCategoryId))
                e.FilledRegionStyle = (foregroundId, backgroundId,
                    np.Fields.GetValueOrDefault("1862:m_backgroundPatternColor"), regionCategoryId, background == 0);
            e.SitePropertyCurve = np.SitePropertyCurve;
            e.SitePropertyArcCenter = np.SitePropertyArcCenter;
            e.SerializedPhaseStatusPresentation = np.PhaseStatusPresentation;
            if (doubleFields.TryGetValue("2202:m_widthInFeet", out double imageWidth)
                && doubleFields.TryGetValue("2202:m_heightInFeet", out double imageHeight)
                && imageWidth is > 0 and < 100 && imageHeight is > 0 and < 100)
                e.ImagePaperSize = (imageWidth, imageHeight);
            if (np.Fields.TryGetValue("2202:m_idImageHolder", out int imageHolderId) && imageHolderId > 0)
                e.ImageHolderId = imageHolderId;
            if (doubleFields.TryGetValue("2197:m_dWidthScale", out double imageWidthScale)
                && doubleFields.TryGetValue("2197:m_dHeightScale", out double imageHeightScale)
                && imageWidthScale is > 0 and < 100 && imageHeightScale is > 0 and < 100)
                e.ImageInstanceScale = (imageWidthScale, imageHeightScale);
            if (np.Fields.TryGetValue("689:m_idSchemeCategory", out int legendCategory)
                && legendCategory == (int)RvtIO.BuiltIns.BuiltInCategory.OST_Rooms
                && doubleFields.TryGetValue("689:m_origin@0", out double legendX)
                && doubleFields.TryGetValue("689:m_origin@1", out double legendY)
                && double.IsFinite(legendX) && double.IsFinite(legendY))
                e.RoomLegendOrigin = (legendX, legendY);
            if (doubleFields.TryGetValue("697:m_swatchWidth", out double swatchWidth)
                && doubleFields.TryGetValue("697:m_swatchHeight", out double swatchHeight)
                && swatchWidth is > 0 and < 1 && swatchHeight is > 0 and < 1)
                e.ColorLegendSwatch = (swatchWidth, swatchHeight);
            if (e.CategoryId == (int)RvtIO.BuiltIns.BuiltInCategory.OST_InsulationLines
                && doubleFields.TryGetValue("2239:m_width", out double insulationWidth)
                && doubleFields.TryGetValue("2239:m_scale", out double insulationScale)
                && np.Fields.TryGetValue("2239:m_mirrored", out int mirrored)
                && insulationWidth is > 0 and < 100 && insulationScale is > 0 and < 100
                && mirrored is 0 or 1)
                e.DetailInsulation = (insulationWidth, insulationScale, mirrored == 1);
            if (stringFields.TryGetValue("388:m_areaElemName", out string? areaSchemeName)
                && stringFields.TryGetValue("388:m_areaElemDescription", out string? areaSchemeDescription))
                e.SerializedAreaScheme = (areaSchemeName, areaSchemeDescription);
            // GroupMembership.m_groupId of a group instance (root class 1322) is its group TYPE
            // (the Type parameter, see NativeTypePointers), not a group it is a member of: the type
            // would be exported as a group holding the instances.
            if (e.SerializedGroupId == null && StoredGroupMembership(recordClass, np) is int groupId)
                e.SerializedGroupId = groupId;
            // A scene read of the source records has no member list of the group: the member itself names it.
            if (e.SerializedGroupId is int namedGroup && templateIds.Contains(namedGroup))
                e.IsGroupTemplate = true;
            if (np.Fields.TryGetValue("1080:m_mainDesignOption", out int primaryOption)) e.NativePrimaryDesignOptionId = primaryOption;
            if (np.Fields.TryGetValue("1074:m_DesignOptionSetId", out int optionSet)) e.NativeDesignOptionSetId = optionSet;
            if (stringFields.TryGetValue("1080:m_strName", out string? setName) || stringFields.TryGetValue("1074:m_strName", out setName))
                e.NativeDesignOptionName = setName;
            if (np.Fields.TryGetValue("1286:m_idRoom", out int roomId))
                e.SerializedRoomId = roomId;
            if ((Compact.CompactHeaderCategory.Of(e) ?? e.CategoryId) == -2001040
                && np.Fields.TryGetValue("1285:m_eCircuitNumberingOption", out int numbering)
                && doubleFields.TryGetValue("1285:m_dApparentLoad", out double apparent)
                && doubleFields.TryGetValue("1285:m_dDemandLoad", out double demand)
                && doubleFields.TryGetValue("1285:m_dApparentCurrent", out double apparentCurrent)
                && doubleFields.TryGetValue("1285:m_dDemandCurrent", out double demandCurrent))
                e.SerializedElectricalPanel = new(numbering, apparent, demand, apparentCurrent, demandCurrent);
            if (doubleFields.TryGetValue("3742:m_minTreadWidthOnInsideBoundary", out double insideTread) && double.IsFinite(insideTread))
                e.SerializedStairsTypeMinInsideTreadFeet = insideTread;
            if (doubleFields.TryGetValue("3718:m_nosingLength", out double nosing) && double.IsFinite(nosing))
                e.SerializedStairRunTypeNosingFeet = nosing;
            CaptureStairTypeFacts(e, np.Fields, doubleFields);
            if (np.Fields.TryGetValue("1262:m_profileId", out int sweepProfile))
                e.SerializedSweepType = (sweepProfile, np.Fields.GetValueOrDefault("106:m_renderStyleId"));
            if (e.CategoryId == -2000011 && np.Fields.TryGetValue("362:m_isFlipped", out int wallFlipped))
                e.SerializedWallFlipped = wallFlipped != 0;
            byId.Clear();
            // Metadata-only records can leave an archived parameter list untouched.
            bool indexed = false;
            void EnsureParameterIndex()
            {
                if (indexed) return;
                foreach (var parameter in CollectionsMarshal.AsSpan(e.Parameters))
                    byId.TryAdd(parameter.Id, parameter);
                indexed = true;
            }

            if (stringFields.TryGetValue("1773:m_omniClassCode", out string? omniClassCode) && omniClassCode.Length > 0)
                e.FamilyOmniClassCode = omniClassCode;
            if (stringFields.TryGetValue("1773:m_structuralCodeName", out string? codeName) && codeName.Length > 0)
                e.FamilyStructuralCodeName = codeName;
            e.ExtensibleStorage = np.ExtensibleStorage;
            // The scene projection consumes the parameter values, but has no use for the
            // source lists, room rules and store provenance used by document exports.
            if (!sceneOnly)
            {
                e.NativeParameterStoresComplete = np.RootParameterStoresComplete;
                e.NativeCellListTag = np.Fields.TryGetValue("37:m_cellList", out int cellListTag) ? cellListTag : null;
                e.NativeCellClasses = np.CellClasses is { } cellClasses ? sharedArrays.Share(cellClasses) : null;
                e.NativeTailWalkComplete = np.TailWalkComplete;
                if (np.PartDividedElementIds is { } dividedByMaker) e.PartDividedElementIds = dividedByMaker.ToArray();
                if (np.NamedParams.Count > 0)
                    e.NativeNamedParameters = np.NamedParams.Where(named => named.ParamId < 0).Select(named => (named.ParamId, named.Instance)).ToArray();
                // the two element-base keys are only kept for family instances (they exist in every
                // record)
                bool familyInstanceRecord = np.Fields.ContainsKey("1794:m_masterSymbolId");
                nativeFieldRows.Clear();
                List<KeyValuePair<string, int>>? extraHosts = null, explicitHosts = null;
                const string extraHostPrefix = "m_extraHostIds@", explicitHostPrefix = "m_explicitHostIds@";
                foreach (var field in np.Fields)
                {
                    if (NativeListFieldValues.TryGetOrdinal(field.Key, out int ordinal)
                        && (familyInstanceRecord || !field.Key.StartsWith("37:", StringComparison.Ordinal)))
                        nativeFieldRows.Add(ordinal);
                    else if (field.Key.StartsWith("m_e", StringComparison.Ordinal))
                    {
                        if (field.Key.StartsWith(extraHostPrefix, StringComparison.Ordinal)) (extraHosts ??= new()).Add(field);
                        else if (field.Key.StartsWith(explicitHostPrefix, StringComparison.Ordinal)) (explicitHosts ??= new()).Add(field);
                    }
                }
                if (nativeFieldRows.Count > 0)
                {
                    var listFields = nativeFieldRows.Select(ordinal => TfBlockDeserializer.ListFactFieldKeys[ordinal])
                        .Select(key => KeyValuePair.Create(key, np.Fields[key]));
                    // a repeated pass keeps the fields of the earlier one that it does not give again
                    var values = e.NativeListFields is { } earlier ? earlier.With(listFields) : new(listFields);
                    e.NativeListFields = NativeListFieldValues.FromStored(sharedArrays.Share(values.Stored));
                }
                foreach (string key in TfBlockDeserializer.RoomRuleFieldKeys)
                {
                    if (np.Fields.TryGetValue(key, out int roomRuleInt)) (e.NativeRoomFields ??= new())[key] = roomRuleInt;
                    else if (doubleFields.TryGetValue(key, out double roomRuleReal) && double.IsFinite(roomRuleReal))
                        (e.NativeRoomFields ??= new())[key] = roomRuleReal;
                }
                e.ExtraHostIds = CapturedElementIds(extraHosts, extraHostPrefix);
                e.ExplicitHostIds = CapturedElementIds(explicitHosts, explicitHostPrefix);
            }
            if (TfBlockDeserializer.CaptureAllFields)
            {
                e.DebugNativeFields = new Dictionary<string, object>();
                if (e.NativeRecordClass is { } debugClass) e.DebugNativeFields["__class"] = (int)debugClass;
                foreach (var (key, value) in np.Fields) e.DebugNativeFields[key] = value;
                foreach (var (key, value) in doubleFields) e.DebugNativeFields[key] = value;
                foreach (var (key, value) in stringFields) e.DebugNativeFields[key] = value;
                for (int named = 0; named < np.NamedParams.Count; named++)
                {
                    var record = np.NamedParams[named];
                    e.DebugNativeFields["named:" + named] = $"id={record.ParamId} str={record.Str} v={record.Value:R} elem={record.ElemId} int={record.Int} inst={record.Instance} rep={record.Reporting}";
                }
                foreach (var (pid, value) in np.Doubles) e.DebugNativeFields["store.D:" + pid] = value;
                foreach (var (pid, value) in np.Ints) e.DebugNativeFields["store.I:" + pid] = value;
                foreach (var (pid, value) in np.ElementIds) e.DebugNativeFields["store.E:" + pid] = value;
                foreach (var (pid, value) in np.Strings) e.DebugNativeFields["store.S:" + pid] = value;
            }
            void Apply<T>(int pid, StorageType st, T val, bool force = false, bool fromTable = false, bool noRevitValue = false)
            {
                // An explicit rule that sets the parameter takes it over from the field table's
                // domain bookkeeping.
                if (!fromTable && originals.Count != 0) originals.Remove(pid);
                EnsureParameterIndex();
                ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(byId, pid, out _);
                if (slot is { } existing)
                {
                    bool hollow = existing.Value is null
                        || (existing.Value is string es && es.Length == 0)
                        || (existing.Value is int ei && ei == -1 && st != StorageType.ElementId);
                    // Native stored ids are authoritative - force over Revit-voting type
                    // heuristic.
                    // In a file read by its own schema the stored value is exact: it replaces what an earlier rule only inferred.
                    if (hollow || force || state.ReadsOwnLayout && !existing.FromNativeFields)
                    {
                        existing.Value = Parameter.BoxParsedValue(val);
                        existing.StorageType = st;
                        existing.FromNativeFields = true;
                        existing.HasNoRevitValue = noRevitValue;
                        e.RemoveBoundingBoxDimension(pid);
                    }
                    else if (existing.StorageType == st && existing.Value is T same && EqualityComparer<T>.Default.Equals(same, val))
                        existing.EqualsNativeFields = true;
                    return;
                }
                var par = BipHelpers.MakeStoredBipParam(pid, st, Parameter.BoxParsedValue(val), noRevitValue, state.ReadsOwnLayout);
                par.FromNativeFields = true;
                e.Parameters.Add(par);
                slot = par;
            }
            // Type/symbol params from stored ids override the heuristic.
            void ApplyType(int typeId)
            {
                Apply(-1002050, StorageType.ElementId, typeId, force: true, noRevitValue: typeId <= 0); // ELEM_TYPE_PARAM
                Apply(-1002000, StorageType.ElementId, typeId, force: true, noRevitValue: typeId <= 0); // SYMBOL_ID_PARAM
                Apply(-1002052, StorageType.ElementId, typeId, force: true, noRevitValue: typeId <= 0); // ELEM_FAMILY_AND_TYPE_PARAM
                // Canonicalize the element's TypeId to the stored id too.
                if (typeId > 0) e.TypeId = typeId;
            }
            // ELEM_PARTITION_PARAM (-1002053) is owned by the ElemTable workset decode
            // (authoritative); the element block's own copy is a stale -1 for packed elements.
            storeIds.Clear();
            foreach (var (pid, v) in np.Doubles)
            {
                if (OtherStore(pid, StorageType.Double)) continue;
                if (!sceneOnly) storeIds.Add(pid);
                if (pid != -1002053) Apply(pid, StorageType.Double, v, noRevitValue: !Parameter.IsSetDouble(v));
            }
            foreach (var (pid, v) in np.Ints)
            {
                if (OtherStore(pid, StorageType.Integer)) continue;
                if (!sceneOnly) storeIds.Add(pid);
                if (pid != -1002053) Apply(pid, StorageType.Integer, v);
            }
            foreach (var (pid, v) in np.Strings)
            {
                if (OtherStore(pid, StorageType.String)) continue;
                if (!sceneOnly) storeIds.Add(pid);
                Apply(pid, StorageType.String, v);
            }
            foreach (var (pid, v) in np.ElementIds)
            {
                if (OtherStore(pid, StorageType.ElementId)) continue;
                if (!sceneOnly) storeIds.Add(pid);
                if (pid != -1002053)
                    Apply(pid, StorageType.ElementId, v, noRevitValue: !Parameter.IsSetElementId(pid, v, Parameter.IsValidZeroElementIdTarget(e, pid, hasZeroPhase, hasZeroDimStyle)));
            }
            if (!sceneOnly)
            {
                var storeSnapshot = sharedArrays.Share(storeIds.ToArray());
                e.NativeParameterStoreIds = storeSnapshot;
                // Both properties describe stored provenance. Only named-only IDs need a second snapshot.
                foreach (var named in np.NamedParams)
                    if (named.ParamId < 0) storeIds.Add(named.ParamId);
                e.NativeStoredParameterIds = storeIds.Count == 0 ? null
                    : storeIds.Count == storeSnapshot.Length ? storeSnapshot : storeIds.ToArray();
            }

            if (e.NativeRecordClass.HasValue && NativeTypePointers.Of(recordClass, np) is int pointedType)
            {
                ApplyType(pointedType);
                Apply(-1002051, StorageType.ElementId, pointedType, force: true, noRevitValue: pointedType <= 0); // ELEM_FAMILY_PARAM
                e.TypeFromNativePointer = true;
            }
            // Named schema fields -> the BIPs Revit computes from them.
            if (np.Fields.TryGetValue("m_masterSymbolId", out int sym) && sym > 0)
            {
                ApplyType(sym);
                // The export reports ELEM_FAMILY_PARAM as the symbol id for family instances too
                // (m_masterSymbolId vs m_famId ).
                Apply(-1002051, StorageType.ElementId, sym, force: true);
                // Record the raw field's presence (not just its resolved value) for callers that
                // need to distinguish "this occurrence IS a component FamilyInstance" from "this
                // occurrence's TypeId happens to be set some other way".
                e.NativeMasterSymbolId = sym;
            }
            else if (np.Fields.TryGetValue("m_famId", out int fam) && fam > 0)
                Apply(-1002051, StorageType.ElementId, fam); // ELEM_FAMILY_PARAM
            if (np.Fields.TryGetValue("m_assocLevelId", out int lvl) && lvl > 0)
                Apply(-1001952, StorageType.ElementId, lvl); // LEVEL_PARAM
            // SCHEDULE_LEVEL_PARAM ("Level"): the association level if set, else the schedule-only
            // level, else -1.
            bool hasAssocLevel = np.Fields.TryGetValue("m_assocLevelId", out int assocLevel);
            bool hasScheduleLevel = np.Fields.TryGetValue("m_scheduleOnlyLevelId", out int scheduleLevel);
            if (hasAssocLevel && recordClass is StraightWallClass or ArcWallClass)
                e.SerializedWallBaseLevelId = assocLevel;
            if (hasAssocLevel || hasScheduleLevel)
            {
                int resolvedScheduleLevel = assocLevel > 0 ? assocLevel : hasScheduleLevel && scheduleLevel > 0 ? scheduleLevel : -1;
                Apply(-1002062, StorageType.ElementId, resolvedScheduleLevel, force: true, noRevitValue: resolvedScheduleLevel <= 0);
                e.ScheduleLevelFromStoredFields = true;
            }
            if (np.Fields.TryGetValue("m_hostId", out int serializedHostId))
            {
                e.SerializedHostId = serializedHostId;
                e.HostId = serializedHostId > 0 ? serializedHostId : null;
                Apply(-1002108, StorageType.ElementId, serializedHostId, force: true, noRevitValue: serializedHostId <= 0); // HOST_ID_PARAM
            }
            if (np.Fields.TryGetValue("3595:m_constrainingSurfaceId", out int constrainingSurfaceId)
                && constrainingSurfaceId > 0 && np.Fields.TryGetValue("3595:m_boundaryElemId", out int siteBoundaryId)
                && siteBoundaryId > 0)
                e.SerializedSiteBoundary = (constrainingSurfaceId, siteBoundaryId);
            if (np.Fields.TryGetValue("m_superInstanceId", out int superInstanceId)
                && superInstanceId > 0)
                e.SuperInstanceId = superInstanceId;
            if (np.Fields.TryGetValue("m_createdPhaseId", out int storedCreatedPhase))
                e.SerializedCreatedPhaseId = storedCreatedPhase;
            if (np.Fields.TryGetValue("m_demolishedPhaseId", out int storedDemolishedPhase))
                e.SerializedDemolishedPhaseId = storedDemolishedPhase;
            bool phaseZeroExists = state.WideSchema != null || state.ElemClassIdx.GetValueOrDefault(0u) == 3065;
            if (np.Fields.TryGetValue("m_createdPhaseId", out int phc) && (phc > 0 || phc == 0 && phaseZeroExists))
                Apply(-1012100, StorageType.ElementId, phc); // PHASE_CREATED
            bool wideIds = state.ReadsOwnLayout;
            // PHASE_DEMOLISHED: the null id (-1) of a file with 64-bit ids is the stored value
            // ("None"); the Revit 2022 pass below adds the same default for the other files
            if (np.Fields.TryGetValue("m_demolishedPhaseId", out int phd)
                && (phd > 0 || phd == 0 && phaseZeroExists || phd == -1 && e.NativeRootClassName != null))
                Apply(-1012101, StorageType.ElementId, phd, force: phd < 0 && wideIds,
                    noRevitValue: phd < 0 && !wideIds);
            if (e.Id == 0 && e.CategoryId == -2000112 && string.IsNullOrWhiteSpace(e.Name)
                && stringFields.TryGetValue("3065:m_name", out string? phaseZeroName)
                && !string.IsNullOrWhiteSpace(phaseZeroName))
                e.Name = phaseZeroName;
            if (np.Fields.TryGetValue("m_WallAttributesId", out int wat) && wat > 0)
                ApplyType(wat);
            if (np.Fields.TryGetValue("m_upToLevelId", out int upl))
            {
                Apply(-1001103, StorageType.ElementId, upl, noRevitValue: upl <= 0); // WALL_HEIGHT_TYPE (-1 = unconnected)
                // The authored top stays known, unconnected (-1) included, when an export rule later replaces the constraint.
                e.SerializedUpToLevelId = upl;
            }
            if (np.Fields.TryGetValue("m_wallStructuralUsage", out int wsu))
                Apply(-1001119, StorageType.Integer, wsu, force: state.ReadsOwnLayout); // WALL_STRUCTURAL_USAGE_PARAM, the stored value over the Revit 2022 vote
            if (np.Fields.TryGetValue("m_wallKeyRef", out int wkr))
                Apply(-1001122, StorageType.Integer, wkr); // WALL_KEY_REF_PARAM
            if (np.Fields.TryGetValue("m_wallCrossSection", out int wcs))
                Apply(-1019100, StorageType.Integer, wcs); // WALL_CROSS_SECTION
            // In a scene a stored -1, "Unconnected", also replaces the default an earlier rule left as the top constraint.
            if (state.SceneOnly && np.Fields.GetValueOrDefault("m_upToLevelId") == -1)
                Apply(-1001103, StorageType.ElementId, -1, force: true, noRevitValue: true); // WALL_HEIGHT_TYPE
            // Floor / Roof / Level(Datum) type-attribute ids -> type params.
            foreach (var attrName in NativeTypeAttributeFields)
            {
                if (np.Fields.TryGetValue(attrName, out int at) && at > 0)
                {
                    ApplyType(at);
                    break;
                }
            }
            // FamilyParams.m_params: built-in parameters stored by the element itself as NamedParam
            // (paramId + one value slot). The slot is chosen by the parameter's public API storage
            // type.
            bool isSymbolRecord = recordClass == 1829;
            bool symbolAnalyticNone = isSymbolRecord
                && np.NamedParams.FirstOrDefault(r => r.ParamId == -1005437)?.Str is string acStr
                && acStr == "<None>";
            HashSet<int>? namedStored = null, ownRowParams = null, fromSymbols = null;
            foreach (var named in np.NamedParams)
            {
                if (named.ParamId >= 0 || !ApiParameterDefinitions.TryGetStorage(named.ParamId, out var namedStorage)) continue;
                if (!NativeNamedParameters.VerifiedIds.Contains(named.ParamId))
                {
                    // the regeneration history of the header names the flag without an element (-1); the element stores its value
                    if (state.ReadsOwnLayout && namedStorage == StorageType.Integer && named.Int is 0 or 1)
                    {
                        EnsureParameterIndex();
                        if (byId.GetValueOrDefault(named.ParamId) is { FromNativeFields: false, Value: -1 })
                            Apply(named.ParamId, StorageType.Integer, named.Int, force: true);
                    }
                    continue;
                }
                if (isSymbolRecord && named is { ParamId: -1005500, Instance: true }) e.InstancesHaveStructuralMaterial = true;
                // An instance Fire Rating default must not replace the type's stored rating.
                if (isSymbolRecord && named.Instance && named.ParamId == (int)BuiltIns.BuiltInParameter.FIRE_RATING)
                    continue;
                bool namedUnset = (isSymbolRecord && named.Instance)
                    || (symbolAnalyticNone && named.ParamId is -1005430 or -1005432 or -1005433)
                    || namedStorage switch
                    {
                        StorageType.Double => !double.IsFinite(named.Value) || Math.Abs(named.Value) >= 1e29,
                        StorageType.ElementId => !Parameter.IsSetElementId(named.ParamId, named.ElemId, Parameter.IsValidZeroElementIdTarget(e, named.ParamId, hasZeroPhase, hasZeroDimStyle)),
                        StorageType.String => named.Str == null,
                        _ => false,
                    };
                if (!namedUnset) (namedStored ??= []).Add(named.ParamId);
                switch (namedStorage)
                {
                    case StorageType.Double: Apply(named.ParamId, StorageType.Double, named.Value, force: true, noRevitValue: namedUnset); break;
                    case StorageType.Integer: Apply(named.ParamId, StorageType.Integer, named.Int, force: true, noRevitValue: namedUnset); break;
                    case StorageType.ElementId: Apply(named.ParamId, StorageType.ElementId, named.ElemId, force: true, noRevitValue: namedUnset); break;
                    case StorageType.String: Apply(named.ParamId, StorageType.String, named.Str ?? "", force: true, noRevitValue: namedUnset); break;
                }
            }
            foreach (var named in np.NamedParams)
            {
                if (named.ParamId <= 0) continue;
                EnsureParameterIndex();
                byId.TryGetValue(named.ParamId, out var existing);
                var namedStorage = FamilyParamStorageFromSpec(state, named.ParamId);
                // The definition says which slot holds the value; an earlier guess of the storage does not.
                // A scene lists every parameter of the element; the exports take the others from the catalog of the file.
                if (namedStorage == StorageType.None && (sceneOnly || existing != null)
                    && state.UserParameters?.TryGetDefinition(named.ParamId, out var definition) == true)
                    namedStorage = definition.Storage;
                if (namedStorage == StorageType.None && existing != null)
                    namedStorage = existing.StorageType;
                if (namedStorage == StorageType.None) continue;
                bool namedUnset = (isSymbolRecord && named.Instance)
                    || namedStorage switch
                    {
                        StorageType.Double => !double.IsFinite(named.Value) || Math.Abs(named.Value) >= 1e29,
                        StorageType.ElementId => !Parameter.IsSetElementId(named.ParamId, named.ElemId, Parameter.IsValidZeroElementIdTarget(e, named.ParamId, hasZeroPhase, hasZeroDimStyle)),
                        StorageType.String => named.Str == null,
                        _ => false,
                    };
                object namedValue = namedStorage switch
                {
                    StorageType.Double => named.Value,
                    StorageType.Integer => named.Int,
                    StorageType.ElementId => named.ElemId,
                    _ => named.Str ?? "",
                };
                if (existing != null)
                {
                    existing.StorageType = namedStorage;
                    existing.Value = namedValue;
                    existing.HasNoRevitValue = namedUnset;
                    // A scene read keeps the element's own value over the family's tables.
                    if (sceneOnly) existing.FromNativeFields = true;
                    continue;
                }
                var parameter = CreateUserParameter((uint)named.ParamId, state);
                parameter.StorageType = namedStorage;
                parameter.Value = namedValue;
                parameter.HasNoRevitValue = namedUnset;
                parameter.FromNativeFields = sceneOnly;
                e.Parameters.Add(parameter);
                byId[named.ParamId] = parameter;
            }
            // An element lists the values of the symbols it is made of too (FamilySymbol.m_pParams): its type and the symbol the
            // instance names (m_symbolId). Its other references are joined, hosted or nested elements, whose symbols hold values of
            // those elements. The ones it stores itself stand, a stored "none" included, and of the two symbols the first one found.
            if (state.ReadsOwnLayout && state.WideSchema is { } wideSchema && WideElementRecords.IdWidth(wideSchema) == 8 && !isSymbolRecord)
            {
                int ownSymbolId = np.Fields.GetValueOrDefault("2237:m_symbolId") is int symbol && symbol > 0 ? symbol : 0;
                int[] symbols = ownSymbolId > 0 && ownSymbolId != e.TypeId ? [e.TypeId, ownSymbolId] : [e.TypeId];
                foreach (int symbolId in symbols)
                {
                    if (!state.NativeParams.TryGetValue((uint)symbolId, out var typeNative)
                        || state.ElemClassIdx.GetValueOrDefault((uint)symbolId) != 1829) continue;
                    foreach (var named in typeNative.NamedParams)
                    {
                        if (named.ParamId <= 0 || StoresNamedParameter(np, named.ParamId)) continue;
                        byId.TryGetValue(named.ParamId, out var existing);
                        if (existing is { HasNoRevitValue: false } || (existing != null && fromSymbols?.Contains(named.ParamId) == true)) continue;
                        var namedStorage = FamilyParamStorageFromSpec(state, named.ParamId);
                        if (namedStorage == StorageType.None) continue;
                        // A number or integer the symbol stores as 0 is not listed on the instance as a value (the earlier reading printed none).
                        bool namedUnset = namedStorage switch
                        {
                            StorageType.Double => !double.IsFinite(named.Value) || Math.Abs(named.Value) >= 1e29 || named.Value == 0,
                            StorageType.Integer => named.Int == 0,
                            StorageType.ElementId => !Parameter.IsSetElementId(named.ParamId, named.ElemId, Parameter.IsValidZeroElementIdTarget(e, named.ParamId, hasZeroPhase, hasZeroDimStyle)),
                            StorageType.String => named.Str == null,
                            _ => false,
                        };
                        object namedValue = namedStorage switch
                        {
                            StorageType.Double => named.Value == 0 ? "" : named.Value,
                            StorageType.Integer => named.Int == 0 ? "" : named.Int,
                            StorageType.ElementId => named.ElemId,
                            _ => named.Str ?? "",
                        };
                        // An instance takes the number of its own symbol before that of its type, as the symbol-doubles pass does.
                        if (namedStorage == StorageType.Double && !namedUnset && ownSymbolId > 0
                            && StoredSymbolNumber(state, ownSymbolId, named.ParamId) is double number and not 0) namedValue = number;
                        // The symbol the instance is made of states a flag even as 0, which then stands for the type's value that would
                        // be listed.
                        if (namedStorage == StorageType.Integer && !namedUnset && ownSymbolId > 0 && ownSymbolId != symbolId
                            && state.NativeParams.TryGetValue((uint)ownSymbolId, out var ownSymbolNative)
                            && ownSymbolNative.NamedParams.FirstOrDefault(r => r.ParamId == named.ParamId) is { } ownRow)
                        {
                            namedValue = ownRow.Int;
                            namedUnset = false;
                        }
                        var parameter = existing ?? CreateUserParameter((uint)named.ParamId, state);
                        parameter.StorageType = namedStorage;
                        parameter.Value = namedValue;
                        parameter.HasNoRevitValue = namedUnset;
                        (fromSymbols ??= []).Add(named.ParamId);
                        if (existing == null) { e.Parameters.Add(parameter); byId[named.ParamId] = parameter; }
                    }
                }
            }
            // Parameters stored verbatim in a schema field.
            NativeFieldParameters.CollectPresentRows(np, nativeFieldRows, nativeFieldValues);
            foreach (int row in nativeFieldRows)
            {
                var entry = NativeFieldParameters.All[row];
                // A stacked wall stores a grid driver too; only a curtain wall type has the grid.
                if (entry.ParamId is >= -1013313 and <= -1013304 && !IsCurtainWall((uint)e.Id, state)) { nativeFieldValues[row] = null; continue; }
                var tableValue = nativeFieldValues[row];
                nativeFieldValues[row] = null;
                if (tableValue == null || (np.RootParameterStoresComplete && entry.RequiresIncompleteStores)) continue;
                // A file with its own schema: the element stores this parameter itself, or a row of its own category has set it, and a row
                // verified for other categories of the class is no reason to replace what it stores
                if (state.ReadsOwnLayout && entry.Domains.Length > 0)
                {
                    string classKey = recordClass.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    bool ownRow = Array.IndexOf(entry.Domains, classKey) >= 0
                        || Array.IndexOf(entry.Domains, classKey + "/" + (e.CategoryId is int rowCategory ? rowCategory.ToString(System.Globalization.CultureInfo.InvariantCulture) : "None")) >= 0;
                    if (ownRow) (ownRowParams ??= []).Add(entry.ParamId);
                    else if (namedStored != null && namedStored.Contains(entry.ParamId) || ownRowParams != null && ownRowParams.Contains(entry.ParamId)) continue;
                }
                bool tableSet = entry.Storage switch
                {
                    StorageType.Double => double.IsFinite((double)tableValue) && Math.Abs((double)tableValue) < 1e29,
                    StorageType.ElementId => (int)tableValue != -1,
                    _ => true,
                };
                bool hasRevitValue = tableSet
                    && (entry.Storage != StorageType.ElementId || Parameter.IsSetElementId(entry.ParamId, (int)tableValue, Parameter.IsValidZeroElementIdTarget(e, entry.ParamId, hasZeroPhase, hasZeroDimStyle)));
                // Presence domains: where the field is not the raw -1 / >= 1e29 sentinel, those of the row (even when parameter-specific
                // semantics mark the value as unset, such as 0 or an unhosted m_hostId sentinel); where it is the raw sentinel,
                // the row's UnsetDomains (null: an older row, whose "not set" value has always been created, is not checked).
                string[]? checkedDomains = tableSet ? (entry.Domains.Length > 0 ? entry.Domains : null) : entry.UnsetDomains;
                EnsureParameterIndex();
                if (checkedDomains != null)
                {
                    rows.Add(new(entry.ParamId, checkedDomains, entry.Storage, tableValue, !hasRevitValue));
                    if (!byId.TryGetValue(entry.ParamId, out var before))
                        originals[entry.ParamId] = new(Created: true);
                    else
                        originals.TryAdd(entry.ParamId, new(false, before.StorageType, before.Value, before.HasNoRevitValue));
                }

                // An unset phase (-1) must not create PHASE_CREATED: FixUnresolvedPhaseCreated
                // would turn the sentinel into the dominant phase, which the IFC exporter reads as
                // a project phase reference.
                if (!tableSet && entry.ParamId == -1012100 && !byId.ContainsKey(entry.ParamId)) continue;
                Apply(entry.ParamId, entry.Storage, tableValue, force: tableSet, fromTable: true, noRevitValue: !hasRevitValue);
            }
            if (recordClass is 3148 or 3210 or 3134 or 598)
                ApplyMepCurveGeometry(np, recordClass, (pid, st, val, force) => Apply(pid, st, val, force), e);
            else if (recordClass is 3177 or 3180)
                ApplyFlexCurveGeometry(np, recordClass, (pid, st, val, force) => Apply(pid, st, val, force), e);
            else if (recordClass == 838)
                ApplyModelCurveLine(np, e);
            else if (recordClass == 3910 && MullionPosition(np) is { } mullionPosition)
                Apply(-1007362, StorageType.ElementId, mullionPosition, force: true); // MULLION_POSITION
            if (e.CategoryId == -2001330
                && np.Fields.TryGetValue(WideNativeParams.ColumnLevelKey + "0.level", out int columnBase)
                && np.Fields.TryGetValue(WideNativeParams.ColumnLevelKey + "1.level", out int columnTop))
                e.ColumnLevels = (columnBase, doubleFields[WideNativeParams.ColumnLevelKey + "0.offset"],
                    columnTop, doubleFields[WideNativeParams.ColumnLevelKey + "1.offset"]);
            if (e.CategoryId == -2001320 && doubleFields.TryGetValue(WideNativeParams.DriveLengthKey, out double driveLength))
                e.WideDriveLength = driveLength;
            if (recordClass == 3910) e.IsCornerMullion = IsCornerMullion(np);
            // A host made from mass faces keeps them; a sketched or extruded roof has no place for them.
            foreach (string key in MassFaceKeys)
                if (np.Fields.TryGetValue(key, out int faces))
                    Apply(-1001713, StorageType.Integer, faces != 0 ? 1 : 0, force: true, fromTable: true); // RELATED_TO_MASS
            if (recordClass is 3054 or 3451)
                Apply(-1001713, StorageType.Integer, 0, force: true, fromTable: true);
            // Which of the two entries is which grid or border is not told apart: only four equal ids are certain.
            if (recordClass == 2559 && np.Fields.TryGetValue("513:m_bordMullions@0/0", out int borderMullion)
                && np.Fields.GetValueOrDefault("513:m_bordMullions@0/1") == borderMullion
                && np.Fields.GetValueOrDefault("513:m_bordMullions@1/0") == borderMullion
                && np.Fields.GetValueOrDefault("513:m_bordMullions@1/1") == borderMullion)
                for (int id = -1007394; id <= -1007391; id++) // AUTO_MULLION_BORDER*
                    Apply(id, StorageType.ElementId, borderMullion, force: true, fromTable: true);
            // 2: the opening of a removed door or window; what 1 is was not seen.
            if (np.Fields.GetValueOrDefault("2231:m_type") == 2) e.FillsRemovedOpening = true;
            // A railing on a stair has no level of its own. The legacy format keeps the stair in m_stairsComponentId, so a positive one hosts it too.
            if (recordClass == 485 && np.Fields.TryGetValue("485:m_stairsId", out int stair) && stair <= 0
                && (!np.Fields.TryGetValue("485:m_stairsComponentId", out int stairComponent) || stairComponent <= 0)
                && np.Fields.TryGetValue("m_assocLevelId", out int railingLevel) && railingLevel > 0)
                Apply(-1008620, StorageType.ElementId, railingLevel, force: true, fromTable: true); // STAIRS_RAILING_BASE_LEVEL_PARAM
            if (recordClass == 1913 && np.Fields.TryGetValue("308:m_enableAnalyticalModel", out int analytical))
                e.FloorAnalyticalModel = analytical != 0;
            if (np.Fields.GetValueOrDefault("877:m_active") != 0 && RebarCovers(np) is { } covers)
                e.RebarCovers = covers;
            // The unset sentinel of a double, 1e30, is a finite number; the bound is that of the placement lengths of the scene.
            if (doubleFields.TryGetValue("880:m_length", out double coverDistance) && Math.Abs(coverDistance) < 1e29)
                e.RebarCoverDistance = coverDistance;
            if (recordClass == 3073 && np.Fields.TryGetValue("3073:m_propertySetType", out int propertySetType))
                e.PropertySetType = propertySetType;
            if (recordClass == 2559)
                foreach (var (horizontal, layout, spacing, adjust) in CurtainTypeGrids(np))
                {
                    if (layout is int layoutType)
                        Apply(horizontal ? -1013301 : -1013300, StorageType.Integer, layoutType, force: true); // SPACING_LAYOUT_*
                    if (spacing is double length)
                        Apply(horizontal ? -1013303 : -1013302, StorageType.Double, length, force: true); // SPACING_LENGTH_*
                    if (adjust is int border)
                        Apply(horizontal ? -1013317 : -1013316, StorageType.Integer, border, force: true); // CURTAINGRID_ADJUST_BORDER_*
                }
            if (doubleFields.TryGetValue("1709:m_rotation", out double curveDriverRotation) && double.IsFinite(curveDriverRotation))
                e.CurveDriverRotation = curveDriverRotation;
            if (np.Fields.TryGetValue("1708:m_refLevelId", out int curveDriverLevel))
                e.CurveDriverRefLevelId = curveDriverLevel;
            if (np.Fields.TryGetValue("1794:m_assocSketchPlaneId", out int sketchPlane))
                e.AssocSketchPlaneId = sketchPlane;
            if (recordClass == 3607) // SketchPlane: on a datum plane, or on the plane reference Revit makes for a level or reference plane
            {
                if (np.Fields.TryGetValue("2604:m_datumPlaneId", out int datumPlane)) e.SketchPlaneDatumId = datumPlane;
                else if (np.Fields.TryGetValue("140:m_elemId", out int referencedDatum) && referencedDatum is > 0 or -1) e.SketchPlaneDatumId = referencedDatum;
            }
            if (np.Fields.TryGetValue("1801#0:m_elemId", out int baseLevelRef)
                && doubleFields.TryGetValue("1801#0:m_offset", out double baseLevelOffset)
                && np.Fields.TryGetValue("1801#1:m_elemId", out int topLevelRef)
                && doubleFields.TryGetValue("1801#1:m_offset", out double topLevelOffset)
                && !np.Fields.ContainsKey("1801#2:m_elemId"))
                e.FamilyLevelRefs = (baseLevelRef, baseLevelOffset, topLevelRef, topLevelOffset);
            // A walk that does not reach the driver of a curtain wall leaves its queued pair: the horizontal grid, then the vertical one.
            // A basic wall can queue such a pair too, without having a grid. An arc wall stores the same fields.
            if (recordClass is 3524 or 361 && !np.Fields.ContainsKey("368#0:m_fixedNum") && np.Fields.ContainsKey("369#0:m_fixedNum")
                && np.Fields.ContainsKey("369#1:m_fixedNum") && !np.Fields.ContainsKey("369#2:m_fixedNum") && IsCurtainWall((uint)e.Id, state))
            {
                foreach (var (occurrence, number, justification, angle, origin) in new[]
                {
                    (0, -1013307, -1013305, -1013310, -1013313), // horizontal grid
                    (1, -1013306, -1013304, -1013309, -1013312), // vertical grid
                })
                {
                    string prefix = "369#" + occurrence + ":";
                    if (np.Fields.TryGetValue(prefix + "m_fixedNum", out int fixedNumber))
                        Apply(number, StorageType.Integer, fixedNumber, force: true);
                    if (np.Fields.TryGetValue(prefix + "m_justify", out int justify))
                        Apply(justification, StorageType.Integer, justify, force: true);
                    if (doubleFields.TryGetValue(prefix + "m_angle", out double gridAngle))
                        Apply(angle, StorageType.Double, gridAngle, force: true);
                    if (doubleFields.TryGetValue(prefix + "m_origin", out double gridOrigin))
                        Apply(origin, StorageType.Double, gridOrigin, force: true);
                }
            }
            if (np.Fields.TryGetValue("3789:m_connectionType@0", out int firstConnection)
                && np.Fields.TryGetValue("3789:m_connectionType@1", out int secondConnection))
                e.StructuralConnectionTypes = (firstConnection, secondConnection);
            if (np.Fields.TryGetValue("3775:m_connectionType@0", out firstConnection)
                && np.Fields.TryGetValue("3775:m_connectionType@1", out secondConnection))
                e.StructuralConnectionTypes = (firstConnection, secondConnection);
            if (np.Fields.TryGetValue("1419:m_buildingTypeId", out int buildingType) && buildingType > 0)
                e.EnergyBuildingTypeId = buildingType;
            if (np.Fields.TryGetValue("2237:m_symbolId", out int instanceSymbol) && instanceSymbol > 0)
                e.InstanceSymbolId = instanceSymbol;
            if (doubleFields.TryGetValue("3795#0:m_Length", out double startLength)
                && doubleFields.TryGetValue("3795#1:m_Length", out double endLength)
                && !doubleFields.ContainsKey("3795#2:m_Length")
                && startLength == endLength && double.IsFinite(startLength))
                e.SymbolFramingLength = startLength;
            if (np.Fields.TryGetValue("1794:m_useOffsetPos", out int usesOffsetPosition))
                e.InstanceUsesOffsetPosition = usesOffsetPosition != 0;
            if (np.Fields.TryGetValue("1794:m_bVertical", out int vertical))
                e.InstanceIsVertical = vertical != 0;
            if (doubleFields.TryGetValue("1794:m_instOrigin@2", out double originZ) && double.IsFinite(originZ))
                e.InstanceOriginZ = originZ;
            if (doubleFields.TryGetValue("1794:m_instOrigin@0", out double originX) && double.IsFinite(originX)
                && doubleFields.TryGetValue("1794:m_instOrigin@1", out double originY) && double.IsFinite(originY))
                e.InstanceOriginXY = (originX, originY);
            e.IsCurtainMemberInstance = np.Fields.ContainsKey("897:m_hostId") || np.Fields.ContainsKey("2518:m_hostId");
            if (np.Fields.TryGetValue("1829:m_familyId", out int symbolFamily))
                e.SymbolFamilyId = symbolFamily;
            if (np.Fields.TryGetValue("1773:m_bIsHostBased", out int hostBased))
                e.FamilyIsHostBased = hostBased != 0;
            ApplyFamilyPlacement(np, e);
            if (np.Fields.TryGetValue("1772:m_refTypeIds@0", out int firstHostType)
                && np.Fields.TryGetValue("1773:m_categoryId", out int familyCategory)
                && np.Fields.TryGetValue("1773:m_isCurtainPanel", out int curtainPanel)
                && np.Fields.TryGetValue("1773:m_isCrvDriven", out int curveDriven))
                e.FamilyAllowsRawHost = firstHostType != 0 || curtainPanel != 0 || familyCategory == -2000171
                    || curveDriven != 0 && familyCategory == -2001320;
            if (CurveDriverEndZ(np.CapturedDoubleFields) is var endZ && endZ != default)
                e.CurveDriverEndZ = endZ;
            if (doubleFields.TryGetValue("87:m_pCrv.dirVec@0", out double lineX)
                && doubleFields.TryGetValue("87:m_pCrv.dirVec@1", out double lineY)
                && doubleFields.TryGetValue("87:m_pCrv.dirVec@2", out double lineDirZ))
            {
                double lineLength = Math.Sqrt(lineX * lineX + lineY * lineY + lineDirZ * lineDirZ);
                if (double.IsFinite(lineLength) && lineLength > 0)
                {
                    e.CurveDriverLineDirection = (lineX / lineLength, lineY / lineLength, lineDirZ / lineLength);
                    if (doubleFields.TryGetValue("87:m_pCrv.endParams@0", out double lineStart)
                        && doubleFields.TryGetValue("87:m_pCrv.endParams@1", out double lineEnd)
                        && double.IsFinite(lineStart) && double.IsFinite(lineEnd) && lineEnd != lineStart)
                        e.CurveDriverLineLength = Math.Abs(lineEnd - lineStart) * lineLength;
                }
            }
            if (doubleFields.TryGetValue("3789:m_copingDistance", out double copingDistance) && double.IsFinite(copingDistance))
                e.FramingCopingDistance = copingDistance;
            if (FramingEnd(np, doubleFields, 0) is { } startEnd && FramingEnd(np, doubleFields, 1) is { } finishEnd)
                e.FramingEnds = (startEnd, finishEnd);
            if (np.Fields.TryGetValue("699:m_baseOrTop", out int baseOrTop) && baseOrTop is 0 or 1
                && doubleFields.TryGetValue("699:m_attachOffset", out double attachOffset) && double.IsFinite(attachOffset)
                && np.Fields.TryGetValue("699:m_justification", out int attachJustification))
                e.ColumnAttachment = (baseOrTop == 1, attachOffset, attachJustification);
            if (np.Fields.TryGetValue("m_analyzesAs", out int aas))
                Apply(-1001576, StorageType.Integer, aas); // STRUCTURAL_ANALYZES_AS
            if (np.Fields.TryGetValue("m_isBuildingStory", out int ibs))
                Apply(-1007111, StorageType.Integer, ibs); // LEVEL_IS_BUILDING_STORY
            if (np.Fields.TryGetValue("m_docAccess", out int documentAccess))
                e.DocumentAccessHandle = documentAccess;
            if (np.Fields.TryGetValue("1794:m_structType", out int structuralType))
                e.NativeStructuralType = structuralType;
            if (np.Fields.TryGetValue("m_famId", out int familyId))
                e.SerializedFamilyId = familyId;
            if (np.Fields.TryGetValue("m_unplacedOwnerId", out int unplacedOwnerId))
                e.SerializedUnplacedOwnerId = unplacedOwnerId;
            if (np.Fields.TryGetValue("m_ownerDBViewId", out int ownerDbViewId))
                e.SerializedOwnerDbViewId = ownerDbViewId;
            if (np.Fields.TryGetValue("m_viewerId", out int viewerId))
                e.SectionViewerId = viewerId;
            if (np.Fields.ContainsKey("__isLevel"))
            {
                e.IsNativeLevel = true;
                e.LevelPlane = state.LevelPlanes.GetValueOrDefault((uint)e.Id);
                if (doubleFields.TryGetValue("__levelElevation", out double levelElevation)
                    && double.IsFinite(levelElevation))
                {
                    Apply(-1007102, StorageType.Double, levelElevation, force: true);
                    // The own record comes after the cross-reference fallback: its stored elevation places the copies.
                    if (replacedLevelGuesses != null && info.InferredLevelElevationIds.Contains(e.Id))
                        replacedLevelGuesses.Enqueue(e.Id);
                }
                if (JsonReadFacts.StoredLevelName(stringFields, state.ReadsOwnLayout) is { } levelName
                    && !string.IsNullOrWhiteSpace(levelName))
                {
                    // DatumPlane.m_text is the authoritative Level.Name. Generic block-string
                    // scanning is easily contaminated by referenced family/type names.
                    e.Name = levelName;
                    Apply(-1007101, StorageType.String, levelName, force: true); // LEVEL_NAME
                }
            }

            static List<int>? CapturedElementIds(List<KeyValuePair<string, int>>? matches, string prefix) =>
                matches?.OrderBy(pair => int.Parse(pair.Key.AsSpan(prefix.Length),
                    System.Globalization.CultureInfo.InvariantCulture)).Select(pair => pair.Value).ToList();
            if (np.Fields.TryGetValue("m_useEqualityFormula", out int ueq))
                Apply(-1004514, StorageType.Integer, ueq); // DIM_DISPLAY_EQ
            if (np.Fields.TryGetValue("m_displayElevation", out int sde))
                Apply(-1006469, StorageType.Integer, sde); // SPOT_ELEV_DISPLAY_ELEVATIONS
            // DBView stored attributes (0x0E form rules fixed: lo=3 bare u32, containers of ref==20
            // = bare i32s). m_scale is stored as 1/scale (0.005 = 1:200).
            if (doubleFields.TryGetValue("m_scale", out double sc) && sc > 1e-9 && sc <= 1.0)
            {
                int scale = (int)Math.Round(1.0 / sc);
                if (scale >= 1 && scale <= 100000)
                    Apply(-1005150, StorageType.Integer, scale); // VIEW_SCALE
            }
            if (stringFields.TryGetValue("m_viewName", out string? vn) && !string.IsNullOrEmpty(vn))
                Apply(-1005112, StorageType.String, vn); // VIEW_NAME
            if (np.Fields.TryGetValue("m_dbViewTypeId", out int vt) && vt > 0)
                ApplyType(vt);
            // Dimension: stored style (dim-chain overrides D1-D6 fixed the walk), sketch plane,
            // reference count.
            if (np.Fields.TryGetValue("m_styleSymbolId", out int dst) && dst > 0)
                ApplyType(dst);
            if (np.Fields.TryGetValue("m_dimSketchPlaneId", out int dsp) && dsp > 0)
                Apply(-1001380, StorageType.ElementId, dsp); // SKETCH_PLANE_PARAM
            if (np.Fields.TryGetValue("m_refPnts#", out int rc) && rc > 0)
                Apply(-1006520, StorageType.Integer, rc); // DIM_REFERENCE_COUNT
            if (np.Fields.TryGetValue("m_paramId", out int dlp))
                Apply(-1004510, StorageType.ElementId, dlp); // DIM_LABEL (global param id, -1 none)
            // Stored per-segment dim values.
            if (doubleFields.TryGetValue("dimSegSum", out double dsum)
                && np.Fields.TryGetValue("dimSegN", out int dn) && dn > 0)
            {
                Apply(-1006521, StorageType.Double, dsum); // DIM_TOTAL_LENGTH
                if (dn == 1)
                    Apply(-1004500, StorageType.Double, dsum); // DIM_VALUE_LENGTH
            }
            // DBViewPlan underlay / orientation.
            if (np.Fields.TryGetValue("m_underlayOrientation", out int uo))
                Apply(-1005177, StorageType.Integer, uo); // VIEW_UNDERLAY_ORIENTATION
            if (np.Fields.TryGetValue("m_idUnderlayLevel", out int ul))
                Apply(-1005153, StorageType.ElementId, ul); // VIEW_UNDERLAY_BOTTOM_ID
            if (np.Fields.TryGetValue("m_idUnderlayTopLevel", out int ut))
                Apply(-1005335, StorageType.ElementId, ut); // VIEW_UNDERLAY_TOP_ID
            if (np.Fields.TryGetValue("m_fixedSketchPlaneId", out int fsp))
                Apply(-1005147, StorageType.ElementId, fsp); // VIEW_FIXED_SKETCH_PLANE
            if (np.Fields.TryGetValue("m_bUseTrueNorth", out int tn))
                Apply(-1005168, StorageType.Integer, tn); // PLAN_VIEW_NORTH

            if (rows.Count > 0)
            {
                var pendingRows = CollectionsMarshal.AsSpan(rows);
                foreach (ref var row in pendingRows)
                {
                    originals.Remove(row.ParamId, out var original);
                    row = row with { Original = original };
                }
                // FixCategoryFromClassIdx leaves this category alone, and only
                // uncategorized instances can inherit one from the type.
                if (earlyDomains != null && e.Id > 0 && e.CategoryId is int category && category != -1
                    && (CategoryOfClass(e.Id, e.NativeHeaderCategoryId, state) ?? category) == category)
                {
                    earlyDomains.Prune(e, pendingRows);
                    e.NativeTableAddedParams = null;
                }
                else e.NativeTableAddedParams = pendingRows.ToArray();
            }
            effectsScratch?.Archive(e);
            state.ArchiveSceneParameters?.Invoke(e);
        }
    }

    /// <summary>
    /// Builds the narrow resolution index used by the serialized ceiling-type link. Every
    /// duplicated id is omitted: choosing either owner/target would make native link selection
    /// depend on materialization order.
    /// </summary>
    private static Dictionary<int, Element> BuildUniqueElementIndex(
        IReadOnlyList<Element> elements)
    {
        var uniqueElementsById = new Dictionary<int, Element>();
        var duplicateIds = new HashSet<int>();
        foreach (Element element in elements)
        {
            if (duplicateIds.Contains(element.Id))
                continue;
            if (uniqueElementsById.TryAdd(element.Id, element))
                continue;
            uniqueElementsById.Remove(element.Id);
            duplicateIds.Add(element.Id);
        }
        return uniqueElementsById;
    }

    /// <summary>
    /// Carries only the exact class-642 occurrence/type relationship needed by ceiling QTO
    /// Reference. It is deliberately isolated from TypeId, type parameters, names, layers and
    /// material resolution.
    /// </summary>
    internal static void ApplySerializedCeilingTypeLinks(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        FastMap<uint, ushort> classIds,
        IReadOnlyDictionary<int, Element>? uniqueElementsById = null)
    {
        uniqueElementsById ??= BuildUniqueElementIndex(elements);
        foreach (Element occurrence in elements)
        {
            occurrence.SerializedCeilingTypeId = null;
            if (occurrence.CategoryId != -2000038
                || !uniqueElementsById.TryGetValue(
                    occurrence.Id, out Element? uniqueOccurrence)
                || !ReferenceEquals(uniqueOccurrence, occurrence)
                || !classIds.TryGetValue(
                    (uint)occurrence.Id, out ushort occurrenceClassId)
                || occurrenceClassId != 642
                || !nativeParams.TryGetValue(
                    (uint)occurrence.Id, out var occurrenceParams)
                || !occurrenceParams.Fields.TryGetValue(
                    "m_id", out int serializedOwnerId)
                || serializedOwnerId != occurrence.Id
                || !occurrenceParams.Fields.TryGetValue(
                    "m_ceilingAttributesId", out int serializedTypeId)
                || serializedTypeId <= 0
                || serializedTypeId == occurrence.Id
                || !uniqueElementsById.TryGetValue(
                    serializedTypeId, out Element? serializedType)
                || serializedType.CategoryId != -2000038)
                continue;
            occurrence.SerializedCeilingTypeId = serializedTypeId;
        }
    }

    /// <summary>Carry one exact serialized host hop onto materialized occurrences.</summary>
    internal static void ApplySerializedHostParentIds(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams)
    {
        foreach (Element element in elements)
        {
            element.SerializedHostParentId = null;
            if (element.Id <= 0
                || !element.SerializedHostId.HasValue
                || !nativeParams.TryGetValue(
                    (uint)element.Id, out var elementParams)
                || !elementParams.Fields.TryGetValue(
                    "m_hostId", out int serializedHostId)
                || serializedHostId != element.SerializedHostId.Value
                || serializedHostId <= 0
                || serializedHostId == element.Id
                || !nativeParams.TryGetValue(
                    (uint)serializedHostId, out var hostParams)
                || !hostParams.Fields.TryGetValue(
                    "m_hostId", out int serializedHostParentId))
            {
                continue;
            }

            element.SerializedHostParentId = serializedHostParentId;
        }
    }

    /// <summary>
    /// Carry exact BaseRailing occurrence links and their authored top height across the
    /// parser/model boundary. Both relationship ids come only from named fields in the occurrence's
    /// own class-485 root block.
    /// </summary>
    internal static void ApplySerializedRailingData(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        FastMap<uint, ushort> classIds)
    {
        foreach (Element element in elements)
        {
            element.SerializedBaseRailingSymbolId = null;
            element.SerializedStairsRailingAttrId = null;
            element.SerializedRailingTopHeightFeet = null;
            if (element.Id <= 0
                || !classIds.TryGetValue((uint)element.Id, out ushort elementClassId)
                || !TfBlockDeserializer.IsSubclassOf(elementClassId, 485)
                || !nativeParams.TryGetValue(
                    (uint)element.Id, out var occurrenceParams)
                || !occurrenceParams.Fields.TryGetValue("m_id", out int ownerId)
                || ownerId != element.Id)
            {
                continue;
            }

            if (occurrenceParams.Fields.TryGetValue(
                    "m_baseRailingSymbolId", out int symbolId)
                && symbolId > 0 && symbolId != element.Id)
            {
                element.SerializedBaseRailingSymbolId = symbolId;
            }

            if (!occurrenceParams.Fields.TryGetValue(
                    "m_stairsRailingAttrId", out int attributeId)
                || attributeId <= 0 || attributeId == element.Id)
            {
                continue;
            }

            element.SerializedStairsRailingAttrId = attributeId;
            if (!classIds.TryGetValue((uint)attributeId, out ushort attributeClassId)
                || !TfBlockDeserializer.IsSubclassOf(attributeClassId, 490)
                || !nativeParams.TryGetValue(
                    (uint)attributeId, out var attributeParams)
                || !attributeParams.Fields.TryGetValue("m_id", out int attributeOwnerId)
                || attributeOwnerId != attributeId
                || !attributeParams.DoubleFields.TryGetValue(
                    "m_topRailHeight", out double topRailHeight)
                || !double.IsFinite(topRailHeight))
            {
                continue;
            }

            element.SerializedRailingTopHeightFeet = topRailHeight;
        }
    }

    /// <summary>
    /// Carries the three StairsElement occurrence values across the parser/model boundary.
    /// </summary>
    internal static void ApplySerializedStairData(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<uint, ExactTfRootSource> stairElementSource,
        IReadOnlyDictionary<uint, ExactTfRootSource> stairTypeSource,
        IReadOnlyDictionary<int, Element>? uniqueElementsById = null)
    {
        uniqueElementsById ??= BuildUniqueElementIndex(elements);

        foreach (Element element in elements)
            element.ClearSerializedStairTypeAndDimensions();

        foreach (var (id, source) in stairTypeSource)
        {
            if (id is 0 or > int.MaxValue
                || !uniqueElementsById.TryGetValue((int)id, out var candidateType)
                || candidateType.CategoryId != -2000120
                || source.BlockCount != 1
                || source.Root == null
                || !source.Root.Fields.TryGetValue(
                    "m_id", out int serializedTypeOwnerId)
                || serializedTypeOwnerId != candidateType.Id)
            {
                continue;
            }

            candidateType.SerializedStairsTypeClassId = 3742;
        }

        foreach (var (id, source) in stairElementSource)
        {
            if (id is 0 or > int.MaxValue
                || !uniqueElementsById.TryGetValue((int)id, out var occurrence)
                || occurrence.CategoryId != -2000120
                || source.BlockCount != 1
                || source.Root == null
                || !source.Root.Fields.TryGetValue(
                    "m_id", out int serializedOwnerId)
                || serializedOwnerId != occurrence.Id
                || !source.Root.Fields.TryGetValue(
                    "m_typeId", out int serializedTypeId)
                || serializedTypeId <= 0
                || serializedTypeId == occurrence.Id
                || !uniqueElementsById.TryGetValue(
                    serializedTypeId, out Element? serializedType)
                || serializedType.CategoryId != occurrence.CategoryId
                || serializedType.SerializedStairsTypeClassId != 3742)
            {
                continue;
            }

            occurrence.SerializedStairTypeId = serializedTypeId;
            occurrence.SerializedStairTypeLinkIsResolved = true;
            occurrence.SerializedStairBaseLevelId = source.Root.Fields.TryGetValue("m_baseLevelId", out int stairBaseLevel)
                && stairBaseLevel > 0 ? stairBaseLevel : null;

            if (source.Root.Fields.TryGetValue(
                    "m_actualNumberOfRisers", out int numberOfRisers)
                && numberOfRisers > 0)
            {
                occurrence.SerializedActualNumberOfRisers = numberOfRisers;
            }

            if (source.Root.DoubleFields.TryGetValue(
                    "m_actualRiserHeight", out double riserHeight)
                && double.IsFinite(riserHeight)
                && riserHeight > 0)
            {
                occurrence.SerializedActualRiserHeightFeet = riserHeight;
            }

            if (source.Root.DoubleFields.TryGetValue(
                    "m_actualTreadDepth", out double treadDepth)
                && double.IsFinite(treadDepth)
                && treadDepth > 0)
            {
                occurrence.SerializedActualTreadDepthFeet = treadDepth;
            }
        }
    }

    /// <summary>
    /// Apply BIP-keyed strings from elements' blocks: add missing string params and replace
    /// empty-string/-1 defaults with the real stored values (marks, descriptions...).
    /// </summary>
    private static void ApplyBipKeyedStrings(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.BipKeyedStrings.Count == 0) return;
        var byBip = new Dictionary<int, int>();
        foreach (var e in ElementsWithParameterEdits(info.Elements, state.ArchiveSceneParameters))
        {
            if (!state.BipKeyedStrings.TryGetValue((uint)e.Id, out var map) || map.Count == 0) continue;
            // Remember the first occurrence only. Leave the archived list in place
            // until a missing or hollow value actually needs an edit.
            byBip.Clear();
            int index = -1;
            foreach (var parameter in e.ReadParameters)
            {
                index++;
                if (!map.ContainsKey(parameter.Id)) continue;
                byBip.TryAdd(parameter.Id, index);
                if (byBip.Count == map.Count) break;
            }
            foreach (var (bip, val) in map)
            {
                if (byBip.TryGetValue(bip, out int slot))
                {
                    var p = e.ReadParameters[slot];
                    // Replace only hollow defaults; keep explicitly decoded values.
                    bool hollow = p.Value is null || (p.Value is string s && s.Length == 0)
                        || (p.Value is int iv && iv == -1);
                    if (hollow && p.StorageType is StorageType.String or StorageType.None)
                    {
                        p = e.Parameters[slot];
                        p.Value = val;
                        p.StorageType = StorageType.String;
                    }
                }
                else
                {
                    BipNames.Lookup.TryGetValue(bip, out string? name);
                    e.Parameters.Add(BipHelpers.MakeBipParam(bip, name ?? bip.ToString(), StorageType.String, val));
                }
            }
        }
    }

    internal static int WallHeightOverrides, WallHeightSkippedNoElev;

    internal static void ApplyComputedHeights(RevitFileInfo info, ParsingState? state, bool sceneOnly = false)
    {
        if (state != null) info.ProjectBasePointElevationFeet = state.ProjectBasePointElevation() ?? state.SourceProjectBasePointElevation;
        // (1) level elevations - three sources in priority order: a) an already-decoded LEVEL_ELEV
        // parameter; b) the [elev][-0.0][-1.0] block-signature candidate; c) wall votes: for a wall
        // based on level L, bboxMinZ - baseOffset == elev(L).
        var wallVotes = new Dictionary<int, List<double>>();
        foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
        {
            if (e.CategoryId != -2000011 || GeometryBox(e) is not { Length: 6 } wb) continue;
            int baseId = -1; double bo = 0;
            foreach (var p in e.ReadParameters)
            {
                if (p.Id == -1001107 && p.Value is int b && b > 0) baseId = b;
                else if (p.Id == -1001108 && p.Value is double o1) bo = o1;
            }
            if (baseId <= 0) continue;
            if (!wallVotes.TryGetValue(baseId, out var list)) wallVotes[baseId] = list = new();
            list.Add(wb[2] - bo);
        }

        var levelElev = new Dictionary<int, double>();
        foreach (var e in ElementsWithParameterEdits(info.Elements, state?.ArchiveSceneParameters))
        {
            if (e.CategoryId != -2000240) continue;
            var p = e.ParameterByIdForEdit(-1007102);
            if (p?.Value is double d0) { levelElev[e.Id] = d0; continue; }

            double? cand = null;
            if (state != null && state.LevelElevCandidates.TryGetValue((uint)e.Id, out double mc)) cand = mc;
            else if (wallVotes.TryGetValue(e.Id, out var vs) && vs.Count > 0)
            {
                IntegerSort.Sort(vs);
                cand = vs[vs.Count / 2];
                // Not a level the file stores: stair placement must not use it. The mesh bottom of a wall can be away from
                // its base offset (an attached base, an edited profile), and walls that share the cause agree with each other.
                info.InferredLevelElevationIds.Add(e.Id);
            }
            if (cand is double cv)
            {
                levelElev[e.Id] = cv;
                if (p != null) p.Value = cv;
                else e.Parameters.Add(BipHelpers.MakeBipParam(-1007102, "LEVEL_ELEV", StorageType.Double, cv));
            }
        }

        foreach (var e in ElementsWithParameterEdits(info.Elements, state?.ArchiveSceneParameters))
        {
            if (e.CategoryId is not (-2000011 or -2000170 or -2000032 or -2001320 or -2001330 or -2001300)) continue;
            void Add(int id, string name, double val)
            {
                if (FindParameterById(e.Parameters, id) == null)
                    e.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.Double, val));
            }

            // (2) constrained wall height
            if (e.CategoryId == -2000011)
            {
                int baseId = -1, topId = -1; double bo = 0, to = 0;
                Parameter? hp = null; double? hAlt = null;
                foreach (var p in CollectionsMarshal.AsSpan(e.Parameters))
                {
                    switch (p.Id)
                    {
                        case -1001107: if (p.Value is int b0 && b0 > 0) baseId = b0; break; // WALL_BASE_CONSTRAINT
                        case -1001103: if (p.Value is int t0 && t0 > 0) topId = t0; break; // WALL_HEIGHT_TYPE
                        case -1001108: if (p.Value is double b1) bo = b1; break; // WALL_BASE_OFFSET
                        case -1001109: if (p.Value is double t1) to = t1; break; // WALL_TOP_OFFSET
                        case -1001105: hp = p; break; // WALL_USER_HEIGHT_PARAM
                        case -1001101: if (p.Value is double h1 && h1 > 0.1) hAlt = h1; break; // WALL_HEIGHT_PARAM
                    }
                }
                if (baseId > 0 && topId > 0 && topId != baseId
                    && levelElev.TryGetValue(baseId, out double be) && levelElev.TryGetValue(topId, out double te))
                {
                    double h = te + to - be - bo;
                    if (h > 0.1)
                    {
                        if (hp == null)
                        {
                            Add(-1001105, "WALL_USER_HEIGHT_PARAM", h);
                            WallHeightOverrides++;
                        }
                        else if (hp.Value is not double current || current != h)
                        {
                            if (ReplaceValue(hp, h, sceneOnly)) WallHeightOverrides++;
                        }
                    }
                }
                else if (hAlt is double ha && hp?.Value is double stored && Math.Abs(stored - ha) > 0.01)
                {
                    // No usable level constraints: the stored value is the raw unconnected height;
                    // the independently-computed WALL_HEIGHT_PARAM is closer to Revit's reported
                    // height.
                    if (ReplaceValue(hp, ha, sceneOnly)) WallHeightOverrides++;
                }
                else if (baseId > 0 && topId > 0) WallHeightSkippedNoElev++;
            }

            if (GeometryBox(e) is not { Length: 6 } bb) continue;
            double zExt = bb[5] - bb[2];

            // (3) curtain panel height/width
            if (e.CategoryId == -2000170 && zExt > 1e-6)
            {
                Add(-1010300, "CURTAIN_WALL_PANELS_HEIGHT", zExt);
                Add(-1010301, "CURTAIN_WALL_PANELS_WIDTH", Math.Max(bb[3] - bb[0], bb[4] - bb[1]));
            }

            // (4) structural elevations for floors / structural framing / columns / foundations
            if (e.CategoryId is -2000032 or -2001320 or -2001330 or -2001300)
            {
                if (state?.ReadsOwnLayout == true)
                {
                    // the regeneration history of the header names both without an element (-1), which is no elevation
                    foreach (var (id, elevation) in ((int, double)[])[(-1001598, bb[5]), (-1001561, bb[2])])
                        if (e.ParameterById(id) is { FromNativeFields: false, Value: -1 }) SetParam(e, id, BipNames.Lookup[id], StorageType.Double, elevation);
                }
                Add(-1001598, "STRUCTURAL_ELEVATION_AT_TOP", bb[5]);
                Add(-1001561, "STRUCTURAL_ELEVATION_AT_BOTTOM", bb[2]);
                Add(-1001657, "STRUCTURAL_ELEVATION_AT_TOP_SURVEY", bb[5]);
                Add(-1001658, "STRUCTURAL_ELEVATION_AT_BOTTOM_SURVEY", bb[2]);
            }
        }

        // Sanitize computed-quantity placeholders: Revit never reports non-positive
        // HOST_AREA/VOLUME/PERIMETER; a - here is a binary placeholder, not a value.
        foreach (var e in ElementsWithParameterEdits(info.Elements, state?.ArchiveSceneParameters))
            if (e.HasHostQuantityPlaceholder)
                e.Parameters.RemoveAll(Parameter.IsHostQuantityPlaceholder);
    }

    /// <summary>
    /// Build an axis-aligned 6-face box GeometryData from a bounding box - used for prismatic
    /// curtain members (mullions/panels) whose GRep is absent.
    /// </summary>
    private static GeometryData BuildBoxGeometry(double[] bb)
    {
        var geo = new GeometryData { BoundingBox = bb, Faces = new List<GeoFace>(), Vertices = new List<double[]>() };
        double x0 = bb[0], y0 = bb[1], z0 = bb[2], x1 = bb[3], y1 = bb[4], z1 = bb[5];
        // (origin, xAxis, yAxis, uMax, vMax, normal) per face
        var defs = new (double[] O, double[] X, double[] Y, double U, double V)[]
        {
            (new[]{x0, y0, z0}, new[]{0d, 1, 0}, new[]{0d, 0, 1}, y1 - y0, z1 - z0), // -X
            (new[]{x1, y0, z0}, new[]{0d, 1, 0}, new[]{0d, 0, 1}, y1 - y0, z1 - z0), // +X
            (new[]{x0, y0, z0}, new[]{1d, 0, 0}, new[]{0d, 0, 1}, x1 - x0, z1 - z0), // -Y
            (new[]{x0, y1, z0}, new[]{1d, 0, 0}, new[]{0d, 0, 1}, x1 - x0, z1 - z0), // +Y
            (new[]{x0, y0, z0}, new[]{1d, 0, 0}, new[]{0d, 1, 0}, x1 - x0, y1 - y0), // -Z
            (new[]{x0, y0, z1}, new[]{1d, 0, 0}, new[]{0d, 1, 0}, x1 - x0, y1 - y0), // +Z
        };
        foreach (var (o, xv, yv, u, v) in defs)
        {
            if (u <= 1e-9 || v <= 1e-9) continue;
            var f = new GeoFace
            {
                Origin = o, XVector = xv, YVector = yv,
                Normal = new[] { xv[1] * yv[2] - xv[2] * yv[1], xv[2] * yv[0] - xv[0] * yv[2], xv[0] * yv[1] - xv[1] * yv[0] },
                Envelope = new[] { 0, 0, u, v },
                Area = u * v,
                OuterVertices = new List<double[]>
                {
                    new[] { o[0], o[1], o[2] },
                    new[] { o[0] + u * xv[0], o[1] + u * xv[1], o[2] + u * xv[2] },
                    new[] { o[0] + u * xv[0] + v * yv[0], o[1] + u * xv[1] + v * yv[1], o[2] + u * xv[2] + v * yv[2] },
                    new[] { o[0] + v * yv[0], o[1] + v * yv[1], o[2] + v * yv[2] },
                },
            };
            geo.Faces.Add(f);
            foreach (var c in f.OuterVertices) geo.Vertices.Add(c);
        }
        return geo;
    }

    private static int DominantCreatedPhase(List<Element> elements)
    {
        var votes = new Dictionary<int, int>();
        foreach (var e in elements)
        {
            int phase = e.FirstPositiveCreatedPhase;
            if (phase > 0) votes[phase] = votes.GetValueOrDefault(phase) + 1;
        }
        int dominant = -1, count = 0;
        foreach (var (phase, votesForPhase) in votes)
            if (votesForPhase > count)
            {
                dominant = phase;
                count = votesForPhase;
            }
        return dominant;
    }

    /// <summary>
    /// Constant/default parameters the Revit API reports on views, datums and dimensions, each
    /// constant for the whole file.
    /// </summary>
    internal static void AddViewAndDatumDefaults(RevitFileInfo info, Action<Element>? archiveParameters, ParsingState? state = null)
    {
        // VIEW_PHASE: views report the model's dominant phase - derive it as the most common
        // PHASE_CREATED value across all elements.
        int? domPhase = null;

        var existing = new Dictionary<int, int>();
        var additions = new List<Parameter>();
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            if (e.CategoryId is not int c) continue;
            bool view = ViewCategories.Contains(c);
            bool datum = c is -2000530 or -2000220 or -2000240;
            bool dimension = c is -2000260 or -2000261 or -2000262 || e.Dimension != null;
            if (!view && !datum && !dimension && c is not (-2009645 or -2000045)) continue;
            existing.Clear();
            var archived = archiveParameters != null ? e.ReadParameters as Element.IArchivedParameters : null;
            if (archived == null || !archived.TryIndexBuiltIns(existing))
            {
                archived = null;
                foreach (var p in e.ReadParameters) existing.TryAdd(p.Id, 0);
            }
            additions.Clear();
            void Add(int id, string name, StorageType st, object val)
            {
                if (!existing.ContainsKey(id)) { additions.Add(BipHelpers.MakeBipParam(id, name, st, val)); return; }
                // A placeholder that a field table left (no stored value) takes the constant, as it did before the placeholder existed.
                // Only for a file read by its own schema: a 2022 file keeps its earlier output.
                if (state?.ReadsOwnLayout == true) FillPlaceholder(e, id, st, val);
            }

            if (view)
            {
                Add(-1005176, "VIEW_TEMPLATE", StorageType.ElementId, -1);
                Add(-1005199, "VIEW_TEMPLATE_FOR_SCHEDULE", StorageType.ElementId, -1);
                Add(-1005182, "VIEW_DEPENDENCY", StorageType.String, "Независимый");
                Add(-1011003, "VIEW_PARTS_VISIBILITY", StorageType.Integer, 1); // show original
                Add(-1005163, "VIEW_DISCIPLINE", StorageType.Integer, 1); // architectural
                Add(-1005333, "VIEW_GRAPH_SUN_PATH", StorageType.Integer, 0);
                Add(-1012202, "VIEWER_VOLUME_OF_INTEREST_CROP", StorageType.ElementId, -1);
                Add(-1005254, "VIEWPORT_ATTR_ORIENTATION_ON_SHEET", StorageType.Integer, 0);
                domPhase ??= DominantCreatedPhase(info.Elements);
                if (domPhase > 0)
                    Add(-1012102, "VIEW_PHASE", StorageType.ElementId, domPhase.Value);
            }
            if (datum) // ref planes / grids / levels
                Add(-1012201, "DATUM_VOLUME_OF_INTEREST", StorageType.ElementId, -1);
            if (dimension)
            {
                Add(-1006477, "BASELINE_DIM_OFFSET", StorageType.Double, 0.0);
                Add(-1004515, "DIM_LEADER", StorageType.Integer, 1);
            }
            if (c == -2009645) // analytical nodes
                Add(-1013446, "ANALYTICAL_MODEL_NODES_MARK", StorageType.Integer, 0);
            if (c == -2000045) // sketch lines: constant curve defaults ( in the export)
            {
                Add(-1006009, "CURVE_LEVEL", StorageType.ElementId, -1);
                Add(-1006008, "CURVE_HEIGHT_OFFSET", StorageType.Double, 0.0);
                Add(-1006007, "CURVE_IS_SLOPE_DEFINING", StorageType.Integer, 0);
                Add(-1006006, "DEFINES_CONSTANT_HEIGHT", StorageType.Integer, 0);
                Add(-1006015, "CURVE_PARAM_STEEL_CANTILEVER", StorageType.Double, 0.0);
                Add(-1006014, "CURVE_PARAM_CONCRETE_CANTILEVER", StorageType.Double, 0.0);
                Add(-1009523, "ANALYTICAL_MODEL_SKETCH_PROJECTION", StorageType.Integer, -6);
                Add(-1009522, "ANALYTICAL_MODEL_SKETCH_ALIGNMENT_METHOD", StorageType.Integer, 0);
                Add(-1152343, "ANALYTICAL_MODEL_MANUALLY_ADJUSTED", StorageType.Integer, 0);
                Add(-1006016, "ROOF_SLOPE", StorageType.Double, 1.0 / 12.0);
            }
            if (c == -2000530) // CLines: subcategory always reports the CLines category itself
                Add(-1006220, "CLINE_SUBCATEGORY", StorageType.ElementId, -2000530);

            if (additions.Count == 0) continue;
            if (archived != null) archived.AppendDefaults(CollectionsMarshal.AsSpan(additions));
            else e.Parameters.AddRange(additions);
        }
    }

    /// <summary>
    /// Apply decoded 0x085A HVACLoadSpaceType energy-load parameters as Double parameters on the
    /// owning space-type element.
    /// </summary>
    private static void ApplyHvacSpaceTypeParams(ParsingState? state, IReadOnlyDictionary<int, Element> byId)
    {
        if (state == null || state.HvacSpaceTypeParams.Count == 0) return;

        foreach (var (eid, vals) in state.HvacSpaceTypeParams)
        {
            if (!byId.TryGetValue((int)eid, out var e)) continue;
            var existing = new HashSet<int>();
            foreach (var p in e.Parameters) existing.Add(p.Id);
            foreach (var (bip, v) in vals)
            {
                if (existing.Contains(bip)) continue;
                BipNames.Lookup.TryGetValue(bip, out string? name);
                e.Parameters.Add(BipHelpers.MakeBipParam(bip, name ?? bip.ToString(), StorageType.Double, v));
            }

            // Schedule element references (power / occupancy / lighting).
            if (state.HvacScheduleRefs.TryGetValue(eid, out var sch))
            {
                void AddRef(int bip, string name, int val)
                {
                    if (!existing.Contains(bip) && val > 0)
                        e.Parameters.Add(BipHelpers.MakeBipParam(bip, name, StorageType.ElementId, val));
                }
                AddRef(-1114351, "SPACE_POWER_SCHEDULE_PARAM", sch.Power);
                AddRef(-1114349, "SPACE_OCCUPANCY_SCHEDULE_PARAM", sch.Occupancy);
                AddRef(-1114350, "SPACE_LIGHTING_SCHEDULE_PARAM", sch.Lighting);
            }

            // Outdoor airflow standard enum - 0 (ASHRAE default) across all space types.
            if (!existing.Contains(-1154687))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1154687, "ROOM_OUTDOOR_AIRFLOW_STANDARD_PARAM", StorageType.Integer, 0));
        }
    }

    /// <summary>
    /// Emit CURVE_ELEM_LENGTH from the element's decoded location curve length (walls, model/sketch
    /// lines) when the binary body didn't already provide it.
    /// </summary>
    internal static void AddCurveLengths(RevitFileInfo info, Action<Element>? archiveParameters = null)
    {
        foreach (var e in info.Elements)
        {
            double len = 0;
            bool approximate = false;
            if (e.Location?.Length is double ll && ll > 1e-9) len = ll;
            // Mullions are straight bars along one axis: length = dominant bbox dimension.
            // Approximate - flagged below.
            else if (e.CategoryId == -2000171 && GeometryBox(e) is { Length: 6 } bb)
            {
                len = Math.Max(bb[3] - bb[0], Math.Max(bb[4] - bb[1], bb[5] - bb[2]));
                approximate = true;
            }
            if (len <= 1e-9) continue;
            if (AddGeometryDefault(e, archiveParameters, -1004005, "CURVE_ELEM_LENGTH", StorageType.Double, len, approximate))
                archiveParameters?.Invoke(e);
        }
    }

    public static void BuildDiscoveredElement(uint eid, ParsingState state, RevitFileInfo rvtInfo,
        HashSet<int>? parameterIds = null)
        => rvtInfo.Elements.Add(CreateDiscoveredElement(eid, state, parameterIds ?? new()));

    internal static Element CreateDiscoveredElement(uint eid, ParsingState state, HashSet<int> parameterIds)
    {
        var rec = state.Records[eid];
        var elem = new Element { Id = (int)eid, TypeId = -1, IsDiscovered = true };

        elem.UniqueId = BuildUniqueId(eid, state);

        elem.Name = ResolveElementName(eid, state);

        if (rec.CategoryId.HasValue)
        {
            elem.CategoryId = rec.CategoryId.Value;
            if (BuiltInCategoryNames.Lookup.TryGetValue(rec.CategoryId.Value, out var catName))
                elem.Category = catName;
        }

        GRepData? grepData = null;
        if (state.GrepBlocks.TryGetValue(eid, out grepData))
        {
            // The tight box of the record stays on the geometry; the element box comes from the
            // header outline (ApplyHeaderBoundingBoxes).
            elem.Geometry = OwnGeometry(eid, grepData, state);
            elem.LightSourceGeometry = BuildLightSourceGeometry(grepData, state);
            ExpandInstanceGeometry(elem, grepData, state);
        }

        if (rec.References.Count > 0)
        {
            elem.SetReferences(SignedIds(rec.ReferenceIds), state.KeepExportProvenance);
            elem.ReferencesBehindDoubles = rec.ReferencesBehindDoubles;
        }

        parameterIds.Clear();
        // Body BIP entries
        foreach (var b in rec.BipParams)
        {
            if (b.BipId == 0 && !b.Value.HasValue) continue;
            BipNames.Lookup.TryGetValue(b.BipId, out string? bipName);
            var param = BipHelpers.MakeBipParam(b.BipId, bipName, null, null);
            if (param.StorageType == StorageType.Double && state.TryReadBipDoubles(eid, out var dblMap) && dblMap.TryGetValue(b.BipId, out double dv))
                param.Value = Parameter.BoxParsedValue(dv);
            else if ((param.StorageType == StorageType.Integer || param.StorageType == StorageType.ElementId)
                && state.TryReadBipInts(eid, out var intMap) && intMap.TryGetValue(b.BipId, out int iv))
                param.Value = Parameter.BoxParsedValue(iv);
            else
                param.Value = b.Value is int value ? Parameter.BoxParsedValue(value) : null;
            elem.Parameters.Add(param);
            parameterIds.Add(param.Id);
        }

        AddBipDoubles(elem, eid, state, parameterIds);
        AddBipInts(elem, eid, state, parameterIds);
        AddBaseFields(elem, eid, state, parameterIds);
        AttachFamilyCutGeometry(elem, eid, state);

        if (grepData != null)
            AddComputedBipsFromGeometry(elem, grepData, state);

        AddBboxDimensionsIfMissing(elem, state);
        BuildLocationCurve(elem, eid, state);
        BuildInstanceTransform(elem, eid, state);
        ExpandTransformOnlyInstanceGeometry(elem, eid, state);
        AttachDimension(elem, eid, state);
        AttachSketchCurve(elem, eid, state);

        ApplyOwnWallPlanarBody(elem, state);
        LeavePlacedFacesToDemand(elem, eid, grepData, state, transformOnly: true);
        LeaveUndrawnFacesToDemand(elem, eid, state);
        return elem;
    }

    public static void BuildBlockOnlyElement(uint bid, ParsingState state, RevitFileInfo rvtInfo,
        HashSet<int>? parameterIds = null)
    {
        var elem = new Element { Id = (int)bid, TypeId = -1, IsBlockOnly = true };
        elem.UniqueId = BuildUniqueId(bid, state);

        elem.Name = ResolveElementName(bid, state);

        GRepData? grepData = null;
        if (state.GrepBlocks.TryGetValue(bid, out grepData))
        {
            // The tight box of the record stays on the geometry; the element box comes from the
            // header outline (ApplyHeaderBoundingBoxes).
            elem.Geometry = OwnGeometry(bid, grepData, state);
            elem.LightSourceGeometry = BuildLightSourceGeometry(grepData, state);
            ExpandInstanceGeometry(elem, grepData, state);
        }

        parameterIds ??= new HashSet<int>();
        parameterIds.Clear();
        AddBipDoubles(elem, bid, state, parameterIds);
        AddBaseFields(elem, bid, state, parameterIds);
        AttachFamilyCutGeometry(elem, bid, state);

        if (grepData != null)
            AddComputedBipsFromGeometry(elem, grepData, state);

        AddBboxDimensionsIfMissing(elem, state);
        AttachDimension(elem, bid, state);
        AttachSketchCurve(elem, bid, state);

        ApplyOwnWallPlanarBody(elem, state);
        LeavePlacedFacesToDemand(elem, bid, grepData, state, transformOnly: false);
        LeaveUndrawnFacesToDemand(elem, bid, state);
        rvtInfo.Elements.Add(elem);
    }

    /// <summary>
    /// Attach the exact FamilySymbol void operand irrespective of how the symbol element was
    /// discovered.
    /// </summary>
    internal static void AttachFamilyCutGeometry(Element elem, uint elementId, ParsingState state)
    {
        // The scene uses the already resolved visible faces. The cutting operand itself
        // is needed by IFC, which constructs its own host representation.
        if (state.KeepExportProvenance && state.FamilyCutGreps.TryGetValue(elementId, out var familyCut))
        {
            elem.FamilyCutGeometry = BuildGeometryData(familyCut, state.SeparateFacesWithDistinctOpenings);
            elem.FamilyCutClosurePlaneOrigin = familyCut.FamilyClosurePlaneOrigin;
            elem.FamilyCutClosurePlaneNormal = familyCut.FamilyClosurePlaneNormal;
        }
        if (state.FamilyCutLoops.TryGetValue(elementId, out var familyCutLoops))
            elem.FamilyCutLoops = familyCutLoops;
        if (state.FamilySymbolCutLoopCounts.TryGetValue(elementId, out int cutLoopCount))
            elem.SerializedCutLoopCount = cutLoopCount;
        if (state.HostCuttingElementIds.TryGetValue(elementId, out var cuttingElementIds))
            elem.CuttingElementIds = cuttingElementIds.Select(id => (int)id).ToList();
        if (state.HostCutOutSteps.TryGetValue(elementId, out var cutOutSteps)
            && (!state.HostCutOutStepsFromLayoutSearch.Contains(elementId)
                || elem.ReadReferences is { } hostReferences && cutOutSteps.All(step => hostReferences.Contains(step.ElementId))))
            elem.CutOutSteps = cutOutSteps;
    }

    /// <summary>
    /// Attach only schema-decoded Grid datum lines. The 0x083C owner and the DatumPlane fields are
    /// authoritative, so category propagation cannot introduce non-grid elements and no line is
    /// synthesized from a bounding box.
    /// </summary>
    private static void ApplyGridDatums(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.GridDatums.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (!state.GridDatums.TryGetValue((uint)element.Id, out var datum)) continue;
            double dx = datum.EndPoint[0] - datum.StartPoint[0];
            double dy = datum.EndPoint[1] - datum.StartPoint[1];
            double dz = datum.EndPoint[2] - datum.StartPoint[2];
            double length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!(length > 0) || !double.IsFinite(length)) continue;

            element.CategoryId = -2000220;
            element.Category = BuiltInCategoryNames.Lookup.TryGetValue(-2000220, out var category)
                ? category : "OST_Grids";
            // DatumPlane.m_text is the authored Grid.Name / DATUM_TEXT value. The grid type element
            // has its own name (the grid-head annotation style) and must never replace this
            // instance mark during later type-name propagation.
            element.Name = datum.Name;
            var datumText = element.Parameters.FirstOrDefault(parameter => parameter.Id == -1008000);
            if (datumText == null)
            {
                element.Parameters.Add(BipHelpers.MakeBipParam(
                    -1008000, "DATUM_TEXT", StorageType.String, datum.Name));
            }
            else
            {
                datumText.StorageType = StorageType.String;
                datumText.Value = datum.Name;
                datumText.Definition = new Definition
                {
                    Id = -1008000,
                    BuiltInParameter = "DATUM_TEXT",
                    Name = "DATUM_TEXT",
                };
            }
            element.Location = new LocationCurve
            {
                CurveType = "Line",
                StartPoint = datum.StartPoint.ToArray(),
                EndPoint = datum.EndPoint.ToArray(),
                Direction = GridDirection(datum.XVector, dx, dy, dz, length),
                Length = length,
            };
            element.SerializedGridLevelInterval = datum.LevelInterval;
            if (datum.Envelope is { Length: 4 } envelope && datum.Origin is { Length: 3 } origin
                && datum.XVector is { Length: 3 } xVector && datum.YVector is { Length: 3 } yVector)
                element.GridPlane = new GridPlaneData(envelope, origin, xVector, yVector);
        }
    }

    /// <summary>
    /// Attach decoded Level datum planes. A level keeps its plane only when its own block decoded
    /// exactly once, like the grid datum path above. Grid center categories ride on RevitFileInfo
    /// instead of the elements: instance TypeIds are not assigned yet when this runs.
    /// </summary>
    private static void ApplyLevelDatums(RevitFileInfo info, ParsingState? state)
    {
        if (state == null) return;
        foreach (var element in info.Elements)
        {
            if (!state.LevelDatums.TryGetValue((uint)element.Id, out var levelEntry)) continue;
            if (levelEntry is not { BlockCount: 1, Datum: not null }) continue;
            var datum = levelEntry.Datum;
            if (datum.Envelope is { Length: 4 } envelope && datum.Origin is { Length: 3 } origin
                && datum.XVector is { Length: 3 } xVector && datum.YVector is { Length: 3 } yVector)
                element.LevelPlane = new GridPlaneData(envelope, origin, xVector, yVector);
        }
    }

    /// <summary>
    /// The unit direction of a grid line: the plane's stored X vector when it runs along the line
    /// (the sign of a zero component is kept, Revit prints it into the GlobalId of the
    /// IfcGrid), else the one from the end points.
    /// </summary>
    internal static double[] GridDirection(double[]? stored, double dx, double dy, double dz, double length)
    {
        if (stored is { Length: 3 } && stored.All(double.IsFinite))
        {
            double storedLength = Math.Sqrt(stored[0] * stored[0] + stored[1] * stored[1] + stored[2] * stored[2]);
            if (storedLength > 0 && stored[0] * dx + stored[1] * dy + stored[2] * dz > 0)
                return Math.Abs(storedLength - 1) < 1e-9
                    ? [stored[0], stored[1], stored[2]]
                    : [stored[0] / storedLength, stored[1] / storedLength, stored[2] / storedLength];
        }
        return [dx / length, dy / length, dz / length];
    }

    /// <summary>
    /// Applies a type name only when a wall instance has a distinct, resolved same-category type
    /// element and that type owns exactly one 0xFFFF0200 block with a valid terminal name.
    /// </summary>
    internal static void ApplyValidatedWallTypeNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<int, Element> elementsById,
        IReadOnlyDictionary<uint, (int BlockCount, string? TerminalName)> source,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams)
    {
        const int WallsCategoryId = -2000011;
        var validatedTypeNames = new Dictionary<int, string>();
        var validatedInstanceNames = new Dictionary<int, string>();
        foreach (Element instance in elements)
        {
            if (instance.CategoryId != WallsCategoryId
                || !nativeParams.TryGetValue(
                    (uint)instance.Id, out var instanceNativeParams)
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_WallAttributesId", out int serializedTypeId)
                || serializedTypeId <= 0
                || serializedTypeId == instance.Id
                || !elementsById.TryGetValue(
                    serializedTypeId, out Element? typeElement)
                || typeElement.CategoryId != WallsCategoryId
                || !source.TryGetValue(
                    (uint)typeElement.Id, out var typeSource)
                || typeSource.BlockCount != 1
                || string.IsNullOrWhiteSpace(typeSource.TerminalName))
                continue;
            validatedTypeNames[typeElement.Id] = typeSource.TerminalName;
            validatedInstanceNames[instance.Id] = typeSource.TerminalName;
        }

        foreach (var (typeId, typeName) in validatedTypeNames)
            elementsById[typeId].Name = typeName;
        foreach (var (instanceId, typeName) in validatedInstanceNames)
            elementsById[instanceId].Name = typeName;
    }

    /// <summary>
    /// The serialized type relationship comes exclusively from the instance's own
    /// m_floorAttributesId.
    /// </summary>
    internal static void ApplyValidatedFloorTypeReferenceNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<int, Element> elementsById,
        IReadOnlyDictionary<uint, (int BlockCount, string? TerminalName)> source,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        ParsingState? hostState = null)
    {
        const int FloorsCategoryId = -2000032;
        const int StructuralFoundationCategoryId = -2001300;
        var occurrences = new Dictionary<int, int>();
        foreach (Element element in elements)
        {
            occurrences[element.Id] = occurrences.GetValueOrDefault(element.Id) + 1;
            element.ValidatedFloorOwnTypeName = null;
            element.ValidatedFloorTypeReferenceName = null;
            element.ValidatedFloorTypeReferenceIsExplicit = false;
            element.ValidatedFloorTypeReferenceIsBlocked = false;
        }

        foreach (Element instance in elements)
        {
            if (instance.CategoryId is not (FloorsCategoryId or StructuralFoundationCategoryId)
                || !nativeParams.TryGetValue(
                    (uint)instance.Id, out var instanceNativeParams)
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_floorAttributesId", out int serializedTypeId)
                || serializedTypeId <= 0
                || serializedTypeId == instance.Id
                || !elementsById.TryGetValue(
                    serializedTypeId, out Element? typeElement)
                || typeElement.CategoryId is not (FloorsCategoryId or StructuralFoundationCategoryId))
                continue;

            ExactIfcStringParameterResult explicitReference =
                ExactIfcStringParameterResolver.ResolveReference(
                    instance, typeElement);
            if (explicitReference.State == ExactIfcStringParameterState.Blocked)
            {
                instance.ValidatedFloorTypeReferenceIsBlocked = true;
                continue;
            }

            if (explicitReference.State == ExactIfcStringParameterState.Value)
            {
                instance.ValidatedFloorTypeReferenceName = explicitReference.Value;
                instance.ValidatedFloorTypeReferenceIsExplicit = true;
                continue;
            }

            // The own SymbolInfo name of the type, kept apart: the legacy profile still names a floor by the terminal string.
            if (hostState != null
                && TryGetAgreedHostType(typeElement, occurrences.GetValueOrDefault(typeElement.Id), hostState, out var hostType)
                && !string.IsNullOrWhiteSpace(hostType.TypeName))
                instance.ValidatedFloorOwnTypeName = hostType.TypeName;

            if (source.TryGetValue(
                    (uint)typeElement.Id, out var typeSource)
                && typeSource.BlockCount == 1
                && !string.IsNullOrWhiteSpace(typeSource.TerminalName))
                instance.ValidatedFloorTypeReferenceName = typeSource.TerminalName;
        }
    }

    /// <summary>Applies the exact family-symbol type name to curtain-wall mullion instances.</summary>
    internal static void ApplyValidatedMemberTypeNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<int, Element> elementsById,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        IReadOnlyDictionary<uint, string> elementNameTable,
        IReadOnlyDictionary<uint, string> nativeElementNames)
    {
        const int CurtainWallMullionsCategoryId = -2000171;
        foreach (Element instance in elements)
        {
            if (instance.CategoryId != CurtainWallMullionsCategoryId
                || !nativeParams.TryGetValue(
                    (uint)instance.Id, out var instanceNativeParams)
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_masterSymbolId", out int masterSymbolId)
                || masterSymbolId <= 0
                || masterSymbolId == instance.Id
                || instance.TypeId != masterSymbolId
                || instance.FamilyTypeId != masterSymbolId
                || !elementsById.TryGetValue(
                    masterSymbolId, out Element? masterSymbol)
                || masterSymbol.CategoryId != CurtainWallMullionsCategoryId
                || !elementNameTable.TryGetValue(
                    (uint)masterSymbolId, out string? tableName)
                || string.IsNullOrWhiteSpace(tableName)
                || !nativeElementNames.TryGetValue(
                    (uint)masterSymbolId, out string? nativeName)
                || !string.Equals(tableName, nativeName, StringComparison.Ordinal)
                || !string.Equals(
                    tableName, masterSymbol.Name, StringComparison.Ordinal))
                continue;
            instance.Name = tableName;
        }
    }

    // Late native type canonicalization must not leave an earlier type's name on a door.
    internal static void ApplyValidatedDoorTypeNames(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var instance in elements)
        {
            if (instance.CategoryId != -2000023 || instance.Id <= 0
                || !unique.TryGetValue(instance.Id, out var own) || !ReferenceEquals(own, instance)
                || !state.FamilyInstanceSymbolIds.TryGetValue((uint)instance.Id, out var link)
                || link is not { BlockCount: 1, TypeId: > 0 } || link.TypeId == instance.Id
                || !unique.TryGetValue(link.TypeId.Value, out var type) || type.CategoryId != instance.CategoryId
                || !state.FamilySymbolNames.TryGetValue((uint)type.Id, out var name)
                || name.BlockCount != 1 || string.IsNullOrWhiteSpace(name.Name))
                continue;
            type.Name = name.Name;
            instance.Name = name.Name;
        }
    }

    /// <summary>
    /// Applies a ceiling type name only through a distinct, resolved same-category TypeId whose
    /// type owns exactly one 0xFFFF0286 block with a valid terminal name.
    /// </summary>
    internal static void ApplyValidatedCeilingTypeNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<int, Element> elementsById,
        IReadOnlyDictionary<uint, (int BlockCount, string? TerminalName)> source)
    {
        const int CeilingsCategoryId = -2000038;
        var validatedTypeNames = new Dictionary<int, string>();
        var validatedInstanceNames = new Dictionary<int, string>();
        foreach (Element instance in elements)
        {
            if (instance.CategoryId != CeilingsCategoryId
                || instance.TypeId <= 0
                || instance.TypeId == instance.Id
                || !elementsById.TryGetValue(
                    instance.TypeId, out Element? typeElement)
                || typeElement.CategoryId != CeilingsCategoryId
                || !source.TryGetValue(
                    (uint)typeElement.Id, out var typeSource)
                || typeSource.BlockCount != 1
                || string.IsNullOrWhiteSpace(typeSource.TerminalName))
                continue;
            validatedTypeNames[typeElement.Id] = typeSource.TerminalName;
            validatedInstanceNames[instance.Id] = typeSource.TerminalName;
        }

        foreach (var (typeId, typeName) in validatedTypeNames)
            elementsById[typeId].Name = typeName;
        foreach (var (instanceId, typeName) in validatedInstanceNames)
            elementsById[instanceId].Name = typeName;
    }

    /// <summary>
    /// The relationship must be the exact class-642 link previously carried from the occurrence's
    /// own block.
    /// </summary>
    internal static void ApplyValidatedCeilingTypeReferenceNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<uint, (int BlockCount, string? TerminalName)> source,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        FastMap<uint, ushort> classIds,
        IReadOnlyDictionary<int, Element>? uniqueElementsById = null)
    {
        const int CeilingsCategoryId = -2000038;
        uniqueElementsById ??= BuildUniqueElementIndex(elements);
        foreach (Element element in elements)
        {
            element.ValidatedCeilingTypeReferenceName = null;
            element.ValidatedCeilingTypeReferenceIsExplicit = false;
            element.ValidatedCeilingTypeReferenceIsBlocked = false;
        }

        foreach (Element instance in elements)
        {
            if (instance.CategoryId != CeilingsCategoryId
                || !uniqueElementsById.TryGetValue(
                    instance.Id, out Element? uniqueInstance)
                || !ReferenceEquals(uniqueInstance, instance)
                || !classIds.TryGetValue(
                    (uint)instance.Id, out ushort instanceClassId)
                || instanceClassId != 642
                || !nativeParams.TryGetValue(
                    (uint)instance.Id, out var instanceNativeParams)
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_id", out int serializedOwnerId)
                || serializedOwnerId != instance.Id
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_ceilingAttributesId", out int serializedTypeId)
                || instance.SerializedCeilingTypeId != serializedTypeId
                || serializedTypeId <= 0
                || serializedTypeId == instance.Id
                || !uniqueElementsById.TryGetValue(
                    serializedTypeId, out Element? typeElement)
                || typeElement.CategoryId != CeilingsCategoryId)
                continue;

            ExactIfcStringParameterResult explicitReference =
                ExactIfcStringParameterResolver.ResolveReference(
                    instance, typeElement);
            if (explicitReference.State == ExactIfcStringParameterState.Blocked)
            {
                instance.ValidatedCeilingTypeReferenceIsBlocked = true;
                continue;
            }

            if (explicitReference.State == ExactIfcStringParameterState.Value)
            {
                instance.ValidatedCeilingTypeReferenceName = explicitReference.Value;
                instance.ValidatedCeilingTypeReferenceIsExplicit = true;
                continue;
            }

            if (source.TryGetValue(
                    (uint)typeElement.Id, out var typeSource)
                && typeSource.BlockCount == 1
                && !string.IsNullOrWhiteSpace(typeSource.TerminalName))
                instance.ValidatedCeilingTypeReferenceName = typeSource.TerminalName;
        }
    }

    /// <summary>
    /// Unlike the host-object (wall/floor/ceiling) mechanisms, a window's type is a FamilySymbol,
    /// not a same-category typed value block.
    /// </summary>
    internal static void ApplyValidatedWindowTypeReferenceNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<int, Element> elementsById,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        IReadOnlyDictionary<uint, string> elementNameTable)
    {
        const int WindowsCategoryId = -2000014;
        foreach (Element element in elements)
        {
            element.ValidatedWindowTypeReferenceName = null;
            element.ValidatedWindowTypeReferenceIsExplicit = false;
            element.ValidatedWindowTypeReferenceIsBlocked = false;
        }

        foreach (Element instance in elements)
        {
            if (instance.CategoryId != WindowsCategoryId
                || !nativeParams.TryGetValue(
                    (uint)instance.Id, out var instanceNativeParams)
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_masterSymbolId", out int serializedTypeId)
                || serializedTypeId <= 0
                || serializedTypeId == instance.Id
                || !elementsById.TryGetValue(
                    serializedTypeId, out Element? typeElement)
                || typeElement.CategoryId != WindowsCategoryId)
                continue;

            ExactIfcStringParameterResult explicitReference =
                ExactIfcStringParameterResolver.ResolveReference(
                    instance, typeElement);
            if (explicitReference.State == ExactIfcStringParameterState.Blocked)
            {
                instance.ValidatedWindowTypeReferenceIsBlocked = true;
                continue;
            }

            if (explicitReference.State == ExactIfcStringParameterState.Value)
            {
                instance.ValidatedWindowTypeReferenceName = explicitReference.Value;
                instance.ValidatedWindowTypeReferenceIsExplicit = true;
                continue;
            }

            if (elementNameTable.TryGetValue(
                    (uint)serializedTypeId, out var tableName)
                && !string.IsNullOrWhiteSpace(tableName))
                instance.ValidatedWindowTypeReferenceName = tableName;
        }
    }

    /// <summary>
    /// The BuiltInCategory ids IfcExporter.MapCategoryToIfcType classifies as
    /// IFCBUILDINGELEMENTPROXY.
    /// </summary>
    private static readonly HashSet<int> ProxyCategoryIds = new()
    {
        -2000151, // OST_GenericModel
        -2000181, // OST_Cornices
        -2001350, // OST_SpecialityEquipment
        -2001370,
        -2008081,
        -2001040, // OST_ElectricalEquipment
        -2001360, // OST_Planting / RPC
        -2003400, // OST_Mass
        -2000340, // OST_GenericModel (legacy id)
        -2000083, // OST_StructConnectionBolts
        -2001352, // OST_MechanicalEquipment
    };

    /// <summary>
    /// The residual gap is proxies with no own decoded m_masterSymbolId at all - a different,
    /// honest coverage gap, not this mechanism's to close.
    /// </summary>
    internal static void ApplyValidatedProxyTypeReferenceNames(
        IReadOnlyList<Element> elements,
        IReadOnlyDictionary<int, Element> elementsById,
        IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        IReadOnlyDictionary<uint, string> elementNameTable)
    {
        foreach (Element element in elements)
        {
            element.ValidatedProxyTypeReferenceName = null;
            element.ValidatedProxyTypeReferenceIsExplicit = false;
            element.ValidatedProxyTypeReferenceIsBlocked = false;
        }

        foreach (Element instance in elements)
        {
            if (instance.CategoryId is not int instanceCategoryId
                || !ProxyCategoryIds.Contains(instanceCategoryId)
                || !nativeParams.TryGetValue(
                    (uint)instance.Id, out var instanceNativeParams)
                || !instanceNativeParams.Fields.TryGetValue(
                    "m_masterSymbolId", out int serializedTypeId)
                || serializedTypeId <= 0
                || serializedTypeId == instance.Id
                || !elementsById.TryGetValue(
                    serializedTypeId, out Element? typeElement)
                || typeElement.CategoryId != instanceCategoryId)
                continue;

            ExactIfcStringParameterResult explicitReference =
                ExactIfcStringParameterResolver.ResolveReference(
                    instance, typeElement);
            if (explicitReference.State == ExactIfcStringParameterState.Blocked)
            {
                instance.ValidatedProxyTypeReferenceIsBlocked = true;
                continue;
            }

            if (explicitReference.State == ExactIfcStringParameterState.Value)
            {
                instance.ValidatedProxyTypeReferenceName = explicitReference.Value;
                instance.ValidatedProxyTypeReferenceIsExplicit = true;
                continue;
            }

            if (elementNameTable.TryGetValue(
                    (uint)serializedTypeId, out var tableName)
                && !string.IsNullOrWhiteSpace(tableName))
                instance.ValidatedProxyTypeReferenceName = tableName;
        }
    }

    /// <summary>
    /// Extends the already-cleared proxy Reference pass with WallSweep's own type relation and
    /// CorniceAttr's own SymbolInfo. Public names, type ids and IFC identity remain unchanged;
    /// unvalidated owners retain the previous fallback.
    /// </summary>
    internal static void ApplyValidatedWallSweepTypeReferenceNames(IReadOnlyList<Element> elements, ParsingState state)
    {
        var candidates = state.WallSweepTypeIds.Where(pair => pair.Key > 0
            && pair.Value is { BlockCount: 1, TypeId: > 0 }).ToList();
        var needed = candidates.Select(pair => (int)pair.Key)
            .Concat(candidates.Select(pair => pair.Value.TypeId!.Value)).ToHashSet();
        var byId = elements.Where(element => needed.Contains(element.Id))
            .GroupBy(element => element.Id).ToDictionary(group => group.Key, group => group.ToList());
        foreach (var (owner, validation) in candidates)
        {
            int typeId = validation.TypeId!.Value;
            if (!byId.TryGetValue((int)owner, out var instances) || instances.Count != 1
                || !byId.TryGetValue(typeId, out var types) || types.Count != 1
                || owner == (uint)typeId || instances[0].CategoryId != -2000181 || types[0].CategoryId != -2000181
                || !state.CorniceTypeNames.TryGetValue((uint)typeId, out var typeValidation)
                || typeValidation.BlockCount != 1 || string.IsNullOrWhiteSpace(typeValidation.Name))
                continue;
            Element instance = instances[0];
            var explicitReference = ExactIfcStringParameterResolver.ResolveReference(instance, types[0]);
            instance.ValidatedProxyTypeReferenceIsBlocked = explicitReference.State == ExactIfcStringParameterState.Blocked;
            instance.ValidatedProxyTypeReferenceIsExplicit = explicitReference.State == ExactIfcStringParameterState.Value;
            instance.ValidatedProxyTypeReferenceName = explicitReference.State switch
            {
                ExactIfcStringParameterState.Value => explicitReference.Value,
                ExactIfcStringParameterState.Blocked => null,
                _ => typeValidation.Name,
            };
        }
    }

    internal static void ApplyValidatedDistributionTypeReferenceNames(IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            element.ValidatedDistributionTypeReferenceName = null;
            element.ValidatedDistributionTypeReferenceIsExplicit = false;
            element.ValidatedDistributionTypeReferenceIsBlocked = false;
        }
        // Categories currently mapped to flow terminals/segments/fittings/controllers by the IFC
        // exporter.
        var candidates = elements.Where(element => element.CategoryId is -2001160 or -2001120
            or -2008013 or -2008044 or -2008049 or -2008093 or -2008075
            or -2008000 or -2008016 or -2008099 or -2008128 or -2008055 or -2008126).ToList();
        var needed = candidates.Select(element => element.Id).ToHashSet();
        foreach (var element in candidates)
            if (state.FamilyInstanceSymbolIds.TryGetValue((uint)element.Id, out var validation)
                && validation is { BlockCount: 1, TypeId: > 0 }) needed.Add(validation.TypeId.Value);
        var byId = elements.Where(element => needed.Contains(element.Id)).GroupBy(element => element.Id)
            .ToDictionary(group => group.Key, group => group.ToList());
        foreach (var instance in candidates)
        {
            if (instance.Id <= 0 || byId[instance.Id].Count != 1
                || !state.FamilyInstanceSymbolIds.TryGetValue((uint)instance.Id, out var validation)
                || validation is not { BlockCount: 1, TypeId: > 0 } || validation.TypeId == instance.Id
                || !byId.TryGetValue(validation.TypeId.Value, out var types) || types.Count != 1
                || types[0].CategoryId != instance.CategoryId
                || !state.FamilySymbolNames.TryGetValue((uint)validation.TypeId.Value, out var typeValidation)
                || typeValidation.BlockCount != 1 || string.IsNullOrWhiteSpace(typeValidation.Name)) continue;
            var explicitReference = ExactIfcStringParameterResolver.ResolveReference(instance, types[0]);
            instance.ValidatedDistributionTypeReferenceIsBlocked = explicitReference.State == ExactIfcStringParameterState.Blocked;
            instance.ValidatedDistributionTypeReferenceIsExplicit = explicitReference.State == ExactIfcStringParameterState.Value;
            instance.ValidatedDistributionTypeReferenceName = explicitReference.State switch
            {
                ExactIfcStringParameterState.Value => explicitReference.Value,
                ExactIfcStringParameterState.Blocked => null,
                _ => typeValidation.Name,
            };
        }
    }

    private static readonly string[] MassFaceKeys =
        ["362:m_oDefiningFaceRefs", "1913:m_oDefiningFaceRefs", "1604:m_definingFaceRefs", "1623:m_definingFaceRefs"];

    /// <summary>The CoverType of each cover parameter that all of its faces agree on.</summary>
    private static (int ParamId, int TypeId)[]? RebarCovers(TfBlockDeserializer.NativeParams np)
    {
        List<(int, int)>? covers = null;
        foreach (var field in np.Fields)
            if (field.Value > 0 && field.Key.StartsWith(TfBlockDeserializer.RebarCoverKey, StringComparison.Ordinal))
                (covers ??= []).Add((int.Parse(field.Key.AsSpan(TfBlockDeserializer.RebarCoverKey.Length),
                    System.Globalization.CultureInfo.InvariantCulture), field.Value));
        covers?.Sort();
        return covers?.ToArray();
    }

    /// <summary>
    /// Attaches the own-root top-attachment flag to each uniquely materialized wall whose single
    /// SWall/ArcWall root was read exactly. Returns how many walls received a value.
    /// </summary>
    internal static int ApplyWallJoinedToTop(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        int applied = 0;
        foreach (Element element in elements)
        {
            element.SerializedWallJoinedToTop = null;
            element.SerializedWallJoinedToBase = null;
            element.SerializedWallTopAttachmentTargets = null;
            if (element.Id <= 0
                || element.CategoryId != -2000011
                || !unique.ContainsKey(element.Id)
                || !state.WallJoinedToTop.TryGetValue((uint)element.Id, out var source)
                || source.BlockCount != 1)
                continue;
            bool? read = source.JoinedToTop;
            // The exact step reader works on the layout of Revit 2022 only: a file read by its own schema takes the answer from the
            // fields its complete native walk stored (a JoinToRoofGStep with m_baseOrTop = 1 is the attachment of the top).
            if (read == null && state.ReadsOwnLayout && state.NativeParams.TryGetValue((uint)element.Id, out var native) && native.TailWalkComplete)
                read = native.Fields.GetValueOrDefault("2262:m_baseOrTop") == 1;
            if (read is not bool joinedToTop) continue;
            element.SerializedWallJoinedToTop = joinedToTop;
            element.SerializedWallJoinedToBase = source.JoinedToBase;
            if (source.JoinedToBase == true)
                SetParam(element, -1001118, "WALL_BOTTOM_IS_ATTACHED", StorageType.Integer, 1);
            if (joinedToTop) element.SerializedWallTopAttachmentTargets = source.Targets;
            if (joinedToTop)
                SetParam(element, -1001117, "WALL_TOP_IS_ATTACHED", StorageType.Integer, 1);
            applied++;
        }
        return applied;
    }

    /// <summary>
    /// Attaches the export id and the Revit UniqueId of every element whose ElemRec history and
    /// episode are read exactly (<see cref="ElementExportIds"/>).
    /// </summary>
    internal static (int Elements, int ReplacedUniqueIds) ApplyExportIds(
        IReadOnlyList<Element> elements, ParsingState state)
    {
        int applied = 0, replaced = 0;
        foreach (Element element in elements)
        {
            string? previousUniqueId = element.UniqueId;
            element.UniqueId = previousUniqueId;
            element.SerializedExportId = null;
            element.SerializedHandleExportId = null;
            // Id 0 is a valid ElemTable row (ProjectPhase / DimensionStyle) across wide and native R22 tables.
            if (element.Id < 0
                || state.ElemRecHistories is not { } histories
                || !histories.TryGetValue((uint)element.Id, out var history))
                continue;
            element.OriginalElementId = history.OriginalElementId;
            if (history.OriginalElementId < 0
                || ElementExportIds.EpisodeGuid(history, state.HistoryEpisodeGuids, state.EpisodeTableX) is not Guid episode)
                continue;
            ulong originalId = (ulong)history.OriginalElementId;
            element.SerializedExportId = ElementExportIds.ExportId(episode, originalId);
            if (element.ElementId >= 0)
                element.SerializedHandleExportId = ElementExportIds.ExportId(episode, (ulong)element.ElementId);
            if (state.KeepExportProvenance || previousUniqueId != null)
            {
                string uniqueId = ElementExportIds.UniqueId(episode, originalId);
                if (previousUniqueId != null && previousUniqueId != uniqueId) replaced++;
                element.UniqueId = uniqueId;
            }
            // Only the elements included in the scene need the formatted string.
            if (!state.KeepExportProvenance) element.DeferUniqueId();
            applied++;
        }
        return (applied, replaced);
    }

    /// <summary>
    /// Attaches the exact control joins of each uniquely materialized wall's own driver (<see
    /// cref="TfBlockDeserializer.ExtractWallEndJoins"/>).
    /// </summary>
    internal static int ApplyWallEndJoins(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        int applied = 0;
        foreach (Element element in elements)
        {
            element.SerializedWallEndJoins = null;
            if (element.Id <= 0
                || element.CategoryId != -2000011
                || !unique.ContainsKey(element.Id)
                || !state.WallEndJoins.TryGetValue((uint)element.Id, out var source)
                || source.BlockCount != 1
                || source.Joins is not { } joins)
                continue;
            element.SerializedWallEndJoins = joins;
            applied++;
        }
        return applied;
    }

    /// <summary>
    /// Attaches own-root material names to uniquely materialized elements and the ordered
    /// CompoundStructure layers to uniquely materialized OST_Ceilings types.
    /// </summary>
    internal static (int Materials, int CeilingTypes) ApplyCeilingFinishSource(
        IReadOnlyList<Element> elements, ParsingState state, IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        int materials = 0, ceilingTypes = 0;
        foreach (Element element in elements)
        {
            element.SerializedMaterialName = null;
            element.SerializedCeilingTypeLayers = null;
            if (element.Id <= 0 || !unique.ContainsKey(element.Id)) continue;
            if (state.MaterialNames.TryGetValue((uint)element.Id, out var material)
                && material.BlockCount == 1 && material.Name != null)
            {
                element.SerializedMaterialName = material.Name;
                materials++;
            }
            if (element.CategoryId == -2000038
                && state.CeilingCompoundStructureLayerSource.TryGetValue(
                    (uint)element.Id, out var ceiling)
                && ceiling.BlockCount == 1 && ceiling.Layers != null)
            {
                element.SerializedCeilingTypeLayers = ceiling.Layers;
                ceilingTypes++;
            }
        }
        return (materials, ceilingTypes);
    }

    /// <summary>The own HostObjAttr validation of a type element: its unique root, class and category agree with it, and its layers are decoded.</summary>
    private static bool TryGetAgreedHostType(Element element, int occurrences, ParsingState state,
        out (int BlockCount, ushort ClassId, RawCompoundStructureLayer[]? Layers, string? TypeName) validation)
    {
        validation = default;
        if (element.Id <= 0 || occurrences != 1 || element.IsBlockOnly
            || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root) || root.BlockCount != 1
            || !state.HostTypeCompoundStructures.TryGetValue((uint)element.Id, out validation)
            || validation.BlockCount != 1 || validation.ClassId != root.ClassId || validation.Layers == null)
            return false;
        return (root.ClassId, element.CategoryId, root.Discriminator) switch
        {
            (512, -2000011, _) or (646, -2000038, _) => true,
            (1915, -2000032, 0) or (1915, -2001300, 1) => true,
            // RoofAttributes (Basic Roof) and BuildingPadType: HostObjAttr and nothing of their
            // own.
            (3452, -2000035, _) or (571, -2001263, _) => true,
            _ => false,
        };
    }

    internal static int ApplyHostTypeCompoundStructures(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        int applied = 0;
        foreach (var element in elements)
        {
            element.SerializedHostTypeLayers = null;
            element.SerializedHostTypeShellLayers = null;
            element.SerializedHostTypeFields = null;
            element.SceneCeilingTypeThicknessFeet = null;
            element.SerializedVariableLayerIndex = null;
            element.ValidatedHostTypeLayerSetName = null;
            if (!unique.ContainsKey(element.Id)) continue;
            if (element.Id > 0 && !element.IsBlockOnly && element.CategoryId == -2000038
                && state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                && root is { BlockCount: 1, ClassId: 646 }
                && state.SceneCeilingTypeThicknessFeet.TryGetValue((uint)element.Id, out var thickness))
                element.SceneCeilingTypeThicknessFeet = thickness;
            bool agreed = TryGetAgreedHostType(element, 1, state, out var validation);
            // A wide file records the fields from the one own root of the type and keeps no validation of them.
            if (state.HostTypeFields.TryGetValue((uint)element.Id, out var typeFields)
                && (agreed || !state.HostTypeCompoundStructures.ContainsKey((uint)element.Id)))
                element.SerializedHostTypeFields = typeFields;
            if (!agreed) continue;
            element.SerializedHostTypeLayers = validation.Layers;
            if (state.HostTypeShellLayers.TryGetValue((uint)element.Id, out var shell))
                element.SerializedHostTypeShellLayers = shell;
            if (validation.ClassId is 3452 or 1915 && state.HostTypeVariableLayerIndices.TryGetValue((uint)element.Id, out int index))
                element.SerializedVariableLayerIndex = index;
            if (!string.IsNullOrWhiteSpace(validation.TypeName) && !string.IsNullOrEmpty(element.ValidatedSystemFamilyName))
                element.ValidatedHostTypeLayerSetName = $"{element.ValidatedSystemFamilyName}:{validation.TypeName}";
            applied++;
        }
        return applied;
    }

    // The width a basic wall type decodes from its own record; null for any other element.
    private static double? OwnBasicWallTypeWidth(ParsingState state, uint typeId)
    {
        if (!state.SystemTypeRoots.TryGetValue(typeId, out var root)
            || root.BlockCount != 1 || root.ClassId != 512) return null;
        if (!state.OwnSourceBasicWallWidths.TryGetValue(typeId, out double width))
        {
            if (!state.HostTypeCompoundStructures.TryGetValue(typeId, out var host)
                || host.BlockCount != 1 || host.ClassId != 512
                || !state.BasicWallTypeThicknessFeet.TryGetValue(typeId, out double? value)
                || value is not double stored) return null;
            width = stored;
        }
        return double.IsFinite(width) && width > 0 ? width : null;
    }

    internal static int ApplyBasicWallTypeThickness(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        // The width of a basic wall type is the one its own record decodes. The extent of its layer grid from the origin is not
        // that width: it leaves out the boundaries left of the origin, and a swept grid may not be validated at all.
        double? TypeWidth(int typeId) =>
            OwnBasicWallTypeWidth(state, (uint)typeId) is double value && value > 0 && value < 1e29 ? value : null;
        foreach (var element in elements)
        {
            element.ValidatedWallTypeThicknessFeet = null;
            // The type keeps its width whether or not a wall is linked to it. A swept envelope still measures the walls below,
            // but one of its boundaries can be a sweep's, so it is no width of the type.
            element.ValidatedBasicWallTypeWidthFeet = element.Id > 0 && !element.IsBlockOnly && unique.ContainsKey(element.Id)
                && !state.OwnSourceSweptBasicWallTypes.Contains((uint)element.Id) ? TypeWidth(element.Id) : null;
        }
        int applied = 0;
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly
                || element.CategoryId != -2000011 || element.SerializedSystemTypeId is not int typeId
                || !unique.ContainsKey(typeId)
                || OwnBasicWallTypeWidth(state, (uint)typeId) is not double width) continue;
            element.ValidatedWallTypeThicknessFeet = width;
            applied++;
        }
        return applied;
    }

    internal static int ApplyCompoundCeilingTypeThickness(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.ValidatedCeilingTypeThicknessFeet = null;
        }
        int applied = 0;
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly || element.CategoryId != -2000038
                || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                || root.BlockCount != 1 || root.ClassId != 646
                || !state.HostTypeCompoundStructures.TryGetValue((uint)element.Id, out var host)
                || host.BlockCount != 1 || host.ClassId != 646
                || !state.CompoundCeilingTypeThicknessFeet.TryGetValue((uint)element.Id, out double? value)
                || value is not double thickness || !double.IsFinite(thickness)) continue;
            element.ValidatedCeilingTypeThicknessFeet = thickness;
            applied++;
        }
        return applied;
    }

    internal static int ApplyValidatedSystemFamilyNames(
        IReadOnlyList<Element> elements, ParsingState state, Lookup.RevitSystemFamilyNames? names,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        foreach (var element in elements) { element.ValidatedSystemFamilyName = null; element.ValidatedMepFamilyName = null; }
        if (names == null) return 0;
        unique ??= BuildUniqueElementIndex(elements);
        int assigned = 0;
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id)
                || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                || root.BlockCount != 1 || root.ClassId == 0
                || Lookup.RevitSystemFamilyNames.KindOf(root.ClassId, root.Discriminator, element.CategoryId)
                    is not Lookup.SystemFamilyKind kind
                || names.Get(kind) is not string name) continue;
            if (kind is Lookup.SystemFamilyKind.PipeTypes or Lookup.SystemFamilyKind.FlexPipeRound
                or Lookup.SystemFamilyKind.PipeInsulation or Lookup.SystemFamilyKind.CableTrayWithFittings
                or Lookup.SystemFamilyKind.CableTrayWithoutFittings or Lookup.SystemFamilyKind.ConduitWithFittings
                or Lookup.SystemFamilyKind.ConduitWithoutFittings)
                element.ValidatedMepFamilyName = name;
            else
                element.ValidatedSystemFamilyName = name;
            assigned++;
        }
        return assigned;
    }

    internal static void ApplyValidatedStairOccurrenceNames(IReadOnlyList<Element> elements,
        Lookup.RevitSystemFamilyNames? names, IReadOnlyDictionary<int, Element>? unique = null)
    {
        foreach (var element in elements) element.ValidatedStairOccurrenceName = null;
        if (names?.StairOccurrenceName is not { Length: > 0 } name) return;
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            if (element.CategoryId != -2000120 || !unique.ContainsKey(element.Id)) continue;
            if (element.Id > 0 && !element.IsBlockOnly && element.CategoryId == -2000120 && element.RootClassName == "Stairs")
            {
                element.ValidatedStairOccurrenceName = name;
                continue;
            }
            if (element.Id <= 0 || element.IsBlockOnly || element.CategoryId != -2000120
                || element.SerializedOwnElementClassId != 3681 || element.SerializedStairCore is not { Length: > 0 }
                || !element.SerializedStairTypeLinkIsResolved || element.SerializedStairTypeId is not > 0
                || element.SerializedStairTypeId == element.Id
                || !unique.TryGetValue(element.SerializedStairTypeId.Value, out var type)
                || type.IsBlockOnly || type.CategoryId != -2000120 || type.SerializedStairsTypeClassId != 3742
                || string.IsNullOrWhiteSpace(type.ValidatedSystemFamilyName)) continue;
            element.ValidatedStairOccurrenceName = name;
        }
    }

    internal static void ApplyStairNameParameterScopes(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        foreach (var element in elements) element.SerializedStairNameParameters = null;
        if (state.StairNameParameterRoots.Count == 0) return;
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            if (element.Id <= 0 || element.IsBlockOnly
                || element.SerializedOwnElementClassId is not (3681 or 3708 or 3686 or 3727)
                || !unique.ContainsKey(element.Id)
                || !state.StairNameParameterRoots.TryGetValue((uint)element.Id, out var root)
                || root is not { BlockCount: 1, Input: { } input } || input.OwnerId != element.Id
                || !input.Values.RootParameterStoresComplete) continue;
            var scope = new List<Parameter>(); bool valid = true;
            var ids = new HashSet<int>();
            var rows = input.Values.Doubles.Select(row => (row.ParamId, StorageType.Double, (object)row.Value))
                .Concat(input.Values.Ints.Select(row => (row.ParamId, StorageType.Integer, (object)row.Value)))
                .Concat(input.Values.Strings.Select(row => (row.ParamId, StorageType.String, (object)row.Value)))
                .Concat(input.Values.ElementIds.Select(row => (row.ParamId, StorageType.ElementId, (object)row.Value)));
            foreach (var (id, storage, value) in rows)
            {
                // Resolve definitions, not a guessed value or a type-propagated parameter.
                string? name = null;
                if (id < 0) Lookup.BipNames.Lookup.TryGetValue(id, out name);
                else if (id > 0 && state.StairNamingDefinitionRoots.TryGetValue((uint)id, out var definition)
                    && definition.BlockCount == 1) name = definition.Name;
                if (!ids.Add(id) || string.IsNullOrEmpty(name)) { valid = false; break; }
                scope.Add(new() { Id = id, StorageType = storage, Value = value, Definition = new() { Name = name } });
            }
            if (valid) element.SerializedStairNameParameters = scope;
        }
    }

    // All fields of a kind or nothing: a record read in part must not pass for one that stores zeros.
    private static void CaptureStairTypeFacts(Element element, NativeFieldMap<int> fields,
        IReadOnlyDictionary<string, double> doubles)
    {
        if (fields.TryGetValue("3718:m_hasMonolithicSupport", out int monolithic)
            && fields.TryGetValue("3718:m_runMaterialId", out int material)
            && fields.TryGetValue("3718:m_undersideSurfaceType", out int underside)
            && fields.TryGetValue("3718:m_nosingPlacement", out int placement)
            && fields.TryGetValue("3718:m_nosingProfileTypeId", out int nosing)
            && fields.TryGetValue("3718:m_treadProfileTypeId", out int tread)
            && fields.TryGetValue("3718:m_riserProfileTypeId", out int riser)
            && fields.TryGetValue("3718:m_treadMaterialId", out int treadMaterial)
            && fields.TryGetValue("3718:m_riserMaterialId", out int riserMaterial)
            && fields.TryGetValue("3718:m_hasTread", out int hasTread)
            && fields.TryGetValue("3718:m_hasRiser", out int hasRiser)
            && doubles.TryGetValue("3718:m_structuralDepth", out double depth)
            && doubles.TryGetValue("3718:m_treadThickness", out double treadThickness)
            && doubles.TryGetValue("3718:m_riserThickness", out double riserThickness))
            element.SerializedStairRunType = new(monolithic != 0, depth, material, underside, placement, nosing, tread, riser,
                treadMaterial, riserMaterial, hasTread != 0 ? treadThickness : 0, hasRiser != 0 ? riserThickness : 0);
        if (fields.TryGetValue("3697:m_hasMonolithicSupport", out int solid)
            && fields.TryGetValue("3697:m_landingMaterialId", out int body)
            && fields.TryGetValue("3697:m_useSameTriserAsRun", out int sameAsRun)
            && doubles.TryGetValue("3697:m_thickness", out double thickness))
            element.SerializedStairLandingType = new(solid != 0, thickness, body, sameAsRun != 0);
        if (fields.TryGetValue("3681:m_triserNumberBaseIndex", out int firstNumber)
            && fields.TryGetValue("3681:m_actualNumberOfRisers", out int risers)
            && doubles.TryGetValue("3681:m_stairsHeight", out double height)
            && doubles.TryGetValue("3681:m_actualRiserHeight", out double riserHeight)
            && doubles.TryGetValue("3681:m_actualTreadDepth", out double treadDepth))
            element.SerializedStairElement = new(height, risers, riserHeight, treadDepth, firstNumber);
        if (fields.TryGetValue("3742:m_runTypeId", out int runType)
            && fields.TryGetValue("3742:m_landingTypeId", out int landingType)
            && fields.TryGetValue("3742:m_cutMarkTypeId", out int cutMark)
            && fields.TryGetValue("3742:m_leftSupportStyle", out int leftStyle)
            && fields.TryGetValue("3742:m_rightSupportStyle", out int rightStyle)
            && fields.TryGetValue("3742:m_leftSideSupportTypeId", out int leftSupport)
            && fields.TryGetValue("3742:m_rightSideSupportTypeId", out int rightSupport)
            && fields.TryGetValue("3742:m_hasIntermediateSupport", out int middle))
            element.SerializedStairsType = new(runType, landingType, cutMark, leftStyle, rightStyle, leftSupport, rightSupport,
                middle != 0);
    }

    internal static void ApplyValidatedStairComponentTypeNames(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.ValidatedStairComponentTypeName = null;
        }
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly
                || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                || root.BlockCount != 1
                || !state.StairComponentTypeNames.TryGetValue((uint)element.Id, out var validation)
                || validation.BlockCount != 1 || root.ClassId != validation.ClassId || string.IsNullOrWhiteSpace(validation.Name)
                || !((root.ClassId == 3718 && element.CategoryId == -2000919)
                    || (root.ClassId == 3697 && element.CategoryId == -2000920)
                    || (root.ClassId == 3736 && element.CategoryId == -2000123)))
                continue;
            element.ValidatedStairComponentTypeName = validation.Name;
        }
    }

    internal static void ApplyValidatedDuctTypeNames(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.ValidatedDuctTypeName = null;
        }
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly
                || element.CategoryId != -2008000
                || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                || root is not { BlockCount: 1, ClassId: 110, Discriminator: 124 or 126 or 127 }
                || !state.DuctTypeNames.TryGetValue((uint)element.Id, out var validation)
                || validation.BlockCount != 1 || string.IsNullOrWhiteSpace(validation.Name)) continue;
            element.ValidatedDuctTypeName = validation.Name;
        }
    }

    /// <summary>
    /// Own SymbolInfo names of pipe, flex pipe, pipe insulation and cable tray types. The element
    /// must be one unique materialized type whose single exact root has the class of the name
    /// block.
    /// </summary>
    internal static void ApplyValidatedMepTypeNames(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.ValidatedMepTypeName = null;
        }
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly
                || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                || root.BlockCount != 1 || root.ClassId == 0
                || !state.MepTypeNames.TryGetValue((uint)element.Id, out var validation)
                || validation.BlockCount != 1 || validation.ClassId != root.ClassId || string.IsNullOrWhiteSpace(validation.Name)) continue;
            element.ValidatedMepTypeName = validation.Name;
        }
    }

    /// <summary>
    /// Type of a pipe, flex pipe, pipe insulation, duct or cable tray occurrence from its own
    /// RbsCurve.m_idType.
    /// </summary>
    internal static void ApplyMepCurveTypeLinks(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.SerializedMepCurveTypeId = null;
        }
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly
                || !state.SystemOccurrenceTypeIds.TryGetValue((uint)element.Id, out var occurrence)
                || occurrence.BlockCount != 1 || occurrence.TypeId is not > 0 || occurrence.TypeId == element.Id
                || !MepCurveTypeClass(occurrence.ClassId, out ushort typeClass)
                || !unique.ContainsKey(occurrence.TypeId.Value)
                || !state.SystemTypeRoots.TryGetValue((uint)occurrence.TypeId.Value, out var root)
                || root.BlockCount != 1 || root.ClassId != typeClass) continue;
            element.SerializedMepCurveTypeId = occurrence.TypeId;
        }
    }

    /// <summary>The exact root class of the type of an MEP curve occurrence class.</summary>
    private static bool MepCurveTypeClass(ushort occurrenceClass, out ushort typeClass)
    {
        typeClass = occurrenceClass switch
        {
            3210 => 3227, // RbsPipeCurve -> RbsPipeType
            3180 => 3181, // RbsFlexPipeCurve -> RbsFlexPipeType
            3216 => 3217, // RbsPipeInsulation -> RbsPipeInsulationType
            598 => 3130, // CableTray -> RbsCableTrayType
            3148 => 110, // RbsDuctCurve -> AbsDuctType
            3134 => 3135, // RbsConduitCurve -> RbsConduitType
            _ => (ushort)0,
        };
        return typeClass != 0;
    }

    internal static void ApplyValidatedCorniceTypeNames(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.ValidatedCorniceTypeName = null;
        }
        foreach (var element in elements)
        {
            if (element.Id <= 0 || !unique.ContainsKey(element.Id) || element.IsBlockOnly
                || element.CategoryId != -2000181
                || !state.SystemTypeRoots.TryGetValue((uint)element.Id, out var root)
                || root is not { BlockCount: 1, ClassId: 873 }
                || !state.CorniceTypeNames.TryGetValue((uint)element.Id, out var validation)
                || validation.BlockCount != 1 || string.IsNullOrWhiteSpace(validation.Name)) continue;
            element.ValidatedCorniceTypeName = validation.Name;
        }
    }

    /// <summary>
    /// Preserve exact system-type identity separately from public type guesses. Both occurrence and
    /// type must have unique, compatible own roots.
    /// </summary>
    internal static void ApplySerializedSystemTypeIdentity(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        foreach (var element in elements)
        {
            element.SerializedSystemTypeId = null;
            element.SerializedSystemTypeClassId = null;
        }
        if (state.SystemOccurrenceTypeIds.Count == 0) return;
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            if (element.Id <= 0 || element.IsBlockOnly
                || !state.SystemOccurrenceTypeIds.TryGetValue((uint)element.Id, out var occurrence)
                || occurrence.BlockCount != 1 || occurrence.TypeId is not > 0
                || !unique.ContainsKey(element.Id)
                || !unique.TryGetValue(occurrence.TypeId.Value, out var type) || type.IsBlockOnly
                || type.Id == element.Id
                // a Floor occurrence is filed under OST_Floors even when its foundation slab type
                // is not
                || type.CategoryId != element.CategoryId
                    && !(type.CategoryId is -2001300 && element.CategoryId is -2000032)
                || !state.SystemTypeRoots.TryGetValue((uint)type.Id, out var root) || root.BlockCount != 1)
                continue;
            bool agrees = (occurrence.ClassId, root.ClassId, element.CategoryId) switch
            {
                (3524 or 361, 512 or 2559, -2000011) => true,
                (1913, 1915, -2000032) when (root.Discriminator, type.CategoryId) is (0, -2000032) or (1, -2001300) => true,
                (1913, 1915, -2001300) when root.Discriminator == 1 => true,
                (642, 646, -2000038) => true,
                (3451 or 3054 or 1604, 3452, -2000035) => true, // Roof, ProfileRoof, FaceRoof of a RoofAttributes
                (565, 571, -2001263) => true, // BuildingPad of a BuildingPadType
                _ => false,
            };
            if (!agrees) continue;
            element.SerializedSystemTypeId = type.Id;
            type.SerializedSystemTypeClassId = root.ClassId;
        }
    }

    /// <summary>
    /// Resolve the own computed symbol independently of the display type. Ambiguous
    /// roots/materialization and non-FamilySymbol targets stay unvalidated. Generated block-only
    /// symbols are valid targets, just as in the original API.
    /// </summary>
    internal static void ApplyValidatedOriginalFamilySymbols(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? unique = null)
    {
        unique ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            element.ValidatedOriginalFamilySymbolId = null;
            element.SerializedFlippedSymbol = null;
            if (element.Id <= 0
                || !state.ComputedFamilySymbols.TryGetValue((uint)element.Id, out var own)
                || own.BlockCount != 1 || own.Symbol is not { } source
                || !unique.ContainsKey(element.Id)) continue;
            if (source is { FlippedX: bool flippedX, FlippedY: bool flippedY })
                element.SerializedFlippedSymbol = flippedX != flippedY;
            if (source.SymbolId <= 0 || source.SymbolId == element.Id || !unique.ContainsKey(source.SymbolId)
                || !state.ComputedSymbolTargetClasses.TryGetValue((uint)source.SymbolId, out var target)
                || target is not { BlockCount: 1, ClassId: 1829 })
                continue;
            element.ValidatedOriginalFamilySymbolId = source.SymbolId;
        }
    }

    /// <summary>
    /// Ceiling.getTypeId_ reads its own m_ceilingAttributesId. Replace the earlier
    /// voted type only after both unique compatible roots have established that link.
    /// </summary>
    internal static void ApplyValidatedCeilingCanonicalTypes(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element>? uniqueElements = null)
    {
        uniqueElements ??= BuildUniqueElementIndex(elements);
        foreach (var element in elements)
        {
            if (element.CategoryId != -2000038 || element.IsBlockOnly
                || element.SerializedSystemTypeId is not > 0
                || !uniqueElements.TryGetValue(element.Id, out var own) || !ReferenceEquals(own, element)
                || !state.SystemOccurrenceTypeIds.TryGetValue((uint)element.Id, out var occurrence)
                || occurrence is not { BlockCount: 1, ClassId: 642 }
                || occurrence.TypeId != element.SerializedSystemTypeId
                || !uniqueElements.TryGetValue(element.SerializedSystemTypeId.Value, out var type)
                || type.Id == element.Id || type.IsBlockOnly || type.CategoryId != -2000038
                || type.SerializedSystemTypeClassId != 646
                || !state.SystemTypeRoots.TryGetValue((uint)type.Id, out var root)
                || root is not { BlockCount: 1, ClassId: 646 })
                continue;

            element.TypeId = type.Id;
            foreach (var (id, name) in new[] { (-1002050, "ELEM_TYPE_PARAM"),
                         (-1002052, "ELEM_FAMILY_AND_TYPE_PARAM"), (-1002000, "SYMBOL_ID_PARAM") })
            {
                bool found = false;
                foreach (var parameter in element.Parameters)
                {
                    if (parameter.Id != id) continue;
                    parameter.StorageType = StorageType.ElementId;
                    parameter.Value = type.Id;
                    found = true;
                }
                if (!found)
                    element.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.ElementId, type.Id));
            }
        }
    }

    internal static void ApplyValidatedRoofOrRailingTypeReferenceNames(IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            element.ValidatedRoofOrRailingTypeReferenceName = null;
            element.ValidatedRoofOrRailingTypeReferenceIsExplicit = false;
            element.ValidatedRoofOrRailingTypeReferenceIsBlocked = false;
        }
        var candidates = state.RoofOrRailingTypeIds.Where(pair => pair.Key > 0
            && pair.Value is { BlockCount: 1, TypeId: > 0 }).ToList();
        var needed = candidates.Select(pair => (int)pair.Key)
            .Concat(candidates.Select(pair => pair.Value.TypeId!.Value)).ToHashSet();
        var byId = elements.Where(element => needed.Contains(element.Id))
            .GroupBy(element => element.Id).ToDictionary(group => group.Key, group => group.ToList());
        foreach (var (owner, validation) in candidates)
        {
            int typeId = validation.TypeId!.Value;
            bool railing = validation.ClassId == 485;
            int category = railing ? -2000126 : -2000035;
            if (validation.ClassId is not (485 or 3451 or 3054)
                || !byId.TryGetValue((int)owner, out var instances) || instances.Count != 1
                || !byId.TryGetValue(typeId, out var types) || types.Count != 1
                || owner == (uint)typeId || instances[0].CategoryId != category || types[0].CategoryId != category
                || !state.RoofOrRailingTypeNames.TryGetValue((uint)typeId, out var typeValidation)
                || typeValidation.BlockCount != 1
                || (railing ? typeValidation.ClassId != 3705 : typeValidation.ClassId is not (908 or 3452))
                || string.IsNullOrWhiteSpace(typeValidation.Name)) continue;
            var instance = instances[0];
            var explicitReference = ExactIfcStringParameterResolver.ResolveReference(instance, types[0]);
            instance.ValidatedRoofOrRailingTypeReferenceIsBlocked = explicitReference.State == ExactIfcStringParameterState.Blocked;
            instance.ValidatedRoofOrRailingTypeReferenceIsExplicit = explicitReference.State == ExactIfcStringParameterState.Value;
            instance.ValidatedRoofOrRailingTypeReferenceName = explicitReference.State switch
            {
                ExactIfcStringParameterState.Value => explicitReference.Value,
                ExactIfcStringParameterState.Blocked => null,
                _ => typeValidation.Name,
            };
        }
        ApplyValidatedRailingFamilySymbolReferenceNames(elements, state);
    }

    /// <summary>Railing FamilyInstances (in-place or loadable) carry no StairsRailingAttr.</summary>
    private static void ApplyValidatedRailingFamilySymbolReferenceNames(
        IReadOnlyList<Element> elements, ParsingState state)
    {
        var candidates = elements.Where(element => element.CategoryId == -2000126 && element.Id > 0
            && !state.RoofOrRailingTypeIds.ContainsKey((uint)element.Id)
            && state.FamilyInstanceSymbolIds.TryGetValue((uint)element.Id, out var validation)
            && validation is { BlockCount: 1, TypeId: > 0 }).ToList();
        var needed = candidates.Select(element => element.Id)
            .Concat(candidates.Select(element => state.FamilyInstanceSymbolIds[(uint)element.Id].TypeId!.Value))
            .ToHashSet();
        var byId = elements.Where(element => needed.Contains(element.Id))
            .GroupBy(element => element.Id).ToDictionary(group => group.Key, group => group.ToList());
        foreach (var instance in candidates)
        {
            int typeId = state.FamilyInstanceSymbolIds[(uint)instance.Id].TypeId!.Value;
            if (byId[instance.Id].Count != 1 || typeId == instance.Id
                || !byId.TryGetValue(typeId, out var types) || types.Count != 1
                || types[0].CategoryId != instance.CategoryId
                || !state.FamilySymbolNames.TryGetValue((uint)typeId, out var typeValidation)
                || typeValidation.BlockCount != 1 || string.IsNullOrWhiteSpace(typeValidation.Name)) continue;
            var explicitReference = ExactIfcStringParameterResolver.ResolveReference(instance, types[0]);
            instance.ValidatedRoofOrRailingTypeReferenceIsBlocked = explicitReference.State == ExactIfcStringParameterState.Blocked;
            instance.ValidatedRoofOrRailingTypeReferenceIsExplicit = explicitReference.State == ExactIfcStringParameterState.Value;
            instance.ValidatedRoofOrRailingTypeReferenceName = explicitReference.State switch
            {
                ExactIfcStringParameterState.Value => explicitReference.Value,
                ExactIfcStringParameterState.Blocked => null,
                _ => typeValidation.Name,
            };
        }
    }

    /// <summary>
    /// Re-derives <see cref="Element.FamilyName"/> via the SAME name-table chain.
    /// </summary>
    internal static void ApplyValidatedFamilyNamesFromCanonicalTypeId(
        IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (Element element in elements)
        {
            if (element.TypeId <= 0 || state.StoresNoType((uint)element.Id)) continue;
            if (TryResolveFamilyNameViaTable((uint)element.TypeId, state, out var famName)
                && !string.IsNullOrWhiteSpace(famName))
                element.FamilyName = famName;
        }
    }

    /// <summary>
    /// Keep the type object's own display name separate from occurrence-name propagation. A type
    /// may itself have a TypeId pointing at a nested family symbol; that symbol cannot supply the
    /// outer type's name.
    /// </summary>
    internal static void ApplyValidatedIfcTypeObjectNames(IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (Element element in elements)
        {
            element.ValidatedIfcTypeObjectName = null;
            element.ValidatedIfcTypeOwnName = null;
            // a file with 64-bit ids has no name table: a family symbol is named by its own
            // SymbolInfo and the FamilyBase of its m_familyId, the two names the schema-driven walk
            // reads (ParsingState.WideNames)
            if (state.WideSchema != null)
            {
                if (element.NativeIsSymbol == true && element.Id > 0 && state.WideNames.TryGetValue((uint)element.Id, out string? symbolName))
                {
                    // a system type (wall, floor...) has no family: the occurrence is named by the
                    // type alone
                    element.ValidatedIfcTypeOwnName = symbolName;
                    if (state.NativeParams.TryGetValue((uint)element.Id, out var symbolParams)
                        && symbolParams.Fields.TryGetValue("1829:m_familyId", out int symbolFamily) && symbolFamily > 0
                        && state.WideNames.TryGetValue((uint)symbolFamily, out string? symbolFamilyName))
                        element.ValidatedIfcTypeObjectName = $"{symbolFamilyName}:{symbolName}";
                }
                continue;
            }
            if (element.Id <= 0
                || !state.ElementNameTable.TryGetValue((uint)element.Id, out string? ownName)
                || string.IsNullOrWhiteSpace(ownName)
                || !state.NameEntryParentHolder.TryGetValue((uint)element.Id, out uint holder)
                || !state.NameHolderTarget.TryGetValue(holder, out uint familyId)
                || familyId == (uint)element.Id
                || !state.ElementNameTable.TryGetValue(familyId, out string? familyName)
                || string.IsNullOrWhiteSpace(familyName))
                continue;
            element.ValidatedIfcTypeObjectName = $"{familyName}:{ownName}";
            element.ValidatedIfcTypeOwnName = ownName;
        }
    }

    internal static void ApplyBasicWallTypeFunctions(
        IEnumerable<Element> elements, IReadOnlyDictionary<uint, (int BlockCount, int? Function)> source)
    {
        foreach (var element in elements)
        {
            element.SerializedBasicWallTypeFunction = null;
            if (element.Id > 0 && element.CategoryId == -2000011
                && source.TryGetValue((uint)element.Id, out var own)
                && own is { BlockCount: 1, Function: >= 0 and <= 5 })
                element.SerializedBasicWallTypeFunction = own.Function;
        }
    }

    internal static void ApplyCurtainTypeNames(IEnumerable<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            element.SerializedCurtainWallTypeName = null;
            if (element.Id > 0 && element.CategoryId == -2000011
                && state.NewCurtainWallTypeFunctions.TryGetValue((uint)element.Id, out var root)
                && root is { BlockCount: 1, Function: >= 0 and <= 5 }
                && state.NewCurtainWallTypeNames.TryGetValue((uint)element.Id, out string? name)
                && !string.IsNullOrWhiteSpace(name))
                element.SerializedCurtainWallTypeName = name;
        }
    }

    internal static void ApplyBasicWallTypeNames(IEnumerable<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            element.SerializedBasicWallTypeName = null;
            if (element.Id > 0 && element.CategoryId == -2000011
                && state.BasicWallTypeFunctions.TryGetValue((uint)element.Id, out var root)
                && root is { BlockCount: 1, Function: >= 0 and <= 5 }
                && state.BasicWallTypeNames.TryGetValue((uint)element.Id, out string? name)
                && !string.IsNullOrWhiteSpace(name))
                element.SerializedBasicWallTypeName = name;
        }
    }

    /// <summary>
    /// The panel order stored in a wall's own curtain grid, from a unique exactly decoded wall
    /// root.
    /// </summary>
    internal static void ApplyCurtainPanelOrders(IEnumerable<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            element.SerializedCurtainPanelOrder = null;
            if (element.Id > 0 && element.CategoryId == -2000011
                && state.CurtainPanelOrders.TryGetValue((uint)element.Id, out var order)
                && order is { BlockCount: 1, PanelIds: { } ids })
                element.SerializedCurtainPanelOrder = ids;
        }
    }

    internal static void ApplyCurtainFamilyHosts(IEnumerable<Element> elements, ParsingState state)
    {
        var all = elements.ToList();
        var replacementSource = state.CurtainFamilyHostSource
            .Where(pair => pair.Value.BlockCount == 1
                && pair.Value.Host is { ReferenceClass: 897, ReplacementElementId: > 0 }).ToList();
        var neededIds = replacementSource.Select(pair => pair.Key)
            .Concat(replacementSource.Select(pair => (uint)pair.Value.Host!.ReplacementElementId!.Value)).ToHashSet();
        var byId = all.Where(element => element.Id > 0 && neededIds.Contains((uint)element.Id))
            .GroupBy(element => element.Id).ToDictionary(group => group.Key, group => group.ToList());
        foreach (var element in all)
        {
            element.SerializedCurtainHostId = null;
            if (element.Id <= 0
                || !state.CurtainFamilyHostSource.TryGetValue((uint)element.Id, out var source)
                || source.BlockCount != 1 || source.Host is not { HostId: > 0 } host
                || host.HostId == element.Id || host.ReplacementElementId != null)
                continue;
            // A curtain cell can be filled by a panel, door or window family. A generic graph or
            // propagated InsertableInst host cannot establish this membership.
            if (element.CategoryId is -2000170 or -2000014 or -2000023 && host.ReferenceClass == 897
                || element.CategoryId == -2000171 && host.ReferenceClass == 2518)
                element.SerializedCurtainHostId = host.HostId;
        }

        // Visible wall panels are replacements of a native placeholder panel. Do not export the
        // placeholder as its own child or guess through generic References.
        var replacements = replacementSource.GroupBy(pair => pair.Value.Host!.ReplacementElementId!.Value);
        foreach (var group in replacements)
        {
            if (group.Count() != 1 || !byId.TryGetValue(group.Key, out var targets)
                || targets.Count != 1 || targets[0].CategoryId != -2000011 || targets[0].IsBlockOnly)
                continue;
            var source = group.Single();
            if (source.Key > int.MaxValue || !byId.TryGetValue((int)source.Key, out var placeholders)
                || placeholders.Count != 1 || placeholders[0].CategoryId != -2000170 || placeholders[0].IsBlockOnly
                || source.Value.Host!.HostId <= 0 || source.Value.Host.HostId == targets[0].Id
                || source.Value.Host.HostId == placeholders[0].Id)
                continue;
            targets[0].SerializedCurtainHostId = source.Value.Host.HostId;
        }
    }

    internal static void ApplyStackedWallTypes(IEnumerable<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
            element.IsSerializedStackedWallType = element.Id > 0 && element.CategoryId == -2003500
                && state.StackedWallTypeOwners.Contains((uint)element.Id)
                && state.BasicWallTypeFunctions.TryGetValue((uint)element.Id, out var roots)
                && roots.BlockCount == 1;
    }

    /// <summary>
    /// Repairs only the invalid integer -1 inherited from the legacy body-entry fallback when the
    /// unique own BasicWallType root confirms the actual function.
    /// </summary>
    private const int BasicWallFunctionParamId = -1001006;

    internal static bool HasWallFunctionBodyFallback(ElementRecord record)
    {
        int count = 0;
        bool fallback = false;
        foreach (var entry in record.BipParams)
            if (entry.BipId == BasicWallFunctionParamId)
            {
                count++;
                fallback = entry is { FieldType: 4, Value: -1 };
            }
        return count == 1 && fallback;
    }

    private static bool HasWallFunctionBodyFallback(ParsingState state, uint id) =>
        state.WallFunctionBodyFallbacks?.Contains(id)
            ?? (state.Records.TryGetValue(id, out var record) && HasWallFunctionBodyFallback(record));

    /// <summary>The records whose body holds the function of a basic wall type once, as the fallback -1: what
    /// <see cref="RepairBasicWallTypeFunctionBodyFallbacks"/> reads from the records.</summary>
    internal static HashSet<uint> WallFunctionBodyFallbacks(ParsingState state)
    {
        var ids = new HashSet<uint>();
        foreach (var (id, record) in state.Records)
            if (HasWallFunctionBodyFallback(record)) ids.Add(id);
        return ids;
    }

    internal static void RepairBasicWallTypeFunctionBodyFallbacks(
        IEnumerable<Element> elements, ParsingState state)
    {
        const int functionParamId = BasicWallFunctionParamId;
        foreach (var element in elements)
        {
            if (element.Id <= 0 || element.CategoryId != -2000011
                || element.SerializedBasicWallTypeFunction is not (>= 0 and <= 5)
                || !state.BasicWallTypeFunctions.TryGetValue((uint)element.Id, out var validation)
                || validation.BlockCount != 1 || validation.Function != element.SerializedBasicWallTypeFunction
                || !HasWallFunctionBodyFallback(state, (uint)element.Id)
                || !state.NativeParams.TryGetValue((uint)element.Id, out var native)
                || !native.RootParameterStoresComplete
                || !native.Fields.TryGetValue("m_id", out int owner) || owner != element.Id
                || !native.Fields.TryGetValue("m_function", out int function) || function != validation.Function
                || native.Ints.Any(p => p.ParamId == functionParamId)
                || native.Doubles.Any(p => p.ParamId == functionParamId)
                || native.Strings.Any(p => p.ParamId == functionParamId)
                || native.ElementIds.Any(p => p.ParamId == functionParamId))
                continue;
            var parameters = element.Parameters.Where(p => p.Id == functionParamId).ToList();
            if (parameters.Count != 1 || parameters[0].IsApproximate
                || parameters[0].StorageType != StorageType.Integer
                || parameters[0].Value is not int value || value != -1)
                continue;
            parameters[0].Value = function;
        }
    }

    public static IReadOnlyDictionary<int, Element> PostProcess(RevitFileInfo rvtInfo, ParsingState? state = null,
        TextWriter? diag = null, bool releaseExportData = false, bool releaseDecodedGeometry = false,
        bool detailLevelQuantities = true, Action? passCompleted = null, bool sceneOnly = false)
    {
        var archiveParameters = state?.ArchiveSceneParameters;
        bool measurePhaseDetails = OperatingSystem.IsBrowser() && archiveParameters != null;
        long phaseStarted = 0;
        ApplyGridDatums(rvtInfo, state);
        ApplyLevelDatums(rvtInfo, state);
        rvtInfo.GraphicsStyles = state?.GraphicsStyles
            .Where(pair => pair.Value is { BlockCount: 1, MaterialId: not null })
            .ToDictionary(pair => (int)pair.Key, pair => (pair.Value.MaterialId!.Value, pair.Value.CategoryId));
        rvtInfo.ImportedCadGraphics = state?.ImportedCadGraphics;
        rvtInfo.AnalyticalMemberGraphics = state?.AnalyticalMemberGraphics;
        if (state?.ImportedCadGraphics is { Count: > 0 } cadGraphics)
        {
            var fontNames = new Dictionary<int, string>();
            foreach (int id in cadGraphics.Values.SelectMany(graphics => graphics)
                .OfType<ImportedCadGraphic.Text>().Select(text => text.FontId).Where(id => id > 0).Distinct())
                if (state.NativeParams.GetValueOrDefault((uint)id)?.StringFields.GetValueOrDefault("1923:m_name")
                    is { Length: > 0 } fontName)
                    fontNames.Add(id, fontName);
            rvtInfo.ImportedCadFontNames = fontNames;
        }
        rvtInfo.GraphicsStylePens = state?.GraphicsStylePens
            .Where(pair => pair.Value is { BlockCount: 1, CategoryId: not null, OwnerId: not null, GStyleType: not null, PenNumber: not null, Color: not null, LinePatternId: not null })
            .ToDictionary(pair => (int)pair.Key, pair => (pair.Value.CategoryId!.Value, pair.Value.OwnerId!.Value,
                pair.Value.GStyleType!.Value, pair.Value.PenNumber!.Value, pair.Value.Color!.Value, pair.Value.LinePatternId!.Value));
        var penTable = state?.PenWidthTables
            .Where(pair => pair.Value is { BlockCount: 1, ModelRows: not null, DraftPens: not null })
            .OrderBy(pair => pair.Key)
            .FirstOrDefault();
        rvtInfo.PenWidthTable = penTable?.Value.ModelRows != null && penTable?.Value.DraftPens != null
            ? (penTable.Value.Value.ModelRows!, penTable.Value.Value.DraftPens!)
            : null;
        rvtInfo.LinePatterns = state?.LinePatterns
            .Where(pair => pair.Value is { BlockCount: 1, Name: not null, Segs: not null })
            .ToDictionary(pair => (int)pair.Key, pair => (pair.Value.Name!, pair.Value.Segs!));
        rvtInfo.TitleBlockLines = state?.TitleBlockLines
            .Where(pair => pair.Value is { BlockCount: 1, Lines: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (IReadOnlyList<(double X0, double Y0, double X1, double Y1, int StyleId)>)pair.Value.Lines!
                    .Select(line => (line.X0, line.Y0, line.X1, line.Y1, line.StyleId)).ToList());
        rvtInfo.TitleBlockTexts = state?.TitleBlockTexts
            .Where(pair => pair.Value is { BlockCount: 1, Texts: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (IReadOnlyList<TfBlockDeserializer.TitleBlockText>)pair.Value.Texts!);
        rvtInfo.TitleBlockLabels = state?.TitleBlockLabels
            .Where(pair => pair.Value is { BlockCount: 1, Labels: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>)pair.Value.Labels!);
        // Only print output uses label styles and markers. Looking up the section
        // markers would otherwise restore every parameter record from scratch.
        if (!sceneOnly && state != null && rvtInfo.TitleBlockLabels is { } titleLabels)
        {
            var capHeights = new Dictionary<int, double>();
            var opaqueStyles = new HashSet<int>();
            var arialStyles = new HashSet<int>();
            foreach (int attributesId in titleLabels.Values.SelectMany(labels => labels).Select(label => label.AttrId).Distinct())
            {
                if (attributesId <= 0 || !state.NativeParams.TryGetValue((uint)attributesId, out var attributes)
                    || attributes.Fields.GetValueOrDefault("625:m_fontId") is not (> 0 and var fontId)
                    || !state.NativeParams.TryGetValue((uint)fontId, out var font)
                    || font.DoubleFields.GetValueOrDefault("1923:m_size") is not (> 0 and < 1 and var height))
                    continue;
                capHeights.Add(attributesId, height);
                if (attributes.Fields.GetValueOrDefault("625:m_background", -1) == 0)
                    opaqueStyles.Add(attributesId);
                if (attributes.Fields.GetValueOrDefault("625:m_bBold") == 0
                    && attributes.Fields.GetValueOrDefault("625:m_bItalic") == 0
                    && font.StringFields.GetValueOrDefault("1923:m_name")?.Equals("Arial", StringComparison.OrdinalIgnoreCase) == true)
                    arialStyles.Add(attributesId);
            }
            rvtInfo.TitleBlockCapHeightsFeet = capHeights;
            rvtInfo.OpaqueSymbolLabelStyles = opaqueStyles;
            rvtInfo.RegularArialSymbolLabelStyles = arialStyles;
            rvtInfo.PlanElevationMarks = ReadPlanElevationMarks(state);
            var sectionMarkerSymbols = new Dictionary<int, (int Head, int Tail)>();
            foreach (var (key, value) in state.NativeParams)
                if (state.ElemClassIdx.GetValueOrDefault(key) == 3546
                    && value.Fields.GetValueOrDefault("3546:m_sectionHeadFamilyTagId") is > 0 and int head
                    && value.Fields.GetValueOrDefault("3546:m_sectionTailFamilyTagId") is > 0 and int tail)
                    sectionMarkerSymbols.Add((int)key, (head, tail));
            rvtInfo.SectionMarkerSymbols = sectionMarkerSymbols;
        }
        rvtInfo.ScheduleInstances = state?.ScheduleInstances
            .Where(pair => pair.Value is { BlockCount: 1, Placement: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (pair.Value.Placement!.ScheduleId, pair.Value.Placement!.Ox, pair.Value.Placement!.Oy));
        rvtInfo.ScheduleTables = state?.ScheduleTables
            .Where(pair => pair.Value is { BlockCount: 1, Table: not null })
            .ToDictionary(pair => (int)pair.Key, pair => ResolveRevisionTextTypes(state, pair.Value.Table!));
        rvtInfo.ScheduleSheetRevisions = state?.SheetRevisions
            .Where(pair => pair.Value is { BlockCount: 1, RevisionIds: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (IReadOnlyList<int>)pair.Value.RevisionIds!);
        rvtInfo.SectionViews = state?.SectionViews
            .Where(pair => pair.Value is { BlockCount: 1, Viewdata: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (pair.Value.Viewdata!.ParentViewId, pair.Value.Viewdata!.CoarserScale,
                    (IReadOnlyList<double[]>?)pair.Value.Viewdata!.FrontCut));
        rvtInfo.SectionTraceOrigins = state?.SectionViews
            .Where(pair => pair.Value is { BlockCount: 1, Viewdata.TraceOrigin: not null })
            .ToDictionary(pair => (int)pair.Key, pair => pair.Value.Viewdata!.TraceOrigin!.Value);
        rvtInfo.SectionCreationViews = state?.SectionViews
            .Where(pair => pair.Value is { BlockCount: 1, Viewdata.CreationViewId: not null })
            .ToDictionary(pair => (int)pair.Key, pair => pair.Value.Viewdata!.CreationViewId!.Value);
        rvtInfo.SiteCutGraphics = state is { SiteCutGraphicsCount: 1 } ? state.SiteCutGraphics : null;
        rvtInfo.PropertyBearingFormat = state is { PropertyBearingFormatCount: 1 } ? state.PropertyBearingFormat : null;
        rvtInfo.DatumExtents = state?.DatumExtents
            .Where(p => p.Value.BlockCount == 1).ToDictionary(p => p.Key, p => p.Value.Extents);
        rvtInfo.SectionViewEnds = state?.SectionViewEnds
            .Where(p => p.Value.BlockCount == 1).ToDictionary(p => p.Key, p => p.Value.Ends);
        rvtInfo.DatumHeads = state?.DatumHeads.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value!);
        rvtInfo.MaterialPatterns = state?.MaterialPatterns
            .Where(pair => pair.Value is { SurfacePatternId: not -1 } or { CutPatternId: not -1 })
            .ToDictionary(pair => (int)pair.Key,
                pair => (pair.Value.CutPatternId, pair.Value.SurfacePatternId, pair.Value.SurfacePatternColor));
        rvtInfo.MaterialCutPatternColors = state?.MaterialPatterns
            .Where(pair => pair.Value is { BlockCount: 1, CutPatternId: > 0, CutPatternColor: >= 0 and <= 0xffffff })
            .ToDictionary(pair => (int)pair.Key, pair => pair.Value.CutPatternColor!.Value);
        rvtInfo.AssemblyDescriptions = state?.AssemblyDescriptions;
        rvtInfo.FillPatternCaptions = state?.FillPatternCaptions;
        rvtInfo.KeyNames = state?.KeyNames;
        rvtInfo.FillPatterns = state?.FillPatterns
            .Where(pair => pair.Value is { Name: not null, Grids: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (pair.Value.Name!, (IReadOnlyList<TfBlockDeserializer.PatternGrid>)pair.Value.Grids!));
        if (!sceneOnly && state != null)
        {
            rvtInfo.ViewRoomColors = BuildViewRoomColors(rvtInfo, state);
            ReadPlanDimensions(rvtInfo, state);
            rvtInfo.PlanNotes = ReadPlanNotes(state);
            rvtInfo.PlanStairPaths = ReadPlanStairPaths(state);
            rvtInfo.LegacyStairPlans = StairComponentSource.LegacyPlans(state);
            rvtInfo.LegacyStairTextStyles = ReadLegacyStairTextStyles(state);
            rvtInfo.LegacyRailingPlans = ReadSavedRailingPlans(state);
            // Each group reads only the records that can hold it: a record kept in scratch is decoded only if it has the
            // feature. The pairs are walked with a loop, as LINQ over them runs a generic iterator of a value type that the
            // browser runtime interprets.
            const NativeParameterStore.Features displayStyle = NativeParameterStore.Features.DisplayStyle;
            const string sectionViewType = "1016:m_sectionViewType";
            const int elevationSection = 2, detailSection = 3;
            var siteContours = new Dictionary<int, List<TfBlockDeserializer.SiteContour>>();
            var designOptionOverrides = new Dictionary<int, IReadOnlyList<(int, int)>>();
            var hiddenElements = new Dictionary<int, HashSet<int>>();
            var hiddenCategories = new Dictionary<int, HashSet<int>>();
            var drawOrder = new Dictionary<int, IReadOnlyList<int>>();
            var viewFilters = new Dictionary<int, IReadOnlyList<ViewFilterSetting>>();
            var parameterFilters = new Dictionary<int, ParameterFilter>();
            var shadedPlansWithSurfacePatterns = new HashSet<int>();
            var ambientShadedPlans = new Dictionary<int, int>();
            var shadedVerticalViewList = new List<(uint Key, TfBlockDeserializer.NativeParams Value)>();
            var opaqueViewList = new List<(uint Key, TfBlockDeserializer.NativeParams Value)>();
            var sectionViewList = new List<(uint Key, TfBlockDeserializer.NativeParams Value)>();
            NativeFieldMap<int>? halftoneSettings = null;
            int halftoneMatches = 0;
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.SiteContours))
                if (value.SiteContours != null) siteContours.Add((int)key, value.SiteContours);
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.ViewDesignOptions))
                if (value.ViewDesignOptions is { Count: > 0 }) designOptionOverrides.Add((int)key, value.ViewDesignOptions);
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.ViewHiddenElements))
                if (value.ViewHiddenElements != null) hiddenElements.Add((int)key, value.ViewHiddenElements);
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.ViewHiddenCategories))
                if (value.ViewHiddenCategories != null) hiddenCategories.Add((int)key, value.ViewHiddenCategories);
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.ViewDrawOrder))
                if (value.ViewDrawOrder is { Count: > 0 }) drawOrder.Add((int)key, value.ViewDrawOrder);
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.ViewFilters))
                if (value.ViewFilters is { Count: > 0 }) viewFilters.Add((int)key, value.ViewFilters);
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.ParameterFilter))
                if (value.ParameterFilter != null) parameterFilters.Add((int)key, value.ParameterFilter);
            foreach (var (key, value) in state.NativeParams.Having(displayStyle))
            {
                int id = (int)key;
                var fields = value.Fields;
                if (fields.GetValueOrDefault("4108:m_surfaces") == 4
                    && fields.GetValueOrDefault("4108:m_transparency", -1) == 0
                    && fields.GetValueOrDefault("4108:m_bShowSurfacePatterns") == 1
                    && (state.NativeRootClassNames.GetValueOrDefault(key)
                        ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(key))) == "DBViewPlan")
                    shadedPlansWithSurfacePatterns.Add(id);
                if (fields.GetValueOrDefault("4107:m_hlr") == 1
                    && fields.GetValueOrDefault("4107:m_lighting") == 1
                    && fields.GetValueOrDefault("4108:m_surfaces") == 4
                    && fields.GetValueOrDefault("4108:m_edges") == 1
                    && fields.GetValueOrDefault("4108:m_transparency", -1) == 0
                    && fields.GetValueOrDefault("4106:m_ambientLightIntensity", -1) == 30
                    && fields.GetValueOrDefault("4106:m_sunlightIntensity", -1) == 0
                    && fields.GetValueOrDefault("4108:m_showHiddenLinesVal", -1) is >= 0 and <= 2
                    && (state.NativeRootClassNames.GetValueOrDefault(key)
                        ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(key))) == "DBViewPlan")
                    ambientShadedPlans.Add(id, fields["4108:m_showHiddenLinesVal"]);
                if (fields.GetValueOrDefault(sectionViewType, -1) is 0 or 2
                    && fields.GetValueOrDefault("4107:m_hlr") == 1
                    && fields.GetValueOrDefault("4107:m_lighting") == 1
                    && fields.GetValueOrDefault("4108:m_surfaces") == 4
                    && fields.GetValueOrDefault("4108:m_edges") == 1
                    && fields.GetValueOrDefault("4108:m_transparency", -1) == 0)
                    shadedVerticalViewList.Add((key, value));
                if (fields.GetValueOrDefault("4107:m_hlr") == 1
                    && fields.GetValueOrDefault("4108:m_surfaces") == 2
                    && fields.GetValueOrDefault("4108:m_transparency", -1) == 0)
                    opaqueViewList.Add((key, value));
            }
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.Halftone))
                if (halftoneMatches < 2 && value.Fields.GetValueOrDefault("m_id") == (int)key
                    && value.Fields.ContainsKey("2140:m_halftoneBrightness"))
                {
                    halftoneSettings = value.Fields;
                    halftoneMatches++;
                }
            foreach (var (key, value) in state.NativeParams.Having(NativeParameterStore.Features.SectionViewType))
                if (value.Fields.GetValueOrDefault(sectionViewType, -1) is 0 or elevationSection or detailSection)
                    sectionViewList.Add((key, value));
            rvtInfo.SiteContours = siteContours;
            rvtInfo.SiteContourLabels = BuildSiteContourLabels(state);
            rvtInfo.ViewDesignOptionOverrides = designOptionOverrides;
            rvtInfo.ViewHiddenElements = hiddenElements;
            rvtInfo.ViewHiddenCategories = hiddenCategories;
            rvtInfo.ViewDrawOrder = drawOrder;
            rvtInfo.ViewFilters = viewFilters;
            rvtInfo.ParameterFilters = parameterFilters;
            rvtInfo.PipeFittingAnnotationSize = state.PipeFittingAnnotationSize;
            rvtInfo.DuctFittingAnnotationSize = state.DuctFittingAnnotationSize;
            rvtInfo.ConduitRiseDropSymbol = state.ConduitRiseDropSymbol;
            rvtInfo.CableTrayRiseDropSymbol = state.CableTrayRiseDropSymbol;
            rvtInfo.HomeRunArrows = state.HomeRunArrows;
            rvtInfo.ShadedPlansWithSurfacePatterns = shadedPlansWithSurfacePatterns;
            rvtInfo.AmbientShadedPlans = ambientShadedPlans;
            var shadedVerticalViews = shadedVerticalViewList.ToArray();
            var shadedVerticalViewKinds = new Dictionary<int, int>();
            var shadedVerticalWithSurfacePatterns = new HashSet<int>();
            var shadedVerticalWithAmbientLighting = new HashSet<int>();
            foreach (var (view, display) in shadedVerticalViews)
                shadedVerticalViewKinds.Add((int)view, display.Fields[sectionViewType]);
            foreach (var (view, display) in shadedVerticalViews)
                if (display.Fields.GetValueOrDefault("4108:m_bShowSurfacePatterns") == 1)
                    shadedVerticalWithSurfacePatterns.Add((int)view);
            foreach (var (view, display) in shadedVerticalViews)
                if (display.Fields.GetValueOrDefault("4106:m_ambientLightIntensity", -1) == 30
                    && display.Fields.GetValueOrDefault("4106:m_sunlightIntensity", -1) == 0)
                    shadedVerticalWithAmbientLighting.Add((int)view);
            rvtInfo.ShadedVerticalViewKinds = shadedVerticalViewKinds;
            rvtInfo.ShadedVerticalViewsWithSurfacePatterns = shadedVerticalWithSurfacePatterns;
            rvtInfo.ShadedVerticalViewsWithAmbientLighting = shadedVerticalWithAmbientLighting;
            if (halftoneMatches == 1 && halftoneSettings!.GetValueOrDefault("2140:m_bApplyHalftone") == 1
                && halftoneSettings.GetValueOrDefault("2140:m_halftoneBrightness", -1) is >= 0 and <= 100 and int brightness)
                rvtInfo.HalftoneUnderlay = (brightness, halftoneSettings.GetValueOrDefault("2140:m_penNumber", -1));
            rvtInfo.MepHiddenLines = MepHiddenLineSettings(state.NativeParams);
            var opaqueViews = opaqueViewList.ToArray();
            var opaquePlanViews = new HashSet<int>();
            foreach (var (view, _) in opaqueViews) opaquePlanViews.Add((int)view);
            rvtInfo.OpaquePlanViews = opaquePlanViews;
            var skyGradients = new Dictionary<int, (int Sky, int Horizon, int? Ground)>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4103:m_type") == 257
                    && display.Fields.GetValueOrDefault("4103:m_skyColor", -1) is >= 0 and <= 0xffffff and int sky
                    && display.Fields.GetValueOrDefault("4103:m_backgroundColor", -1) is >= 0 and <= 0xffffff and int horizon)
                    skyGradients.Add((int)view, (sky, horizon,
                        display.Fields.GetValueOrDefault("4103:m_groundColor", -1) is >= 0 and <= 0xffffff and int ground
                            ? ground : null));
            rvtInfo.ViewSkyGradients = skyGradients;
            var groundShadows = new Dictionary<int, (double Azimuth, double Altitude, int GroundLevel, int Intensity)>();
            foreach (var (view, display) in opaqueViews)
            {
                if (display.Fields.GetValueOrDefault("4110:m_castShadows") != 1
                    || display.Fields.GetValueOrDefault("4106:m_shadowIntensity", -1) is not (>= 0 and <= 100 and int intensity)
                    || display.Fields.GetValueOrDefault("4106:m_sunAndShadowSettingsId") is not (> 0 and int id)
                    || !state.NativeParams.TryGetValue((uint)id, out var light)
                    // Lighting study with an authored ground plane and light angles relative to the view.
                    || light.Fields.GetValueOrDefault("3878:m_type") != 3
                    || light.Fields.GetValueOrDefault("3878:m_bGroundPlane") != 1
                    || light.Fields.GetValueOrDefault("3878:m_bRelativeToView") != 1
                    || light.Fields.GetValueOrDefault("3878:m_idLevel") is not (> 0 and int level)
                    || !light.DoubleFields.TryGetValue("3878:m_dAzimuth", out double azimuth)
                    || !(azimuth >= 0 && azimuth <= 2 * Math.PI)
                    || !light.DoubleFields.TryGetValue("3878:m_dAltitude", out double altitude)
                    || !(altitude >= 0 && altitude <= Math.PI / 2)) continue;
                groundShadows.Add((int)view, (azimuth, altitude, level, intensity));
            }
            rvtInfo.ViewGroundShadows = groundShadows;
            var stillSunDates = new Dictionary<int, uint>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4110:m_ambientShadows") == 1
                    && display.Fields.GetValueOrDefault("4110:m_castShadows", -1) == 0
                    && display.Fields.GetValueOrDefault("4106:m_sunAndShadowSettingsId") is > 0 and int id
                    && state.NativeParams.TryGetValue((uint)id, out var light)
                    && light.Fields.GetValueOrDefault("3878:m_type", -1) == 0
                    && light.Fields.TryGetValue("3878:m_startDateTime", out int time))
                    stillSunDates.Add((int)view, unchecked((uint)time));
            rvtInfo.ViewStillSunDates = stillSunDates;
            var ambientLight = new Dictionary<int, double>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4110:m_ambientShadows") == 1
                    && display.Fields.GetValueOrDefault("4106:m_ambientLightIntensity", -1) is >= 0 and <= 100)
                    ambientLight.Add((int)view, display.Fields["4106:m_ambientLightIntensity"] / 100.0);
            rvtInfo.ViewAmbientLight = ambientLight;
            var ambientFractions = new Dictionary<int, double>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4110:m_ambientShadows") == 1
                    && display.Fields.GetValueOrDefault("4106:m_ambientLightIntensity", -1) is > 0 and <= 100
                    && display.Fields.GetValueOrDefault("4106:m_sunlightIntensity", -1) is >= 0 and <= 100)
                    ambientFractions.Add((int)view, (double)display.Fields["4106:m_ambientLightIntensity"]
                        / (display.Fields["4106:m_ambientLightIntensity"] + display.Fields["4106:m_sunlightIntensity"]));
            rvtInfo.ViewAmbientFractions = ambientFractions;
            var opaqueWithSurfacePatterns = new HashSet<int>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4108:m_bShowSurfacePatterns", -1) == 1)
                    opaqueWithSurfacePatterns.Add((int)view);
            rvtInfo.OpaqueViewsWithSurfacePatterns = opaqueWithSurfacePatterns;
            var detailSectionViews = new HashSet<int>();
            var sectionMaterialPatternViews = new Dictionary<int, bool>();
            // The display style 7 of those views is Consistent Colors.
            var consistentColorSectionViews = new HashSet<int>();
            foreach (var (view, display) in sectionViewList)
                if (display.Fields[sectionViewType] == detailSection) detailSectionViews.Add((int)view);
            foreach (var (view, display) in sectionViewList)
                if (display.Fields.GetValueOrDefault("4107:m_hlr", -1) == 1
                    && display.Fields.GetValueOrDefault("4108:m_surfaces", -1) is 1 or 2 or 7
                    && display.Fields.GetValueOrDefault("4108:m_transparency", -1) == 0
                    && display.Fields.GetValueOrDefault("4108:m_bShowSurfacePatterns", -1) is 0 or 1)
                    sectionMaterialPatternViews.Add((int)view, display.Fields["4108:m_bShowSurfacePatterns"] == 1);
            foreach (var (view, display) in sectionViewList)
                if (display.Fields.GetValueOrDefault("4107:m_hlr", -1) == 1
                    && display.Fields.GetValueOrDefault("4108:m_surfaces", -1) == 7
                    && display.Fields.GetValueOrDefault("4108:m_transparency", -1) == 0
                    && display.Fields.GetValueOrDefault("4108:m_bShowSurfacePatterns", -1) is 0 or 1)
                    consistentColorSectionViews.Add((int)view);
            rvtInfo.DetailSectionViews = detailSectionViews;
            rvtInfo.SectionMaterialPatternViews = sectionMaterialPatternViews;
            rvtInfo.ConsistentColorSectionViews = consistentColorSectionViews;
            var unshadedHiddenLineViews = new HashSet<int>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4110:m_ambientShadows", -1) == 0
                    && display.Fields.GetValueOrDefault("4110:m_castShadows", -1) == 0)
                    unshadedHiddenLineViews.Add((int)view);
            rvtInfo.UnshadedHiddenLineViews = unshadedHiddenLineViews;
            // Shaded sections and elevations keep the same Show Hidden Lines setting.
            var hiddenLineModes = new Dictionary<int, int>();
            foreach (var (view, display) in opaqueViews)
                if (display.Fields.GetValueOrDefault("4108:m_showHiddenLinesVal", -1) is >= 0 and <= 2 and int mode)
                    hiddenLineModes.Add((int)view, mode);
            foreach (var (view, display) in shadedVerticalViews)
                if (display.Fields.GetValueOrDefault("4108:m_showHiddenLinesVal", -1) is >= 0 and <= 2 and int mode)
                    hiddenLineModes.Add((int)view, mode);
            rvtInfo.ViewHiddenLineModes = hiddenLineModes;
        }
        rvtInfo.PlanViewRanges = state?.PlanViewRanges
            .Where(pair => pair.Value is { Offsets: not null, LevelIds: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => (pair.Value.Offsets!, pair.Value.LevelIds!));
        rvtInfo.ViewsWithoutAnalyticalModels = state?.ViewsWithoutAnalyticalModels;
        rvtInfo.ConnectedMembers = state?.ConnectedMembers;
        if (state?.WireframePlans is { Count: > 0 } wireframePlans)
            rvtInfo.WireframePlans = wireframePlans.ToDictionary(plan => (int)plan.Key, plan => plan.Value);
        rvtInfo.GridCenterCategories = state?.GridCenterCategories
            .Where(pair => pair.Value is { BlockCount: 1, CategoryId: not null })
            .ToDictionary(pair => (int)pair.Key,
                pair => pair.Value.CategoryId!.Value);
        rvtInfo.CategoryNames = state?.CategoryNames
            .Where(pair => pair.Value is { BlockCount: 1, Name: not null })
            .ToDictionary(pair => (int)pair.Key, pair => pair.Value.Name!);

        var elemByIdLookup = rvtInfo.Elements.ToDictionary(e => e.Id);
        // A graphic style and a category element are no type: a guess that lands on one makes none.
        bool NoType(int id) => state?.StoresNoType((uint)id) == true;

        // A family symbol has the category of its family, which the file stores. A symbol whose own record states none takes it
        // from there, before the elements typed to it inherit and before the references are guessed from.
        var familyCategorized = new HashSet<int>();
        if (state != null)
            foreach (var e in rvtInfo.Elements)
            {
                // Whatever category it has now, an element that stores one of a family is a family definition.
                e.IsFamilyDefinition = StoresFamilyCategory(e.Id, state);
                if (!e.CategoryId.HasValue) e.FamilyCategoryToRestore = StoredFamilyCategory(e.Id, state);
                if (!state.NativeParams.TryGetValueHaving((uint)e.Id, NativeParameterStore.Features.SymbolFamily, out var symbol)
                    || !symbol.Fields.TryGetValue("1829:m_familyId", out int family)) continue;
                e.SymbolFamilyId = family;
                if (e.CategoryId.HasValue || StoredFamilyCategory(family, state) is not int stored) continue;
                e.CategoryId = stored;
                if (BuiltInCategoryNames.Lookup.TryGetValue(stored, out var storedName)) e.Category = storedName;
                SetCategoryParams(e, stored);
                familyCategorized.Add(e.Id);
            }

        // Phase 1: direct type links, in the same parameter order as TypeId resolution below.
        ReadOnlySpan<BuiltIns.BuiltInParameter> typeParamIds =
            [BuiltIns.BuiltInParameter.ELEM_TYPE_PARAM, BuiltIns.BuiltInParameter.SYMBOL_ID_PARAM, BuiltIns.BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM];
        var materialGuesses = new List<Element>();   // given Materials below, see WithdrawMaterialGuesses
        var fromFamily = new HashSet<int>();         // given a family's category below, see ApplyStoredFamilyCategories
        foreach (var e in rvtInfo.Elements)
        {
            // Use the same master for category and name inheritance, before ApplyNativeParams runs.
            if (state?.NativeParams.GetValueOrDefault((uint)e.Id)?.Fields.TryGetValue("m_masterSymbolId", out int master) == true
                && master > 0 && familyCategorized.Contains(master))
                e.TypeId = master;
            if (e.CategoryId.HasValue) continue;

            var type = e.TypeId > 0 && elemByIdLookup.TryGetValue(e.TypeId, out var typed) && typed.CategoryId.HasValue ? typed : null;
            if (type == null)
            {
                foreach (var paramId in typeParamIds)
                {
                    int tpId = e.ReadTypeParameterReference(paramId).TargetId;
                    if (tpId <= 0 || !elemByIdLookup.TryGetValue(tpId, out var named) || !named.CategoryId.HasValue) continue;
                    type = named;
                    break;
                }
            }
            if (type?.CategoryId is not int inherited) continue;
            e.CategoryId = inherited;
            e.Category = type.Category;
            NoteFamilySource(fromFamily, e, type.Id, state);
            if (inherited == (int)BuiltIns.BuiltInCategory.OST_Materials) materialGuesses.Add(e);
            // A stored category, not a guess: report it as ELEM_CATEGORY_PARAM too.
            else if (familyCategorized.Contains(type.Id))
            {
                // the parameters of a family follow its header, see SetFamilyCategoryParams
                if (!e.IsFamilyDefinition) SetCategoryParams(e, inherited);
                familyCategorized.Add(e.Id);
            }
        }

        // Phase 2: Reference-based (multi-pass transitive propagation) Exclude infrastructure /
        // shared categories that should not propagate via references: OST_Levels (-2000240): levels
        // are referenced by everything. Materials do propagate here and are taken back at the end, see
        // WithdrawMaterialGuesses (-2000093 is OST_IOSWallCoreBoundary).
        var NoPropagateCategories = new HashSet<int>
        {
            -2000240, -2000093, -2000340, -2000112, -2000279, -2000269, -2003101, -2000310,
        };
        for (int pass = 0; pass < 5; pass++)
        {
            int added = 0;
            foreach (var e in rvtInfo.Elements)
            {
                if (e.CategoryId.HasValue || e.ReadReferences == null) continue;
                foreach (var refId in e.ReadReferences)
                {
                    // Only a type link conveys a family category. Ownership and style references do not, and the scan does not look
                    // past such a symbol for another reference to guess from: main stops at the first element that has a category.
                    if (refId == e.Id) continue;
                    if (familyCategorized.Contains(refId)) break;
                    if (elemByIdLookup.TryGetValue(refId, out var source) && source.CategoryId is int category
                        && !NoPropagateCategories.Contains(category))
                    {
                        e.CategoryId = category;
                        e.Category = source.Category;
                        added++;
                        NoteFamilySource(fromFamily, e, source.Id, state);
                        if (category == (int)BuiltIns.BuiltInCategory.OST_Materials) materialGuesses.Add(e);
                        break;
                    }
                }
            }
            if (added == 0) break;
        }

        // Level name propagation from associated views. A view referencing exactly one level is the
        // floor plan for that level; the view's name IS the level name.
        {
            var levelIds = new HashSet<int>();
            foreach (var e in rvtInfo.Elements)
                if (e.Category == "OST_Levels") levelIds.Add(e.Id);

            var levelNameFromView = new Dictionary<int, (int viewId, string name)>();
            foreach (var e in rvtInfo.Elements)
            {
                if (e.Category != "OST_Views" || string.IsNullOrEmpty(e.Name) || e.ReadReferences == null) continue;
                var levelRefs = new List<int>();
                foreach (var r in e.ReadReferences)
                    if (levelIds.Contains(r)) levelRefs.Add(r);
                if (levelRefs.Count != 1) continue;
                int lid = levelRefs[0];
                // Prefer the view with the closest ID to the level (auto-created plan view)
                if (!levelNameFromView.TryGetValue(lid, out var existing)
                    || Math.Abs(e.Id - lid) < Math.Abs(existing.viewId - lid))
                {
                    levelNameFromView[lid] = (e.Id, e.Name);
                }
            }

            foreach (var e in rvtInfo.Elements)
            {
                if (e.Category != "OST_Levels") continue;
                if (levelNameFromView.TryGetValue(e.Id, out var viewInfo))
                {
                    // View name is the authoritative source for level names; always use it
                    // (overrides scan-string garbage like 'SunAndSky-002')
                    e.Name = viewInfo.name;
                }
            }
        }

        // Wall type name composition: for wall types without names (no 0xFFFF block), compose from
        // function enum + material reference + width, e.g. "<Function> - <Material> <Width>mm" (localized).
        if (state?.WallTypeFunctions.Count > 0)
        {
            // Russian wall function names as they appear in wall type names of exported documents.
            string[] wallFunctionNames = ["Внутри", "Снаружи", "Фундамент", "С подпором", "Софит", "Сердцевина-шахта"];
            foreach (var e in rvtInfo.Elements)
            {
                if (!string.IsNullOrEmpty(e.Name)) continue;
                if (e.Category != "OST_Walls") continue;
                if (!state.WallTypeFunctions.TryGetValue((uint)e.Id, out int funcEnum)) continue;

                string funcName = funcEnum >= 0 && funcEnum < wallFunctionNames.Length
                    ? wallFunctionNames[funcEnum] : $"Function{funcEnum}";

                // Material name: first record body reference that has a name and isn't self/preview
                string? materialName = null;
                if (e.ReadReferences != null)
                {
                    foreach (var refId in e.ReadReferences)
                    {
                        if (refId == e.Id) continue;
                        if (elemByIdLookup.TryGetValue(refId, out var refElem) && !string.IsNullOrEmpty(refElem.Name))
                        {
                            if (refElem.Category is "OST_PreviewLegendComponents" or "OST_Materials") continue;
                            materialName = refElem.Name;
                            break;
                        }
                    }
                }

                // Width from WALL_ATTR_WIDTH_PARAM (in feet -> mm)
                var widthParam = e.ReadParameters.FirstOrDefault(p => p.Id == -1001000);
                double widthFt = widthParam?.Value is double dw ? dw : 0;
                int widthMm = (int)Math.Round(widthFt * 304.8);

                if (materialName != null && widthMm > 0)
                {
                    e.Name = $"{funcName} - {materialName} {widthMm}мм";
                }
            }
        }

        // Attach CompoundStructure layers to wall type elements
        if (state is { KeepExportProvenance: true } && state.CompoundLayers.Count > 0)
        {
            foreach (var (eid, layers) in state.CompoundLayers)
            {
                if (!elemByIdLookup.TryGetValue((int)eid, out var elem)) continue;
                elem.Layers = layers.Select(l => new Model.MaterialLayer
                {
                    ThicknessMm = Math.Round(l.ThicknessFt * 304.8, 2),
                    Function = CompoundLayer.FunctionName(l.Function),
                    MaterialId = l.MaterialId,
                    MaterialName = l.MaterialId > 0 && elemByIdLookup.TryGetValue(l.MaterialId, out var material)
                        && material.Name is { Length: > 0 } name ? name : null,
                    LayerIndex = l.LayerIndex
                }).ToList();
            }
            // Propagate layers from type elements to host instances (walls, floors, ceilings)
            var layersByElemId = new Dictionary<int, List<Model.MaterialLayer>>();
            foreach (var e in rvtInfo.Elements)
                if (e.Layers != null && e.Layers.Count > 0)
                    layersByElemId[e.Id] = e.Layers;

            var layerHostCats = new HashSet<string> { "OST_Walls", "OST_Floors", "OST_Ceilings", "OST_Roofs" };
            foreach (var e in rvtInfo.Elements)
            {
                if (e.Layers != null && e.Layers.Count > 0) continue;
                if (e.Category != null && !layerHostCats.Contains(e.Category)) continue;
                if (e.FirstBuiltInTypeParameterValue is int typeId && layersByElemId.TryGetValue(typeId, out var typeLayers))
                { e.Layers = typeLayers; continue; }
                // An element whose own record names its type takes the layers of that type only: its References also
                // hold the types of other walls (a curtain wall refers to the basic wall types of its panels).
                if (state.SystemOccurrenceTypeIds.TryGetValue((uint)e.Id, out var ownType) && ownType is { BlockCount: 1, TypeId: > 0 })
                {
                    if (layersByElemId.TryGetValue(ownType.TypeId.Value, out var ownLayers)) e.Layers = ownLayers;
                    continue;
                }
                // Try References (for walls without ELEM_TYPE_PARAM)
                if (e.ReadReferences == null) continue;
                foreach (var refId in e.ReadReferences)
                {
                    if (layersByElemId.TryGetValue(refId, out var refLayers))
                    { e.Layers = refLayers; break; }
                }
            }
        }

        ComputeWallSolids(rvtInfo.Elements);

        var picked = new List<Element>();
        var typedByRecord = new HashSet<int>();   // the file stores their type and nothing else would have given one
        // Resolve TypeId independently: ElemTable contains no type element id. The parameters are tried in the order of
        // the direct type links above.
        foreach (var e in rvtInfo.Elements)
        {
            // The file stores no type for a graphic style, a category element or a system type: what its references would give
            // is a guess about something that has no type.
            if (state?.HasNoType((uint)e.Id) == true) continue;
            // Trust current TypeId only if it resolves to an element of the SAME category.
            // Otherwise it's likely a Tf-class index or a leaked phase/sentinel value.
            bool currentValid = e.TypeId > 0 && elemByIdLookup.TryGetValue(e.TypeId, out var curType)
                && (curType.CategoryId == e.CategoryId || !e.CategoryId.HasValue);
            if (currentValid) continue;

            int? resolved = null;
            bool named = false;
            foreach (var paramId in typeParamIds)
            {
                int v = e.ReadTypeParameterReference(paramId).TargetId;
                if (v > 0 && elemByIdLookup.TryGetValue(v, out var paramTarget)
                    && (paramTarget.CategoryId == e.CategoryId || !e.CategoryId.HasValue))
                { resolved = v; named = true; break; }
            }
            // Room separation lines reference other boundaries, but have no Revit type.
            if (resolved == null && !e.SymbolFamilyId.HasValue && e.ReadReferences != null && e.CategoryId.HasValue
                && e.CategoryId != (int)BuiltIns.BuiltInCategory.OST_RoomSeparationLines)
            {
                foreach (var refId in e.ReadReferences)
                {
                    if (refId == e.Id) continue;
                    if (!elemByIdLookup.TryGetValue(refId, out var refElem)) continue;
                    if (refElem.CategoryId == e.CategoryId && LeadsToType(e, refElem, elemByIdLookup, state, fromFamily.Contains(e.Id)))
                    {
                        // Prefer the lowest-ID candidate (types are typically created before
                        // instances)
                        if (resolved == null || refId < resolved.Value) resolved = refId;
                    }
                }
            }
            // A type the file stores for the element needs no guess, and none replaces it: the type of a foundation slab is of another
            // category than the slab, and other symbols of its own category are not its type, whatever their ids are.
            int? stored = !named && state?.ReadsOwnLayout == true ? StoredType(e, elemByIdLookup, state) : null;
            if (!resolved.HasValue)
            {
                if (!stored.HasValue) continue;
                e.TypeId = stored.Value;
                typedByRecord.Add(e.Id);
                continue;
            }
            int guess = resolved.Value;
            resolved = SymbolBeforeViewport(e, guess, elemByIdLookup, state, fromFamily.Contains(e.Id));
            bool noType = NoType(resolved.Value) || IsViewportWithoutType(e, resolved.Value, elemByIdLookup, state);
            if (stored.HasValue)
            {
                e.TypeId = stored.Value;
                if (noType) typedByRecord.Add(e.Id);
                continue;
            }
            if (!noType)
            {
                e.TypeId = resolved.Value;
                if (!named && state?.ReadsOwnLayout == true) picked.Add(e);
                continue;
            }
            // A graphic style or a category element is no type: the element keeps no type id. The parameters that hold no element
            // would have taken it as their value below, which makes it a known type to the vote of the type parameters.
            e.TypeIdOnNoType = resolved.Value;
            foreach (var paramId in typeParamIds)
            {
                var reference = e.ReadTypeParameterReference(paramId);
                if (reference.IsPresent && !(reference.TargetId > 0 && elemByIdLookup.ContainsKey(reference.TargetId)))
                    e.TypeGuessOnNoType = resolved.Value;
            }
        }
        // The lowest id is a weak guess where an element refers to several symbols of its category: the vote goes before it. This is decided
        // once, before the type gives its name and its parameters, so that everything follows the same type.
        if (picked.Count > 0)
        {
            var votes = new TypeVotes(rvtInfo, elemByIdLookup, state);
            foreach (var e in picked)
            {
                state!.PickedTypes.Add((uint)e.Id);
                int voted = votes.Choose(e);
                if (voted > 0) voted = SymbolBeforeViewport(e, voted, elemByIdLookup, state, fromFamily.Contains(e.Id));
                if (voted > 0 && elemByIdLookup.GetValueOrDefault(voted) is { NativeIsSymbol: true } type && e.CanTakeTypeFrom(type) && !NoType(voted))
                    e.TypeId = voted;
            }
        }
        // Also overwrite ELEM_TYPE_PARAM / SYMBOL_ID_PARAM / ELEM_FAMILY_AND_TYPE_PARAM values when
        // the resolved TypeId differs from the stored garbage (e.g. 528 Tf-class index)
        foreach (var e in ElementsWithParameterEdits(rvtInfo.Elements, archiveParameters))
        {
            if (e.TypeId <= 0 || !elemByIdLookup.ContainsKey(e.TypeId)) continue;
            foreach (var paramId in typeParamIds)
            {
                var reference = e.ReadTypeParameterReference(paramId);
                if (!reference.IsPresent) continue;
                if (reference.TargetId > 0 && elemByIdLookup.ContainsKey(reference.TargetId)) continue;
                e.Parameters[reference.Index].Value = e.TypeId;
            }
            // The family parameter is filled with the rest of the parameters later, but not that of an element without a category.
            if (typedByRecord.Contains(e.Id) && !e.CategoryId.HasValue
                && e.ParameterById((int)BuiltIns.BuiltInParameter.ELEM_FAMILY_PARAM) is { Value: int and <= 0 })
                e.ParameterByIdForEdit((int)BuiltIns.BuiltInParameter.ELEM_FAMILY_PARAM)!.Value = e.TypeId;
        }
        // Capture source names before instances start inheriting names in element order.
        var idToName = new Dictionary<int, string>();
        foreach (var e in rvtInfo.Elements)
        {
            if (!string.IsNullOrEmpty(e.Name))
                idToName[e.Id] = e.Name;
            // a view (DBView.m_viewName) and a location (GeoLocation) of a file read by its own schema store their name as well,
            // and any other element keeps the name it stores when it has no type link (a filter of a view) or the link holds an
            // element that is no type (a sheet set linked to a drawing)
            e.StoresOwnName = state != null && (StoredRecordName((uint)e.Id, state) != null
                || state.ReadsOwnLayout && !string.IsNullOrWhiteSpace(state.WideNames.GetValueOrDefault((uint)e.Id))
                    && (e.NativeRootClassChain?.Contains("DBView") == true || state.NativeRootClassNames.GetValueOrDefault((uint)e.Id) == "GeoLocation"
                        || (elemByIdLookup.GetValueOrDefault(e.TypeId)?.NativeIsSymbol ?? false) == false));
            if (state?.ReadsOwnLayout != true) continue;
            // A view is named by itself, and a viewer and a drawing by their view, not by their type and whatever that was taken from. Where
            // the view stores no name, a string found for the viewer or the drawing is not one either.
            uint? view = ViewOf(e, state);
            e.StandsForAView = view != null;
            e.StoredViewName = view is uint shown ? NameOfView(shown, state) : null;
            if (view == null) continue;
            if (e.StoredViewName != null || view != (uint)e.Id || StoresBlankViewName((uint)e.Id, state)) e.Name = e.StoredViewName;
            e.StoresOwnName = true;
        }

        // Type name propagation: instances get their Name from their type element
        foreach (var e in rvtInfo.Elements)
        {
            // Materials are document definitions, not family instances. Their TypeId is an internal
            // material/asset link and must not replace the authored name.
            if (e.CategoryId is -2000700 or -2000220) continue;
            if (e.StoresOwnName) continue;
            if (state?.HasNoType((uint)e.Id) == true) continue; // it has no type
            if (state?.StoresNoName((uint)e.Id) == true) continue;
            if (e.TypeId > 0 && idToName.TryGetValue(e.TypeId, out var typeName))
            {
                // Instances always use type name; only keep existing name if no type available
                e.Name = typeName;
            }
            else if (string.IsNullOrEmpty(e.Name))
            {
                // an unset type link (-1) of a file read by its own schema is no element: id -1 is the file banner
                if (e.FirstBuiltInTypeParameterValue is int tpId && (tpId > 0 || state?.ReadsOwnLayout != true) && idToName.TryGetValue(tpId, out var tpName))
                    e.Name = tpName;
            }
        }

        // Compatibility fallback for versions where InsertableInst.m_hostId was not decoded.
        var hostCategories = new HashSet<string> { "OST_Walls", "OST_Floors", "OST_Ceilings", "OST_Roofs" };
        var insertCategories = new HashSet<string> { "OST_Doors", "OST_Windows", "OST_MechanicalEquipment",
            "OST_GenericModel", "OST_StructuralColumns", "OST_CurtainWallPanels" };
        foreach (var e in rvtInfo.Elements)
        {
            // A symbol is a definition, never placed: it has no host, whatever its references say.
            if (e.SerializedHostId.HasValue || e.SymbolFamilyId.HasValue) continue;
            if (e.Category == null || !insertCategories.Contains(e.Category)) continue;
            if (e.ReadReferences == null) continue;
            foreach (var refId in e.ReadReferences)
            {
                if (elemByIdLookup.TryGetValue(refId, out var refElem) && refElem.Category != null
                    && hostCategories.Contains(refElem.Category))
                {
                    e.HostId = refId;
                    break;
                }
            }
        }

        // Fix computed WALL_USER_HEIGHT_PARAM: stored value in 0xFFFF blocks is the type default
        // which often equals wall width.
        foreach (var e in ElementsWithParameterEdits(rvtInfo.Elements, archiveParameters))
        {
            if (e.Category != "OST_Walls" || GeometryBox(e) is not { Length: 6 }) continue;
            var hp = e.ReadParameters.FirstOrDefault(p => p.Id == -1001105); // WALL_USER_HEIGHT_PARAM
            var wp = e.ReadParameters.FirstOrDefault(p => p.Id == -1001000); // WALL_ATTR_WIDTH_PARAM
            if (hp?.Value is double storedH && wp?.Value is double storedW && storedW > 0)
            {
                double dz = GeometryBox(e)![5] - GeometryBox(e)![2];
                // Only fix if stored height equals stored width (type default leak) AND dz differs
                if (Math.Abs(storedH - storedW) < 0.001 && dz > 0.01 && Math.Abs(dz - storedH) > 0.01)
                    e.Parameters.First(p => p.Id == -1001105).Value = dz;
            }
        }

        // The name tables below are read unconditionally; an absent state is an empty one.
        state ??= new ParsingState();

        // FamilyName resolution. Primary: name-table chain - symbol's name entry carries the holder
        // id of the parent FAMILY's name entry: symbol -> NameEntryParentHolder -> NameHolderTarget
        // -> family id -> ElementNameTable[family].
        int viaTableSymbol = 0, viaTableSelf = 0, viaFamilyParam = 0, viaTypeElement = 0, unresolved = 0;
        int noNameEntry = 0, noParentHolder = 0, noHolderTarget = 0, noTableName = 0;
        // This accumulates the distinct symbolId -> element-count mapping for the noNameEntry
        // branch only.
        var missingSymbolElemCounts = new Dictionary<uint, int>();
        // Same accumulation, restricted to symbolIds backed by a genuine ELEM_TYPE_PARAM
        // (hasTypeParam true below).
        var missingTypedSymbolElemCounts = new Dictionary<uint, int>();
        // TryResolveFamilyNameViaTable is a pure function of (symbolId, state) with no mutation in
        // this loop, so the same symbolId must never appear in both this set and
        // missingSymbolElemCounts.
        var resolvedSymbolIds = new HashSet<uint>();
        // "Real" = came from the authoritative ElemTable, not the block-scan discovery heuristic
        // (state.BlockOnlyIds) or the record-classification fallback (BuildDiscoveredElement) -
        // i.e. an actual Revit element.
        int realTotal = 0, realUnresolved = 0, realNoNameEntry = 0, realViaTableSymbol = 0, realViaFamilyParam = 0;
        // Of the real elements with no table entry for their symbolId, how many actually had a
        // genuine ELEM_TYPE_PARAM-sourced type id to look up (vs. falling back to their own element
        // id, which is structurally never a type-table key)?
        int realHasTypeParam = 0, realNoNameEntryHasTypeParam = 0;
        foreach (var e in rvtInfo.Elements)
        {
            if (state.StoresNoType((uint)e.Id)) continue; // no type, so no family
            bool isReal = !e.IsDiscovered && !e.IsBlockOnly;
            if (isReal) realTotal++;
            // Symbol id: the element's own id if IT has a name entry with a parent, otherwise its
            // ELEM_TYPE_PARAM target.
            int typeId = e.FirstBuiltInTypeParameterValue.GetValueOrDefault();
            bool hasTypeParam = typeId > 0;
            int symbolId = hasTypeParam ? typeId : e.Id;
            if (isReal && hasTypeParam) realHasTypeParam++;
            if (TryResolveFamilyNameViaTable((uint)symbolId, state, out var tableFamName, out var stopReason))
            {
                e.FamilyName = tableFamName; viaTableSymbol++;
                if (isReal) realViaTableSymbol++;
                if (diag != null)
                {
                    resolvedSymbolIds.Add((uint)symbolId);
                }
                continue;
            }
            switch (stopReason)
            {
                case "no-parent-holder":
                    // ContainsKey is the one non-trivial lookup in this diagnostic block (see
                    // comment above the counter declarations) - gated on diag != null so it costs
                    // nothing on the hot path when diagnostics are off.
                    if (diag != null)
                    {
                        if (state.ElementNameTable.ContainsKey((uint)symbolId)) noParentHolder++;
                        else
                        {
                            noNameEntry++;
                            missingSymbolElemCounts[(uint)symbolId] =
                                missingSymbolElemCounts.GetValueOrDefault((uint)symbolId) + 1;
                            if (hasTypeParam)
                                missingTypedSymbolElemCounts[(uint)symbolId] =
                                    missingTypedSymbolElemCounts.GetValueOrDefault((uint)symbolId) + 1;
                            if (isReal)
                            {
                                realNoNameEntry++;
                                if (hasTypeParam) realNoNameEntryHasTypeParam++;
                            }
                        }
                    }
                    break;
                case "no-holder-target": noHolderTarget++; break;
                case "no-table-name": noTableName++; break;
            }
            // The element itself may be a symbol (type elements)
            if (symbolId != e.Id && TryResolveFamilyNameViaTable((uint)e.Id, state, out tableFamName))
            {
                e.FamilyName = tableFamName; viaTableSelf++;
                continue;
            }

            int famId = e.FamilyNameReferenceId;
            // A file read by its own schema has no ELEM_FAMILY_PARAM yet. A text, label or arrowhead type a family brought
            // with it names that family in m_famId.
            if (e.ParameterById(-1002051) == null && state.ReadsOwnLayout
                && state.NativeRootClassNames.GetValueOrDefault((uint)e.Id) is "TextNoteAttributes" or "TagNoteAttributes" or "LeaderStyle"
                && state.NativeParams.GetValueOrDefault((uint)e.Id)?.Fields.GetValueOrDefault("m_famId") is > 0 and int owner
                && (state.ElementNameTable.TryGetValue((uint)owner, out var ownerName) || idToName.TryGetValue(owner, out ownerName)))
            {
                e.FamilyName = ownerName; viaFamilyParam++;
                if (isReal) realViaFamilyParam++;
                continue;
            }
            if (famId > 0)
            {
                if (state.ElementNameTable.TryGetValue((uint)famId, out var tblName))
                {
                    e.FamilyName = tblName; viaFamilyParam++;
                    if (isReal) realViaFamilyParam++;
                    continue;
                }
                if (idToName.TryGetValue(famId, out var famName))
                {
                    e.FamilyName = famName; viaFamilyParam++;
                    if (isReal) realViaFamilyParam++;
                    continue;
                }
            }
            // Fallback: look at type element's ELEM_FAMILY_PARAM
            if (hasTypeParam && elemByIdLookup.TryGetValue(typeId, out var typeElem))
            {
                int typeFamId = typeElem.FamilyNameReferenceId;
                if (typeFamId > 0 && idToName.TryGetValue(typeFamId, out var typeFamName))
                {
                    e.FamilyName = typeFamName; viaTypeElement++;
                    continue;
                }
                // Last resort: use type element's Name as family name for type elements themselves
                if (!string.IsNullOrEmpty(typeElem.FamilyName))
                {
                    e.FamilyName = typeElem.FamilyName; viaTypeElement++;
                    continue;
                }
            }
            unresolved++;
            if (isReal) realUnresolved++;
        }
        // This repeats the distinct-missing-symbol count using Element.TypeId instead, restricted
        // to "real" elements only (TypeId is meaningless for discovered/block-only
        // pseudo-elements).
        if (diag != null)
        {
            var missingByElemTypeId = new Dictionary<uint, int>();
            var resolvedByElemTypeId = new HashSet<uint>();
            int realWithTypeId = 0;
            foreach (var e in rvtInfo.Elements)
            {
                if (e.IsDiscovered || e.IsBlockOnly || e.TypeId <= 0) continue;
                realWithTypeId++;
                uint tid = (uint)e.TypeId;
                if (TryResolveFamilyNameViaTable(tid, state, out _))
                    resolvedByElemTypeId.Add(tid);
                else if (!state.ElementNameTable.ContainsKey(tid))
                    missingByElemTypeId[tid] = missingByElemTypeId.GetValueOrDefault(tid) + 1;
            }
            int contradictions = missingByElemTypeId.Keys.Count(resolvedByElemTypeId.Contains);
            diag.WriteLine($"FamilyName diag: byElemTypeId realWithTypeId={realWithTypeId} "
                + $"distinctResolved={resolvedByElemTypeId.Count} distinctMissing={missingByElemTypeId.Count} "
                + $"contradictions={contradictions} "
                + $"elementsAccountedFor={missingByElemTypeId.Values.Sum()}");
        }
        if (diag != null)
        {
            diag.WriteLine($"FamilyName diag: total={rvtInfo.Elements.Count} viaTableSymbol={viaTableSymbol} "
                + $"viaTableSelf={viaTableSelf} viaFamilyParam={viaFamilyParam} viaTypeElement={viaTypeElement} "
                + $"unresolved={unresolved}");
            diag.WriteLine($"FamilyName diag: stops noNameEntry={noNameEntry} noParentHolder={noParentHolder} "
                + $"noHolderTarget={noHolderTarget} noTableName={noTableName}");
            diag.WriteLine($"FamilyName diag: tables nameEntryParentHolder={state.NameEntryParentHolder.Count} "
                + $"nameHolderTarget={state.NameHolderTarget.Count} elementNameTable={state.ElementNameTable.Count}");
            diag.WriteLine($"FamilyName diag: real(non-discovered,non-block-only) total={realTotal} "
                + $"viaTableSymbol={realViaTableSymbol} viaFamilyParam={realViaFamilyParam} "
                + $"unresolved={realUnresolved} noNameEntry={realNoNameEntry}");
            diag.WriteLine($"FamilyName diag: real hasTypeParam={realHasTypeParam} "
                + $"noNameEntryHasTypeParam={realNoNameEntryHasTypeParam} "
                + "(of the real elements missing a table entry, how many had a genuine ELEM_TYPE_PARAM id to look up)");
            void ReportDistinctMissing(string label, Dictionary<uint, int> counts)
            {
                int distinctMissing = counts.Count;
                int totalMissingElems = counts.Values.Sum();
                diag.WriteLine($"FamilyName diag: {label} distinctMissingSymbols={distinctMissing} "
                    + $"elementsAccountedFor={totalMissingElems}");
                if (distinctMissing == 0) return;
                var sortedByCount = counts.OrderByDescending(kv => kv.Value).ToList();
                int running = 0, symbolsToHalf = 0, symbolsTo90 = 0;
                for (int i = 0; i < sortedByCount.Count; i++)
                {
                    running += sortedByCount[i].Value;
                    if (symbolsToHalf == 0 && running >= totalMissingElems * 0.5) symbolsToHalf = i + 1;
                    if (symbolsTo90 == 0 && running >= totalMissingElems * 0.9) symbolsTo90 = i + 1;
                }
                string top = string.Join(", ", sortedByCount.Take(10)
                    .Select(kv => $"{kv.Key}:{kv.Value}({100.0 * kv.Value / totalMissingElems:F1}%)"));
                diag.WriteLine($"FamilyName diag: {label} missing-symbol distribution - "
                    + $"{symbolsToHalf}/{distinctMissing} symbols cover 50% of {totalMissingElems} elements, "
                    + $"{symbolsTo90}/{distinctMissing} cover 90%; top10 symbolId:count(share) = {top}");
            }
            // Raw: every symbolId seen (dominated by the self-fallback case, symbolId = e.Id, for
            // elements with no genuine ELEM_TYPE_PARAM - each such element is its own unique
            // "symbol").
            ReportDistinctMissing("raw(all-symbolIds)", missingSymbolElemCounts);
            ReportDistinctMissing("typedOnly(hasTypeParam)", missingTypedSymbolElemCounts);
            var contradictorySymbols = missingSymbolElemCounts.Keys.Where(resolvedSymbolIds.Contains).ToList();
            diag.WriteLine($"FamilyName diag: PROBE contradictorySymbols={contradictorySymbols.Count} "
                + "(symbolIds present in BOTH the missing set and the resolved-via-table set - should always be 0) "
                + $"sample={string.Join(",", contradictorySymbols.Take(5))}");
        }

        // Instance Name semantics (matches Revit API): an element without its own name entry
        // reports its TYPE's name. Apply where the type name is table-backed.
        foreach (var e in rvtInfo.Elements)
        {
            if (e.CategoryId == -2000220 || state.HasNoType((uint)e.Id) || state.StoresNoName((uint)e.Id)) continue;
            if (e.StoresOwnName || state.ElementNameTable.ContainsKey((uint)e.Id)) continue; // has own name
            if (e.FirstBuiltInTypeParameterValue is int tid && tid > 0 && tid != e.Id
                && state.ElementNameTable.TryGetValue((uint)tid, out var typeName))
                e.Name = typeName;
        }
        // The compatibility ELEM_TYPE_PARAM value above can be a real element id of the wrong
        // category even after TypeId was canonically resolved.
        ApplyValidatedWallTypeNames(
            rvtInfo.Elements, elemByIdLookup,
            state.CompoundStructureTypeNameSource,
            state.NativeParams);
        ApplyValidatedCeilingTypeNames(
            rvtInfo.Elements, elemByIdLookup,
            state.CeilingTypeNameSource);

        var paramDefNames = state.SceneParameterNames ?? CollectParameterDefinitionNames(state);
        state.SceneParameterNames = null;
        if (releaseExportData) state.ElemStrings = [];
        const int BIP_LEVEL_ELEV = -1007102;
        var levelElemIdSet = new HashSet<int>();
        var levelSamples = new List<(IReadOnlyList<int> References, double Elevation)>();
        foreach (var e in rvtInfo.Elements)
        {
            var facts = ResolveParameterNamesAndLevelFacts(e, paramDefNames);
            if (facts.IsStoredLevel) levelElemIdSet.Add(e.Id);
            if (facts.FirstElevation is double elevation && e.ReadReferences is { Count: > 0 } references)
                levelSamples.Add((references, elevation));
            state.ArchiveSceneParameters?.Invoke(e);
        }

        // Fix SYMBOL_ID_PARAM: record body stores it as -1 (null) for instances; SYMBOL_ID_PARAM
        // should always equal ELEM_TYPE_PARAM for FamilyInstances.
        foreach (var e in rvtInfo.Elements)
        {
            if (e.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedSymbolId)) continue;
            var symParam = e.ReadParameters.FirstOrDefault(p => p.Id == -1002000);
            if (symParam?.Value is not int sv || sv > 0) continue; // already valid
            if (e.FirstBuiltInTypeParameterValue is int tv && tv > 0)
            {
                e.Parameters.First(p => p.Id == -1002000).Value = tv;
                state.ArchiveSceneParameters?.Invoke(e);
            }
        }

        // Infer Level element elevations (LEVEL_ELEV = -1007102) via cross-reference: Elements on a
        // level store their level's elevation as LEVEL_ELEV in 0xFFFF BIP blocks.
        {
            if (levelElemIdSet.Count > 0)
            {
                var inferredLevelElevs = new Dictionary<int, double>(); // levelId -> elevation in feet
                foreach (var (references, elevation) in levelSamples)
                {
                    foreach (var refId in references)
                    {
                        if (!levelElemIdSet.Contains(refId)) continue;
                        // First sample in element order wins.
                        inferredLevelElevs.TryAdd(refId, elevation);
                        break;
                    }
                }

                // Assign LEVEL_ELEV to Level elements that don't already have it
                foreach (var levelId in levelElemIdSet)
                {
                    if (!inferredLevelElevs.TryGetValue(levelId, out double elev)) continue;
                    if (!elemByIdLookup.TryGetValue(levelId, out var levelElem)) continue;
                    if (levelElem.ArchivedParameterNameFacts?.HasElevationParameter
                        ?? levelElem.ReadParameters.Any(p => p.Id == BIP_LEVEL_ELEV)) continue; // already set

                    BipNames.Lookup.TryGetValue(BIP_LEVEL_ELEV, out string? bipName);
                    levelElem.Parameters.Add(new Parameter
                    {
                        Id = BIP_LEVEL_ELEV,
                        StorageType = StorageType.Double,
                        Value = elev,
                        IsReadOnly = BipHelpers.IsBipReadOnly(bipName),
                        Definition = new Definition { Id = BIP_LEVEL_ELEV, BuiltInParameter = bipName, Name = bipName }
                    });
                    // The sample may belong to another level the element references first, so this is not the stored value
                    // of this level. Stair placement must not use it.
                    rvtInfo.InferredLevelElevationIds.Add(levelId);
                    archiveParameters?.Invoke(levelElem);
                }
            }
        }

        // Compute INSTANCE_ELEVATION_PARAM (-1001360 = "Elevation from Level") for elements that
        // have LEVEL_ELEV (= their associated level's elevation) and a BoundingBox. Formula:
        // INSTANCE_ELEVATION_PARAM = BBox.MinZ - LEVEL_ELEV
        {
            const int BIP_INST_ELEV = -1001360;
            BipNames.Lookup.TryGetValue(BIP_INST_ELEV, out string? instElevName);

            foreach (var e in ElementsWithParameterEdits(rvtInfo.Elements, archiveParameters))
            {
                if (GeometryBox(e) is not { Length: >= 6 } bb) continue;
                var existing = e.ReadParameters.FirstOrDefault(p => p.Id == BIP_INST_ELEV);
                if (existing?.Value is double) continue; // already a real double value

                var le = e.ReadParameters.FirstOrDefault(p => p.Id == BIP_LEVEL_ELEV);
                if (le?.Value is not double levelElev) continue;

                double instElev = bb[2] - levelElev; // MinZ - level elevation

                if (existing != null)
                    e.Parameters.First(p => p.Id == BIP_INST_ELEV).Value = instElev; // update the null entry
                else
                    e.Parameters.Add(new Parameter
                    {
                        Id = BIP_INST_ELEV,
                        StorageType = StorageType.Double,
                        Value = instElev,
                        IsReadOnly = BipHelpers.IsBipReadOnly(instElevName),
                        Definition = new Definition { Id = BIP_INST_ELEV, BuiltInParameter = instElevName, Name = instElevName }
                    });
            }
        }

        // Export Tf class schemas to public API
        if (state?.TfClassSchemas.Count > 0)
        {
            rvtInfo.ClassSchemas = new Dictionary<string, Model.ClassSchema>();
            foreach (var (name, def) in state.TfClassSchemas)
            {
                rvtInfo.ClassSchemas[name] = new Model.ClassSchema
                {
                    Name = name,
                    Fields = def.Fields.Select(f => new Model.ClassField
                    {
                        Name = f.Name,
                        Type = TfClassRegistry.TypeName(f.Type)
                    }).ToList()
                };
            }
        }

        ResolveTypeParams(rvtInfo, elemByIdLookup, state, archiveParameters);
        ApplyDetailLines(rvtInfo, state);
        ApplyBlockSignatureCategories(rvtInfo, state);
        passCompleted?.Invoke();
        // Native (schema-deserialized) params land BEFORE the default-emitting passes so
        // authoritative stored values are not blocked by add-if-missing defaults.
        var nativeTableScratch = archiveParameters != null && state?.PartitionScratch is { } nativeBacking
            ? new NativeTableEffectsScratch(nativeBacking) : null;
        // Resolve zero IDs with display units in the compact reader.
        ApplyNativeParams(rvtInfo, state, elemByIdLookup, deferZeroElementIds: releaseExportData,
            effectsScratch: nativeTableScratch, sceneOnly: sceneOnly);
        TraceElement(rvtInfo, "after-native");
        if (state != null)
        {
            if (!sceneOnly) ApplySerializedHostParentIds(rvtInfo.Elements, state.NativeParams);
            ApplySerializedRailingData(
                rvtInfo.Elements, state.NativeParams, state.ElemClassIdx);
        }
        FixCategoryFromClassIdx(rvtInfo, state);
        PropagateInstanceCategoryFromType(rvtInfo, elemByIdLookup, materialGuesses, fromFamily, state, archiveParameters);
        TraceElement(rvtInfo, "before-prune");
        // the domains of the table are those verified on Revit 2022 projects; the schema of another release is not pruned by them
        if (state?.ReadsOwnLayout != true)
            PruneNativeFieldTableOutsideDomains(rvtInfo, state?.ElemClassIdx, archiveParameters, nativeTableScratch);
        else
            PruneNativeFieldTableOutsideDomains(rvtInfo, state!.ElemClassIdx, archiveParameters, nativeTableScratch, ownSchema: true,
                withoutGuess: e => TookFamilyCategory(e, fromFamily, state) ? CategoryWithoutFamily(e, elemByIdLookup, state)
                    : e.NativeHeaderCategoryId is int stated && stated != -1 ? stated : null);
        nativeTableScratch = null;
        TraceElement(rvtInfo, "after-prune");
        if (state != null)
        {
            ApplySerializedSystemTypeIdentity(rvtInfo.Elements, state, elemByIdLookup);
            ApplyValidatedOriginalFamilySymbols(rvtInfo.Elements, state, elemByIdLookup);
            ApplyOwnFamilyCutoutInputs(rvtInfo.Elements, state, elemByIdLookup);
            ApplyOwnExtraHosts(rvtInfo.Elements, state);
            if (state.CollectPrintGraphics)
            {
                ApplyPlanFixtureGraphics(rvtInfo.Elements, state);
                foreach (var detail in rvtInfo.Elements)
                {
                    if (detail.OwnerViewId is not > 0) continue;
                    if (detail.CategoryId == (int)BuiltIns.BuiltInCategory.OST_DetailComponents
                        && detail.Transform is { SymbolId: > 0 } placement)
                    {
                        var graphics = state.DetailGraphicsByElement.GetValueOrDefault((uint)placement.SymbolId);
                        (detail.DetailSymbolFills, detail.DetailSymbolLines) = (graphics?.Fills, graphics?.Lines);
                    }
                    else if (state.DetailGraphicsByElement.GetValueOrDefault((uint)detail.Id)?.Repetition is { } repetition
                        && StoredClass((uint)detail.Id) == "CurveElem"
                        && IsRigidPlacement(repetition.Transform)
                        && state.NativeParams.GetValueOrDefault((uint)detail.Id) is { } curve
                        && curve.Fields.GetValueOrDefault("3430:m_symbolId") is > 0 and int attributesId
                        && StoredClass((uint)attributesId) == "RepeatingDetailAttributes"
                        && state.NativeParams.GetValueOrDefault((uint)attributesId) is { } attributes
                        && attributes.Fields.GetValueOrDefault("m_detail") == repetition.SymbolId
                        && state.DetailGraphicsByElement.GetValueOrDefault((uint)repetition.SymbolId)?.Fills is { Count: > 0 } fills)
                        detail.RepeatingDetail = new(repetition, fills);
                    // A legend component places the record that holds its graphics, once.
                    else if (detail.Geometry?.Instances is [{ Transform: { Length: 12 } held } holder]
                        && state.LegendHolderGraphics.GetValueOrDefault((uint)holder.SymbolId) is { } legend
                        && StoredClass((uint)detail.Id) == "LegendComponent"
                        && IsRigidPlacement(held))
                    {
                        (detail.DetailSymbolFills, detail.DetailSymbolLines) = (legend.Fills, legend.Lines);
                        detail.DetailSymbolPlacement = new InstanceTransform
                        {
                            BasisX = held.AsSpan()[0..3].ToArray(), BasisY = held.AsSpan()[3..6].ToArray(),
                            BasisZ = held.AsSpan()[6..9].ToArray(), Origin = held.AsSpan()[9..12].ToArray(),
                        };
                    }
                }
                string? StoredClass(uint id) => state.NativeRootClassNames.GetValueOrDefault(id)
                    ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(id));

                ApplyMechanicalPlanStrokes(rvtInfo.Elements, state, elemByIdLookup);
            }
            ApplySolidTrimmedAxis(rvtInfo.Elements);
            ApplyValidatedCeilingCanonicalTypes(rvtInfo.Elements, state, elemByIdLookup);
            ApplySerializedStairData(
                rvtInfo.Elements,
                state.StairElementRootSource,
                state.StairTypeRootSource, elemByIdLookup);
            StairComponentSource.Apply(rvtInfo.Elements, state, elemByIdLookup);
        }
        if (state != null)
        {
            ApplyValidatedMemberTypeNames(
                rvtInfo.Elements, elemByIdLookup,
                state.NativeParams, state.ElementNameTable,
                state.NativeElementNames);
        }
        AddCategoryAndFamilyParams(rvtInfo, archiveParameters);
        passCompleted?.Invoke();
        AddCurveLengths(rvtInfo, archiveParameters);
        ApplyMaterialAppearance(rvtInfo, state, elemByIdLookup);
        ApplyHvacSpaceTypeParams(state, elemByIdLookup);
        if (state != null) ApplySerializedRoomNames(rvtInfo.Elements, state.RoomNameSource);
        if (state != null) ApplySerializedSpatialPhases(rvtInfo, state);
        if (state != null) ApplySerializedRoomPlanAreas(rvtInfo, state);
        if (state != null) ApplySerializedPlanBoundaries(rvtInfo, state);
        if (state != null) ApplySerializedSpaceBoundaries(
            rvtInfo.Elements, state.RoomNameSource, state.SpaceBoundarySource, state.SpaceLiteralBoundaries,
            state.SeparateFacesWithDistinctOpenings);
        ApplyRoomParams(rvtInfo, elemByIdLookup, archiveParameters);
        ApplySheetParams(rvtInfo, state, elemByIdLookup);
        ApplyTextNotes(rvtInfo, state);
        ApplyViewports(rvtInfo, state);
        ApplyViewPlanes(rvtInfo, state);
        ApplyViewCrops(rvtInfo, state);
        ApplyImageSizes(rvtInfo, state);
        ApplyViewportScales(rvtInfo, state);
        AddViewAndDatumDefaults(rvtInfo, archiveParameters, state);
        AddCurtainQuantities(rvtInfo, archiveParameters);
        // The browser and scene paths do not run the detached quantity pass concurrently.
        // Finish each enriched parameter list before writing it back to scratch.
        bool combineFamilyRules = archiveParameters != null && (sceneOnly || OperatingSystem.IsBrowser());
        if (!combineFamilyRules) EnrichTypeLevelBips(rvtInfo, state, elemByIdLookup);
        // These detached bodies supply IFC quantities. Scene consumers use the visible geometry and public parameters.
        var quantities = detailLevelQuantities && !sceneOnly && state != null && state.PartitionScratch == null && !OperatingSystem.IsBrowser()
            && SymbolDiagPath == null && !GRepParserV2.IsDecodeTracingEnabled()
            && Environment.GetEnvironmentVariable("RVTIO_MESH_LOG") != "1"
            && Environment.GetEnvironmentVariable("RVTIO_TRACE_ID") == null
            && !TfBlockDeserializer.CaptureAllFields && !TfBlockDeserializer.RequiresOrderedIdReads
            ? Task.Run(() => ApplyCoarseDoorWindowSurfaces(rvtInfo, state)) : null;
        try { ApplyParameterAndSketchPasses(); }
        finally { quantities?.GetAwaiter().GetResult(); }
        if (quantities == null && state != null && detailLevelQuantities && !sceneOnly) ApplyCoarseDoorWindowSurfaces(rvtInfo, state);
        // The quantity pass was the last to place symbol geometry, so the cache of placed symbols goes here, and with it its
        // references to the decoded blocks, instead of living through the passes below.
        if (state != null) state.SymbolPlacementGeometry = null;
        // It was also the last reader of the decoded geometry blocks: every element has its own geometry by now.
        if (releaseDecodedGeometry) state?.ReleaseDecodedGeometry();
        ReportPhaseTime("coarse door and window quantities");
        ApplyFramingCopingDistance(rvtInfo);
        ApplyColumnAttachments(rvtInfo);
        ApplyMovesWithGrids(rvtInfo);
        ApplyEditedByCategoryRules(rvtInfo, state);
        ApplyCapturedCurveStyles(rvtInfo, state);
        ReportPhaseTime("framing, attachments and styles");
        // Reference precedence needs the final decoded instance/type parameter sets.
        if (state != null)
        {
            if (!sceneOnly)
            {
                ApplyValidatedFloorTypeReferenceNames(
                    rvtInfo.Elements, elemByIdLookup,
                    state.FloorTypeNameSource, state.NativeParams, state);
                ApplyValidatedCeilingTypeReferenceNames(
                    rvtInfo.Elements,
                    state.CeilingTypeNameSource,
                    state.NativeParams, state.ElemClassIdx, elemByIdLookup);
                ApplyValidatedWindowTypeReferenceNames(
                    rvtInfo.Elements, elemByIdLookup,
                    state.NativeParams, state.ElementNameTable);
                ApplyValidatedProxyTypeReferenceNames(
                    rvtInfo.Elements, elemByIdLookup,
                    state.NativeParams, state.ElementNameTable);
                ApplyValidatedWallSweepTypeReferenceNames(rvtInfo.Elements, state);
                ApplyValidatedDistributionTypeReferenceNames(rvtInfo.Elements, state);
                ApplyValidatedRoofOrRailingTypeReferenceNames(rvtInfo.Elements, state);
            }
            ApplyValidatedRailingLengths(rvtInfo.Elements, state);
            ApplyValidatedFamilyNamesFromCanonicalTypeId(rvtInfo.Elements, state);
            ApplyValidatedDoorTypeNames(rvtInfo.Elements, state, elemByIdLookup);
            ApplyValidatedIfcTypeObjectNames(rvtInfo.Elements, state);
            ApplyBasicWallTypeFunctions(rvtInfo.Elements, state.BasicWallTypeFunctions);
            ApplyStackedWallTypes(rvtInfo.Elements, state);
            ApplyCurtainTypeNames(rvtInfo.Elements, state);
            ApplyBasicWallTypeNames(rvtInfo.Elements, state);
            ApplyCurtainFamilyHosts(rvtInfo.Elements, state);
            ApplyCurtainPanelOrders(rvtInfo.Elements, state);
            RepairBasicWallTypeFunctionBodyFallbacks(rvtInfo.Elements, state);
        }
        if (archiveParameters == null)
            Parallel.For(0, rvtInfo.Elements.Count, index => FillScheduleLevelAndPanelDimensions(rvtInfo.Elements[index]));
        else
            foreach (var element in ElementsWithParameterEdits(rvtInfo.Elements, archiveParameters))
                FillScheduleLevelAndPanelDimensions(element);

        static void FillScheduleLevelAndPanelDimensions(Element e)
        {
            if (e.CanSkipArchivedLocalRule(Element.LocalParameterRules.PanelDimensions)
                && (e.ScheduleLevelFromStoredFields || e.CanSkipArchivedLocalRule(Element.LocalParameterRules.ScheduleLevel)))
                return;
            Parameter? level = null, height = null, panelHeight = null, width = null, panelWidth = null;
            bool hasScheduleLevel = false;
            foreach (var p in e.ReadParameters)
            {
                switch (p.Id)
                {
                    case -1001952: level = p; break;
                    case -1002062: hasScheduleLevel = true; break;
                    case -1001300: height = p; break;
                    case -1010300: panelHeight = p; break;
                    case -1001301: width = p; break;
                    case -1010301: panelWidth = p; break;
                }
            }
            if (!hasScheduleLevel && !e.ScheduleLevelFromStoredFields && level?.Value is int levelId && levelId > 0)
                e.Parameters.Add(BipHelpers.MakeBipParam(-1002062, "SCHEDULE_LEVEL_PARAM", StorageType.ElementId, levelId));

            // Each curtain panel dimension has two parameter IDs. Fill the missing one.
            if (height?.Value is double gv && panelHeight == null)
            {
                e.Parameters.Add(BipHelpers.MakeBipParam(-1010300, "CURTAIN_WALL_PANELS_HEIGHT", StorageType.Double, gv));
                if (e.BoundingBoxDimensionParamIds is { } estimates && estimates.Contains(-1001300) && !estimates.Contains(-1010300))
                    e.BoundingBoxDimensionParamIds = [.. estimates, -1010300];
            }
            else if (panelHeight?.Value is double pv && height == null)
            {
                e.Parameters.Add(BipHelpers.MakeBipParam(-1001300, "GENERIC_HEIGHT", StorageType.Double, pv));
                if (e.BoundingBoxDimensionParamIds is { } estimates && estimates.Contains(-1010300) && !estimates.Contains(-1001300))
                    e.BoundingBoxDimensionParamIds = [.. estimates, -1001300];
            }
            if (panelWidth?.Value is double pw && width == null)
            {
                e.Parameters.Add(BipHelpers.MakeBipParam(-1001301, "GENERIC_WIDTH", StorageType.Double, pw));
                if (e.BoundingBoxDimensionParamIds is { } estimates && estimates.Contains(-1010301) && !estimates.Contains(-1001301))
                    e.BoundingBoxDimensionParamIds = [.. estimates, -1001301];
            }
            else if (width?.Value is double gw && panelWidth == null)
            {
                e.Parameters.Add(BipHelpers.MakeBipParam(-1010301, "CURTAIN_WALL_PANELS_WIDTH", StorageType.Double, gw));
                if (e.BoundingBoxDimensionParamIds is { } estimates && estimates.Contains(-1001301) && !estimates.Contains(-1010301))
                    e.BoundingBoxDimensionParamIds = [.. estimates, -1010301];
            }
        }
        ReportPhaseTime("type names and remaining model rules");
        CreateElemTablePlaceholders(rvtInfo, state, elemByIdLookup);
        ApplyHeaderBoundingBoxes(rvtInfo, state);
        if (!releaseExportData) Parameter.ResolveZeroElementIds(rvtInfo, state);
        // Last, so that the passes above do with these elements what they did before; only their category changes.
        ApplyStoredFamilyCategories(rvtInfo.Elements, fromFamily, elemByIdLookup, state);
        WithdrawMaterialGuesses(materialGuesses, elemByIdLookup, state);
        if (state?.ReadsOwnLayout == true) ClearMaterialFamilyLinks(rvtInfo.Elements, state);
        // NOTE: PropagateFamilyTypeValues remains disabled. The chain rule that works perfectly for
        // instance 0x0702 values (value of entry K belongs to chain[K] = next entry's binKey) does
        // NOT generalize to type-level 0x0725 values.
        ReportPhaseTime("element placeholders, header bounds and references");
        return elemByIdLookup;

        void ReportPhaseTime(string name)
        {
            if (!measurePhaseDetails) return;
            long now = Environment.TickCount64;
            Console.WriteLine($"IOExtend phases/levels: {name} {now - phaseStarted} ms");
            phaseStarted = now;
        }

        void ApplyParameterAndSketchPasses()
        {
            ApplyFamilyParameterRules(rvtInfo, state, elemByIdLookup, enrichTypeLevels: combineFamilyRules);
            ApplyDerivedDesignOptionName(rvtInfo, archiveParameters);
            ApplyCurveDriverLevelParams(rvtInfo, elemByIdLookup);
            ApplyInstancePlacementParameters(rvtInfo, state?.ElemClassIdx, elemByIdLookup, archiveParameters, sceneOnly);
            ApplyStructuralColumnParams(rvtInfo, elemByIdLookup, archiveParameters);
            ApplyRoomLevelParams(rvtInfo, elemByIdLookup, archiveParameters);
            ApplyFramingSymbolLength(rvtInfo, elemByIdLookup, archiveParameters);
            if (state != null) ApplyMullionSymbolLength(rvtInfo.Elements, state.NativeParams, archiveParameters, state.MitredMullionAxes);
            if (state != null) ApplyCurtainPanelCells(rvtInfo.Elements, state.NativeParams);
            if (state != null) ApplySceneCurveFacts(rvtInfo.Elements, state.NativeParams);
            ApplyRoomBuildingTypeLoads(rvtInfo, archiveParameters);
            ApplyHeadHeight(rvtInfo, elemByIdLookup, archiveParameters, sceneOnly);
            ApplyStructuralConnectionParams(rvtInfo, elemByIdLookup, archiveParameters);
            ApplyCrossSectionRotation(rvtInfo, elemByIdLookup, archiveParameters);
            ApplyDetailCurveFlag(rvtInfo, state?.ElemClassIdx, archiveParameters);
            passCompleted?.Invoke();
            if (measurePhaseDetails) phaseStarted = Environment.TickCount64;
            ApplyStoredPhases(rvtInfo, state?.ElemClassIdx,
                state?.ProjectPhaseOrderSource is { BlockCount: 1, PhaseIds: { } phaseOrder } ? phaseOrder : null, archiveParameters);
            TraceElement(rvtInfo, "after-phases");
            ReportPhaseTime("stored phases");
            BuildSketchTopology(rvtInfo, state, elemByIdLookup);
            ReportPhaseTime("sketch topology");
            // Needs WALL_BASE_CONSTRAINT / WALL_HEIGHT_TYPE emitted by the passes above.
            ApplyComputedHeights(rvtInfo, state, sceneOnly);
            ReportPhaseTime("computed heights");
            ApplyBipKeyedStrings(rvtInfo, state);
            ReportPhaseTime("built-in strings");
            if (state != null) Revit2027ApiValues.Apply(rvtInfo, state, elemByIdLookup);
            ReportPhaseTime("Revit 2027 values");
            if (archiveParameters != null && Environment.GetEnvironmentVariable("RVTIO_TRACE_ID") == null)
                FinalizeArchivedLocalParameters(rvtInfo, state, archiveParameters);
            else
            {
                ApplyWorksets(rvtInfo, state);
                TraceElement(rvtInfo, "before-fixphase");
                FixUnresolvedPhaseCreated(rvtInfo, archiveParameters);
                TraceElement(rvtInfo, "after-fixphase");
                FixWallStructuralUsage(rvtInfo, archiveParameters);
                FixWallBaseConstraint(rvtInfo, archiveParameters);
            }
            ReportPhaseTime("local parameter rules");
            FixNodeConnectionStatus(rvtInfo, state);
            AddCategoryConstantParams(rvtInfo, state);
            // Wall centrelines the pattern scan missed need the width filled by type propagation.
            if (state != null)
                foreach (var e in rvtInfo.Elements)
                    if (e.CategoryId == -2000011 && e.Location == null)
                        BuildLocationFromTailLine(e, (uint)e.Id, state);
            ComputeSketchQuantities(rvtInfo, state, elemByIdLookup);
            if (state?.ReadsOwnLayout == true) MarkNestedComponentParameters(rvtInfo.Elements, state, elemByIdLookup);
            ReportPhaseTime("node status, category constants, wall centrelines and sketch quantities");
        }
    }

    /// <summary>A family symbol stores the values of the components nested in it beside its own. The parameter definition names its family
    /// (m_famId): one of another family than the symbol's is no parameter of the element, so a size looked up by name must pass it by.</summary>
    internal static void MarkNestedComponentParameters(IReadOnlyList<Element> elements, ParsingState state, IReadOnlyDictionary<int, Element> byId)
    {
        foreach (var element in elements)
        {
            int? family = element.SymbolFamilyId ?? (element.FamilyTypeId > 0 && byId.TryGetValue(element.FamilyTypeId, out var type) ? type.SymbolFamilyId : null);
            if (family is not > 0) continue;
            foreach (var parameter in element.Parameters)
                if (parameter.Id > 0 && state.NativeParams.GetValueOrDefault((uint)parameter.Id)?.Fields.TryGetValue("m_famId", out int owner) == true
                    && owner > 0 && owner != family)
                    (element.NestedComponentParamIds ??= []).Add(parameter.Id);
        }
    }

    /// <summary>The box the parser rules measure: the tight box of the decoded geometry, else the
    /// element's own box. Before the header outline took Element.BoundingBox over (the API envelope)
    /// this was the value of Element.BoundingBox alone.</summary>
    internal static double[]? GeometryBox(Element element) => element.Geometry?.BoundingBox ?? element.BoundingBox;

    /// <summary>
    /// The axis-aligned outline the element header stores is the element's bounding box, in every
    /// release (the box the application reports); the tighter box of the decoded geometry stays on
    /// Geometry.BoundingBox. A header that stores no outline clears the box: the materials, levels
    /// and groups the geometry gave a box have none in the application either. Records that
    /// disagree leave the element unchanged.
    /// </summary>
    internal static void ApplyHeaderBoundingBoxes(RevitFileInfo rvtInfo, ParsingState? state)
    {
        if (state == null) return;
        foreach (var e in rvtInfo.Elements)
            if (state.HeaderBoundingBoxes.TryGetValue((uint)e.Id, out var box) && box != null)
            {
                e.BoundingBox = box.Present ? box.Box : null;
                e.BoundingBoxIsHeaderOutline = box.Present;
                if (box.RegenOnly is { } parents) e.RegenOnlyParents = Array.ConvertAll(parents, parent => unchecked((int)parent));
            }
        state.ReleaseSceneHeaderBoundingBoxes();
    }

    // The source is freshly placed geometry. Its faces already own their coordinates.
    private static int LastFaceNode(List<GeoFace> faces) =>
        faces.Count == 0 ? 0 : faces.Max(face => Math.Max(Math.Abs(face.GeometryNode), Math.Abs(face.DisplayFace.GeometryNode)));

    internal static void AppendPlacedGeometry(GeometryData target, GeometryData source, long? instanceOrder = null)
    {
        int lastNode = LastFaceNode(target.Faces);
        AppendPlacedGeometry(target, source, ref lastNode, instanceOrder);
    }

    private static void AppendPlacedGeometry(GeometryData target, GeometryData source, ref int lastNode, long? instanceOrder = null)
    {
        int faceOffset = target.Faces.Count;
        target.UntriangulatedFaces += source.UntriangulatedFaces;
        if (source.ViewFacingLines is { Count: > 0 } viewLines)
            (target.ViewFacingLines ??= []).AddRange(viewLines);
        // Geometry node ids are unique within one GeometryData: the appended nodes follow the
        // existing ones. (a negative id marks a node that Revit does not take, see
        // GRepParserV2).
        int nodeOffset = lastNode;

        foreach (var face in source.Faces)
        {
            face.GeometryNode += Math.Sign(face.GeometryNode) * nodeOffset;
            lastNode = Math.Max(lastNode, Math.Abs(face.GeometryNode));
            if (instanceOrder is { } and not 0 && face.NodeOrder != 0)
                face.NodeOrder = GRepParserV2.NestOrderKey(instanceOrder.Value, face.NodeOrder);
            if (face.DrawnDuplicate is not { } drawn) continue;
            drawn.GeometryNode += Math.Sign(drawn.GeometryNode) * nodeOffset;
            lastNode = Math.Max(lastNode, Math.Abs(drawn.GeometryNode));
            if (instanceOrder is { } and not 0 && drawn.NodeOrder != 0)
                drawn.NodeOrder = GRepParserV2.NestOrderKey(instanceOrder.Value, drawn.NodeOrder);
        }
        target.Faces.AddRange(source.Faces);

        // the nodes with an id follow the appended faces (node 0, the faces without a node id,
        // would merge with the nodes of the target)
        if (source.MeshNodes is { Count: > 0 })
            foreach (var node in source.MeshNodes.Where(node => node.Node != 0))
                (target.MeshNodes ??= new()).Add(node with
                {
                    Node = node.Node + Math.Sign(node.Node) * nodeOffset,
                    NodeOrder = instanceOrder is { } and not 0 && node.NodeOrder != 0 ? GRepParserV2.NestOrderKey(instanceOrder.Value, node.NodeOrder) : node.NodeOrder,
                });

        if (source.NodeMeasures is { Count: > 0 })
            foreach (var measure in source.NodeMeasures.Where(measure => measure.Node != 0))
                (target.NodeMeasures ??= new()).Add(measure with { Node = measure.Node + Math.Sign(measure.Node) * nodeOffset });

        if (source.BrepSolids is { Count: > 0 })
        {
            target.BrepSolids ??= new List<GeoBrepSolid>();
            if (faceOffset != 0)
                foreach (var solid in source.BrepSolids)
                    solid.FaceIndices.Offset(faceOffset);
            target.BrepSolids.AddRange(source.BrepSolids);
        }
    }

    /// <summary>
    /// Elements whose PHASE_CREATED couldn't be resolved from a phase reference emit the -1
    /// sentinel (EnrichTypeLevelBips): curtain-wall sub-elements - mullions, panels, grid lines -
    /// plus ElemTable-covered instances that carry no phase reference in their block.
    /// </summary>
    internal static void FinalizeArchivedLocalParameters(RevitFileInfo info, ParsingState? state, Action<Element> archiveParameters)
    {
        // The dominant phase is fixed before editing. These rules update disjoint fields on each element.
        int dominantPhase = DominantCreatedPhase(info.Elements);
        object? phaseValue = dominantPhase > 0 ? Parameter.BoxParsedValue(dominantPhase) : null;
        var worksets = state?.ElemWorksets.Count > 0 ? state : null;
        bool nonWorkshared2027 = worksets?.WideSchema?.Release == 2027 && info.SerializedIsWorkshared == false;
        foreach (var element in ElementsWithParameterEdits(info.Elements, archiveParameters))
        {
            if (worksets != null) ApplyWorkset(element, worksets, nonWorkshared2027);
            if (phaseValue != null) SetUnresolvedCreatedPhase(element, phaseValue, useArchive: true);
            TryFixWallStructuralUsage(element);
            FixWallBaseConstraint(element);
        }
    }

    private static void FixUnresolvedPhaseCreated(RevitFileInfo info, Action<Element>? archiveParameters)
    {
        int domPhase = DominantCreatedPhase(info.Elements);
        if (domPhase <= 0) return;
        object? phaseValue = Parameter.BoxParsedValue(domPhase);

        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
            SetUnresolvedCreatedPhase(e, phaseValue, useArchive: archiveParameters != null);
    }

    private static void SetUnresolvedCreatedPhase(Element e, object? phaseValue, bool useArchive)
    {
        if (e.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedCreatedPhase)) return;
        if (useArchive && phaseValue is int id && e.TryReplaceArchivedPhase(created: true, id)) return;
        int index = -1;
        foreach (var parameter in e.ReadParameters)
        {
            index++;
            if (parameter.Id != -1012100 || parameter.Value is not int value || value >= 0) continue;
            var editable = e.Parameters[index];
            editable.Value = phaseValue;
            editable.StorageType = StorageType.ElementId;
            break;
        }
    }

    /// <summary>
    /// The wall block field we read at anchor+36 as WALL_STRUCTURAL_USAGE is effectively a constant
    /// (~always 1) - it is NOT the structural-usage enum. So derive WALL_STRUCTURAL_USAGE from the
    /// significant flag we already emit.
    /// </summary>
    internal static void FixWallStructuralUsage(RevitFileInfo info, Action<Element>? archiveParameters = null)
    {
        foreach (var e in info.Elements)
            if (TryFixWallStructuralUsage(e)) archiveParameters?.Invoke(e);
    }

    private static bool TryFixWallStructuralUsage(Element e)
    {
        if (e.CanSkipArchivedLocalRule(Element.LocalParameterRules.WallStructuralUsage)) return false;
        int? sig = null;
        var parameters = e.ReadParameters;
        int usageIndex = -1, index = -1;
        foreach (var p in parameters)
        {
            index++;
            if (p.Id == -1001596 && p.Value is int sv && (sv == 0 || sv == 1)) sig = sv;
            else if (p.Id == -1001119) usageIndex = index;
        }
        if (sig is int s && usageIndex >= 0 && parameters[usageIndex].Value is not > 1)
        {
            var usage = e.Parameters[usageIndex];
            usage.Value = s;
            usage.StorageType = StorageType.Integer;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Assign category from the element's own block classId via the high-purity census table (<see
    /// cref="TfClassRegistry.HighPurityClassCategory"/>), using the continuous-walk classId map -
    /// far more than the per-chunk BlockParser registry pass reaches.
    /// </summary>
    private static void FixCategoryFromClassIdx(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.ElemClassIdx.Count == 0) return;
        var nameByCat = new Dictionary<int, string?>();
        foreach (var e in info.Elements)
            if (e.CategoryId is int c && c != -1 && e.Category != null && !nameByCat.ContainsKey(c))
                nameByCat[c] = e.Category;

        foreach (var e in info.Elements)
        {
            if (e.Id < 0) continue;
            int? category = state.CurrentFramedCategories.GetValueOrDefault((uint)e.Id)
                ?? CategoryOfClass(e.Id, e.NativeHeaderCategoryId, state);
            if (category is not int cat) continue;
            if (e.CategoryId == cat && (e.Id != 0 || e.ReadParameters.Any(p => p.Id == -1140362))) continue;
            e.CategoryId = cat;
            if (nameByCat.TryGetValue(cat, out var nm) || BuiltInCategoryNames.Lookup.TryGetValue(cat, out nm)) e.Category = nm;
            var cp = e.ParameterByIdForEdit(-1140362);
            if (cp != null) { cp.Value = cat; cp.StorageType = StorageType.ElementId; }
            else e.Parameters.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, cat));
            var cpm = e.ParameterByIdForEdit(-1140363);
            if (cpm != null) { cpm.Value = cat; cpm.StorageType = StorageType.ElementId; }
            else e.Parameters.Add(BipHelpers.MakeBipParam(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, cat));
            state.ArchiveSceneParameters?.Invoke(e);
        }
    }

    /// <summary>Whether the file stores a category record of a family (FamilyBase.m_categoryId) for the element, whichever it is.</summary>
    private static bool StoresFamilyCategory(int id, ParsingState state) =>
        DecodedFamilyCategory(id, state) != null;

    /// <summary>The category value the file stores for a family (FamilyBase.m_categoryId): -1 when the family stores
    /// none; null when the element is none or the field was not decoded.</summary>
    private static int? DecodedFamilyCategory(int id, ParsingState state) =>
        id > 0 && state.NativeParams.TryGetValueHaving((uint)id, NativeParameterStore.Features.FamilyCategory, out var record)
            && record.Fields.TryGetValue("1773:m_categoryId", out int category) ? category : null;

    /// <summary>The category the file stores for a family (FamilyBase.m_categoryId); null when the element is none,
    /// states none (-1), or the field was not decoded.</summary>
    private static int? StoredFamilyCategory(int id, ParsingState state) =>
        DecodedFamilyCategory(id, state) is int category && category != -1 ? category : null;

    /// <summary>The category <see cref="FixCategoryFromClassIdx"/> gives an element whatever category it has: that of its
    /// framed record, of its header in a file of Revit 2027 read by its own schema, or of its class. Null when it has none.</summary>
    internal static int? CategoryOfClass(int id, int? nativeHeaderCategoryId, ParsingState state)
    {
        if (id < 0) return null;
        if (state.CurrentFramedCategories.GetValueOrDefault((uint)id) is int current) return current;
        if (state.WideSchema?.Release == 2027 && !state.R22View && nativeHeaderCategoryId is int header && header != -1) return header;
        return state.ElemClassIdx.TryGetValue((uint)id, out var cls) && TfClassRegistry.HighPurityClassCategory.TryGetValue(cls, out int category)
            ? category : null;
    }

    /// <summary>Notes that an element took its category from a family, directly or through another element that did.</summary>
    private static void NoteFamilySource(HashSet<int> fromFamily, Element element, int source, ParsingState? state)
    {
        if (state != null && (fromFamily.Contains(source) || StoresFamilyCategory(source, state))) fromFamily.Add(element.Id);
    }

    /// <summary>
    /// A family has the category the file stores for it, while the passes above guess one from its references. An element
    /// that took such a guess from a family is mostly part of that family's own document (a font, a style, a parameter
    /// definition), not a type or an instance of it: it keeps only what the file states, the category of its header or, for
    /// an instance, that of the family of its symbol.
    /// </summary>
    private static void ApplyStoredFamilyCategories(List<Element> elements, HashSet<int> fromFamily,
        IReadOnlyDictionary<int, Element> byId, ParsingState? state)
    {
        if (state == null) return;
        foreach (var e in elements)
        {
            // placeholders added after propagation were not marked at the start
            e.IsFamilyDefinition |= StoresFamilyCategory(e.Id, state);
            if (StoresFamilyCategory(e.Id, state))
            {
                // a record outside the element table was built without its header, which the reader decoded all the same
                if (e.IsDiscovered) e.NativeHeaderCategoryId ??= state.HeaderCategories.GetValueOrDefault((uint)e.Id);
                int? own = StoredFamilyCategory(e.Id, state);
                if (!e.CategoryId.HasValue && own.HasValue) e.FamilyCategoryToRestore ??= own;
                ReplaceCategory(e, own, family: true);
                // a family restored like this reports both category parameters, empty where it had neither
                SetFamilyCategoryParams(e, e.NativeHeaderCategoryId, addEmpty: e.FamilyCategoryToRestore.HasValue);
            }
            else if (TookFamilyCategory(e, fromFamily, state))
                ReplaceCategory(e, CategoryWithoutFamily(e, byId, state));
        }
    }

    /// <summary>Whether <see cref="ApplyStoredFamilyCategories"/> replaces the category of an element that is no family: it took it from
    /// one, and its class has none.</summary>
    private static bool TookFamilyCategory(Element e, HashSet<int> fromFamily, ParsingState state) =>
        fromFamily.Contains(e.Id) && !StoresFamilyCategory(e.Id, state) && CategoryOfClass(e.Id, e.NativeHeaderCategoryId, state) == null;

    /// <summary>The category the file states for an element that took a guess from a family.</summary>
    private static int? CategoryWithoutFamily(Element e, IReadOnlyDictionary<int, Element> byId, ParsingState state)
    {
        if (e.NativeHeaderCategoryId is int stated && stated != -1) return stated;
        // its appearance block makes it a material, see WithdrawMaterialGuesses
        if (state.MaterialAppearances.ContainsKey((uint)e.Id)) return (int)BuiltIns.BuiltInCategory.OST_Materials;
        return CategoryOfSymbolFamily(e.Id, state) ?? HeaderCategoryOfType(e, byId, state);
    }

    /// <summary>In a file read by its own schema: the category the header of an element's type states. A model text has none in its
    /// own header, its type has. Null when the type is no symbol or states none, and for a sketch, which stores no type.</summary>
    internal static int? HeaderCategoryOfType(Element e, IReadOnlyDictionary<int, Element> byId, ParsingState state) =>
        state.ReadsOwnLayout && e.TypeId > 0 && !state.IsSketch((uint)e.Id)
            && byId.GetValueOrDefault(e.TypeId) is { NativeIsSymbol: true, NativeHeaderCategoryId: int category } && category != -1
            ? category : null;

    /// <summary>The stored category of the family of an instance's master or display symbol; null for any other element.</summary>
    private static int? CategoryOfSymbolFamily(int id, ParsingState state)
    {
        if (state.NativeParams.GetValueOrDefault((uint)id) is not { } record) return null;
        // A family instance names its master symbol (FamilyInstance.m_masterSymbolId); another instance names the symbol
        // of its own display (InstanceInfo.m_symbolId). Both go through the symbol to its family; no guessed type is used.
        foreach (string key in new[] { "m_masterSymbolId", "1794:m_masterSymbolId", "2237:m_symbolId" })
            if (record.Fields.TryGetValue(key, out int symbol) && symbol > 0
                && state.NativeParams.GetValueOrDefault((uint)symbol) is { } symbolRecord
                && (symbolRecord.Fields.TryGetValue("1829:m_familyId", out int family)
                    || symbolRecord.Fields.TryGetValue("m_familyId", out family))
                && family > 0
                && DecodedFamilyCategory(family, state) is int stored)
                return stored == -1 ? null : stored;
        return null;
    }

    /// <summary>Gives an element another category, or none, in its ELEM_CATEGORY_PARAM and _MT too where it has them, and
    /// notes what it had before for <see cref="RvtDocument"/>. The parameters of a family are left to
    /// <see cref="SetFamilyCategoryParams"/>: they do not follow its category.</summary>
    private static void ReplaceCategory(Element e, int? category, bool family = false)
    {
        e.Replaced ??= new Element.ReplacedCategory(e.CategoryId, e.Category, family);
        e.CategoryId = category;
        e.Category = category is int id && BuiltInCategoryNames.Lookup.TryGetValue(id, out var name) ? name : null;
        if (!family) SetCategoryValue(e, category);
    }

    /// <summary>
    /// Sets ELEM_CATEGORY_PARAM and _MT of a family. Unlike those of its symbols they hold the category of its header in
    /// Revit, -1 (empty) for a header that states none, not the category the family stores. A decoded header gives both,
    /// added where missing; <paramref name="header"/> null, a header that was not read, keeps the values decoded from the
    /// family itself and adds both, empty, only where <paramref name="addEmpty"/>.
    /// </summary>
    private static void SetFamilyCategoryParams(Element e, int? header, bool addEmpty)
    {
        foreach (var (id, name) in new[] { (-1140362, "ELEM_CATEGORY_PARAM"), (-1140363, "ELEM_CATEGORY_PARAM_MT") })
        {
            var p = e.ParameterByIdForEdit(id);
            if (p == null)
            {
                if (header == null && !addEmpty) continue;
                e.Parameters.Add(p = BipHelpers.MakeBipParam(id, name, StorageType.ElementId, header ?? -1));
            }
            else if (header is int stated) { p.Value = stated; p.StorageType = StorageType.ElementId; }
            // an element id of -1 is no value
            if (p.Value is -1) p.HasNoRevitValue = true;
        }
    }

    /// <summary>Sets ELEM_CATEGORY_PARAM and _MT, where an element has them; without a category they report -1.</summary>
    private static void SetCategoryValue(Element e, int? category)
    {
        foreach (var p in e.Parameters)
            if (p.Id is -1140362 or -1140363) { p.Value = category ?? -1; p.HasNoRevitValue = category == null; }
        // the category a guess gave kept the pass that marks elements without one from doing so
        if (category != null || !e.ReadByOwnSchema) return;
        foreach (var (id, name) in new[] { (-1140362, "ELEM_CATEGORY_PARAM"), (-1140363, "ELEM_CATEGORY_PARAM_MT") })
            if (e.ParameterById(id) == null) e.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.ElementId, -1, hasNoRevitValue: true));
    }

    /// <summary>
    /// A material is a material because the file stores it as one (its class, or its appearance block). Styles and others
    /// refer to their materials without being one, so the Materials category such a reference or type link gave them is taken
    /// back: the file states none for them, or another one in their header. Families have their stored category by now.
    /// </summary>
    private static void WithdrawMaterialGuesses(List<Element> guesses, IReadOnlyDictionary<int, Element> byId, ParsingState? state)
    {
        // Without the stored classes there is no telling a material from an element that refers to one.
        if (state == null || state.ElemClassIdx.Count == 0) return;
        const int materials = (int)BuiltIns.BuiltInCategory.OST_Materials;
        foreach (var e in guesses)
        {
            if (e.CategoryId != materials || IsStoredMaterial(e, state)) continue;
            // the header of a file read by its own schema states the category of the element itself, where it has one
            ReplaceCategory(e, !state.ReadsOwnLayout ? null
                : e.NativeHeaderCategoryId is int stated && stated != -1 ? stated : HeaderCategoryOfType(e, byId, state));
        }
    }

    private static bool IsStoredMaterial(Element e, ParsingState state) =>
        state.MaterialAppearances.ContainsKey((uint)e.Id)
        || CategoryOfClass(e.Id, e.NativeHeaderCategoryId, state) == (int)BuiltIns.BuiltInCategory.OST_Materials;

    /// <summary>An instance's category equals its type's category.</summary>
    private static void PropagateInstanceCategoryFromType(RevitFileInfo info, IReadOnlyDictionary<int, Element> byId,
        List<Element> materialGuesses, HashSet<int> fromFamily, ParsingState? state, Action<Element>? archiveParameters)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            int added = 0;
            foreach (var e in info.Elements)
            {
                if (e.CategoryId is int ec && ec != -1) continue; // already categorized
                if (e.TypeId <= 0 || !byId.TryGetValue(e.TypeId, out var type)
                    || type.CategoryId is not int category || category == -1) continue;
                e.CategoryId = category;
                e.Category = type.Category;
                if (!e.IsFamilyDefinition)
                {
                    SetCategoryParams(e, category);
                    archiveParameters?.Invoke(e);
                }
                // by now a type whose class states its category has that one, not a guess
                if (state != null && CategoryOfClass(type.Id, type.NativeHeaderCategoryId, state) == null)
                    NoteFamilySource(fromFamily, e, type.Id, state);
                if (category == (int)BuiltIns.BuiltInCategory.OST_Materials) materialGuesses.Add(e);
                added++;
            }
            if (added == 0) break;
        }
    }

    /// <summary>Sets ELEM_CATEGORY_PARAM and _MT of an element to its category.</summary>
    private static void SetCategoryParams(Element e, int category)
    {
        var cp = e.ParameterByIdForEdit(-1140362);
        if (cp != null) { cp.Value = category; cp.StorageType = StorageType.ElementId; cp.HasNoRevitValue = false; }
        else e.Parameters.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, category));
        var cpm = e.ParameterByIdForEdit(-1140363);
        if (cpm != null) { cpm.Value = category; cpm.StorageType = StorageType.ElementId; cpm.HasNoRevitValue = false; }
        else e.Parameters.Add(BipHelpers.MakeBipParam(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, category));
    }

    /// <summary>
    /// Analytic geometry engine for Revit-computed quantities on sketch-based hosts (floors
    /// -2000032 / ceilings -2000038 / roofs -2000035).
    /// </summary>
    internal static void ComputeSketchQuantities(RevitFileInfo info, ParsingState? state,
        IReadOnlyDictionary<int, Element> byId)
    {
        foreach (var e in info.Elements)
        {
            if (e.CategoryId is not (-2000032 or -2000038 or -2000035)) continue;
            var sk = SketchLoopsOf(e, state, byId, out bool cutByShaft);
            // The sketch does not have the opening of the shaft; the solid, where it is measured, does. The quantities of any other
            // solid (a sloped top) stay unknown.
            double? cutArea = null;
            if (cutByShaft && (cutArea = ApplyShaftCutQuantities(e)) == null) continue;
            if (sk == null || sk.Count == 0)
            {
                if (state is { StaleCopiesRemoved: true }
                    && e.ReadReferences?.Any(r => r > 0
                        && state.WalkedElementClassRoots.GetValueOrDefault((uint)r) is { BlockCount: 1, ClassId: 4065 }) == true)
                    ApplyUnsketchedFloorArea(e);
                continue;
            }

            if (MeasureSketchLoops(e, sk) is not var (net, outerP)) continue;
            net = cutArea ?? net;

            if (e.ReadParameters.All(p => p.Id != -1012805))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1012805, "HOST_AREA_COMPUTED", StorageType.Double, net));
            if (outerP > 0 && e.ReadParameters.All(p => p.Id != -1001953))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1001953, "HOST_PERIMETER_COMPUTED", StorageType.Double, outerP));

            // Volume = net x type thickness (sum of compound layers of the type).
            if (state != null && e.TypeId > 0
                && state.CompoundLayers.TryGetValue((uint)e.TypeId, out var layers) && layers.Count > 0)
            {
                double thick = layers.Sum(l => l.ThicknessFt);
                if (thick > 0 && e.ReadParameters.All(p => p.Id != -1012806))
                    e.Parameters.Add(BipHelpers.MakeBipParam(-1012806, "HOST_VOLUME_COMPUTED", StorageType.Double, net * thick));
            }
        }
    }

    /// <summary>The loops of a floor, ceiling or roof sketch: its own, else those of the first element it references that has some and
    /// is not the sketch of a shaft. <paramref name="cutByShaft"/> tells whether such a sketch came first.</summary>
    private static List<List<double[]>>? SketchLoopsOf(Element e, ParsingState? state, IReadOnlyDictionary<int, Element> byId,
        out bool cutByShaft)
    {
        cutByShaft = false;
        var sk = e.SketchLoops;
        if (sk == null && e.ReadReferences != null)
            foreach (var r in e.ReadReferences)
            {
                if (!byId.TryGetValue(r, out var re) || re.SketchLoops == null) continue;
                if (IsShaftSketch(r, state, byId)) { cutByShaft = true; continue; }
                sk = re.SketchLoops;
                break;
            }
        return sk;
    }

    /// <summary>Whether the sketch names a shaft opening as its user. A host cut by a shaft references the sketch of the shaft too, and
    /// before its own sketch when the shaft is older.</summary>
    private static bool IsShaftSketch(int sketchId, ParsingState? state, IReadOnlyDictionary<int, Element> byId) =>
        sketchId > 0 && state != null && state.NativeParams.TryGetValue((uint)sketchId, out var sketch)
        && sketch.Fields.TryGetValue(Revit2027ApiValues.SketchUser, out int user)
        && byId.GetValueOrDefault(user)?.RootClassName == "ShaftOpening";

    /// <summary>The area of the outer loop less the holes, and the perimeter of the outer loop, in feet; null when the sketch gives no
    /// plausible area.</summary>
    private static (double Net, double OuterPerimeter)? MeasureSketchLoops(Element e, List<List<double[]>> sk)
    {
        double outerA = 0, sumA = 0, outerP = 0;
        foreach (var loop in sk)
        {
            if (loop.Count < 3) continue;
            double a = 0, perim = 0;
            for (int i = 0; i < loop.Count; i++)
            {
                var p1 = loop[i]; var p2 = loop[(i + 1) % loop.Count];
                if (p1.Length < 2 || p2.Length < 2) continue;
                a += p1[0] * p2[1] - p2[0] * p1[1];
                perim += Math.Sqrt((p2[0] - p1[0]) * (p2[0] - p1[0]) + (p2[1] - p1[1]) * (p2[1] - p1[1]));
            }
            a = Math.Abs(a) / 2; sumA += a;
            if (a > outerA) { outerA = a; outerP = perim; }
        }
        double holes = sumA - outerA;
        double net = outerA - holes;
        if (net <= 0) return null;

        // Plausibility: net must sit within [0.3, 1.05] of the bbox footprint (when known) -
        // rejects wrong/partial sketches (drops half the bad cases at equal ok cost).
        if (GeometryBox(e) is { Length: >= 6 } bb)
        {
            double foot = (bb[3] - bb[0]) * (bb[4] - bb[1]);
            if (foot > 1e-6 && (net < 0.3 * foot || net > 1.05 * foot)) return null;
        }
        return (net, outerP);
    }

    /// <summary>Whether <see cref="ComputeSketchQuantities"/> measures the area of a floor, ceiling or roof from its sketch.</summary>
    internal static bool HasSketchHostArea(Element e, ParsingState state, IReadOnlyDictionary<int, Element> byId) =>
        e.CategoryId is -2000032 or -2000038 or -2000035
        && SketchLoopsOf(e, state, byId, out bool cutByShaft) is { Count: > 0 } sk && !cutByShaft
        && MeasureSketchLoops(e, sk) != null;

    /// <summary>Sets the area and outer perimeter of a host cut by a shaft from its solid. Returns the area, null when the solid is no
    /// measured vertical prism.</summary>
    private static double? ApplyShaftCutQuantities(Element host)
    {
        if (BrepMeasures.MeasuredPlanarPrism(host.Geometry) is not var (prism, _)) return null;

        SetMissingQuantity(-1012805, "HOST_AREA_COMPUTED", prism.ProfileArea);
        SetMissingQuantity(-1001953, "HOST_PERIMETER_COMPUTED", prism.OuterPerimeter);
        return prism.ProfileArea;

        void SetMissingQuantity(int id, string name, double value)
        {
            var existing = host.ParameterByIdForEdit(id);
            if (existing == null) host.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.Double, value));
            else if (existing.HasNoRevitValue || existing.Value == null)
            {
                existing.StorageType = StorageType.Double;
                existing.Value = value;
                existing.HasNoRevitValue = false;
            }
        }
    }

    internal static void ApplyUnsketchedFloorArea(Element floor)
    {
        if (floor is not { CategoryId: -2000032, RootClassName: "Floor", SerializedSystemTypeId: > 0 }
            || floor.CuttingElementIds is { Count: > 0 }
            || floor.CutOutSteps?.Any(step => step.Cutout) == true
            || floor.ReadParameters.Any(p => p.Id == -1012805)
            || BrepMeasures.MeasuredPlanarPrism(floor.Geometry) is not ({ InnerPerimeter: 0 } prism, _)) return;

        floor.Parameters.Add(BipHelpers.MakeBipParam(-1012805, "HOST_AREA_COMPUTED", StorageType.Double, prism.ProfileArea));
    }

    internal static void ApplyCutFloorQuantities(Element floor)
    {
        if (floor.CutOutSteps?.Any(step => step.Cutout) != true
            || BrepMeasures.MeasuredPlanarPrism(floor.Geometry) is not ({ InnerPerimeter: > 0 } prism, var volume)) return;

        // The closed body includes the inserted opening that the host sketch omits.
        if (floor.ReadParameters.All(p => p.Id != -1012805))
            floor.Parameters.Add(BipHelpers.MakeBipParam(-1012805, "HOST_AREA_COMPUTED", StorageType.Double, prism.ProfileArea));
        if (floor.ReadParameters.All(p => p.Id != -1012806))
            floor.Parameters.Add(BipHelpers.MakeBipParam(-1012806, "HOST_VOLUME_COMPUTED", StorageType.Double, volume));
    }

    private static readonly HashSet<int> EditedByUserCats = new()
    {
        -2000171, -2009645, -2000011, -2000170, -2000151, -2000321, -2000014, -2000576,
        -2000023, -2009640, -2001160, -2000262, -2000038, -2000032, -2000530, -2000160,
    };

    private static readonly HashSet<int> EditedByEmptyCats = new()
    {
        -2000051, -2000260, -2000480, -2005011, -2002000, -2000300, -2005013,
        -2000279, -2000263, -2009609, -2005026, -2000450, -2000055, -2000573, -2000510,
        -2000150, -2000938, -2000700,
    };

    /// <summary>
    /// EDITED_BY (worksharing owner) is category-determined in the local-file exports: model
    /// categories the user edited report the LOCAL USERNAME (they were borrowed on edit);
    /// annotation/view categories report empty.
    /// </summary>
    internal static void ApplyEditedByCategoryRules(RevitFileInfo info, ParsingState? state)
    {
        string? user = state?.LocalUsername;
        if (string.IsNullOrEmpty(user)) return;
        foreach (var e in ElementsWithParameterEdits(info.Elements, state?.ArchiveSceneParameters))
        {
            if (e.TryApplyArchivedEditedBy(user)) continue;
            // Key the rule on the EMITTED category param (what the export/comparison sees), not
            // e.CategoryId - late passes assign CategoryId without updating the param, and those
            // are exactly the internal elements.
            int c = -1;
            foreach (var p in e.ReadParameters)
                if (p.Id == -1140362) { if (p.Value is int cv) c = cv; break; }
            if (c == -1) continue;
            string? val = DefaultEditedBy(c, user) ?? (IsViewOwnedWeakDimension(e, c, state!) ? "" : null);
            if (val == null) continue;
            if (e.ReadParameters.All(p => p.Id != -1002067))
                e.Parameters.Add(BipHelpers.MakeBipParam(-1002067, "EDITED_BY", StorageType.String, val));
        }
    }

    private static string? DefaultEditedBy(int category, string user) =>
        EditedByUserCats.Contains(category) ? user : EditedByEmptyCats.Contains(category) ? "" : null;

    /// <summary>A weak dimension drawn in a view is an annotation of that view and reports an empty owner like the other
    /// dimensions. Only a file read by its own schema states OST_WeakDims for it in the header.</summary>
    internal static bool IsViewOwnedWeakDimension(Element e, int category, ParsingState state) =>
        category == -2000261 && state.ReadsOwnLayout && e.RootClassIs("Dimension")
        && state.NativeParams.GetValueOrDefault((uint)e.Id)?.Fields.TryGetValue("m_ownerDBViewId", out int view) == true && view > 0;

    /// <summary>Emit the captured curve line style as BUILDING_CURVE_GSTYLE / _PLUS_INVISIBLE.</summary>
    internal static void ApplyCapturedCurveStyles(RevitFileInfo info, ParsingState? state)
    {
        if (state == null) return;
        foreach (var e in ElementsWithParameterEdits(info.Elements, state.ArchiveSceneParameters))
        {
            if (e.Id <= 0) continue;
            uint eid = (uint)e.Id;
            int sty = 0;
            if (state.DetailCurveStyles.TryGetValue(eid, out int d) && d > 0) sty = d;
            else if (state.CurveGeometry.TryGetValue(eid, out var g) && g.GStyle > 0) sty = g.GStyle;
            if (state.CurveGeometry.TryGetValue(eid, out var cgl) && cgl.Length > 1e-9)
                AddGeometryDefault(e, state.ArchiveSceneParameters, -1004005, "CURVE_ELEM_LENGTH", StorageType.Double, cgl.Length);
            if (sty <= 0) continue;
            // The record of a curve can list the parameter with a -1 that is no id; the curve itself stores the style.
            if (state.ReadsOwnLayout && e.ReadParameters.Any(p => p is { Id: -1006210, Value: -1, FromNativeFields: false, StorageType: StorageType.Integer }))
                SetParam(e, -1006210, "BUILDING_CURVE_GSTYLE", StorageType.ElementId, sty);
            AddGeometryDefault(e, state.ArchiveSceneParameters, -1006210, "BUILDING_CURVE_GSTYLE", StorageType.ElementId, sty);
            AddGeometryDefault(e, state.ArchiveSceneParameters, -1006211, "BUILDING_CURVE_GSTYLE_PLUS_INVISIBLE", StorageType.ElementId, sty);
        }
    }

    /// <summary>Added only when missing, so decoded values always win.</summary>
    private static void AddCategoryConstantParams(RevitFileInfo info, ParsingState? state)
    {
        // Analytical model categories (surfaces/sticks), excluding nodes (-2009645) which don't
        // carry the param in the export.
        var analyticalCats = new HashSet<int> { -2009640, -2009641, -2009642, -2009643, -2009644, -2009646, -2009649 };
        void AddIfMissing(Element e, int id, string name, int val)
        {
            AddGeometryDefault(e, state?.ArchiveSceneParameters, id, name, StorageType.Integer, val);
            // RELATED_TO_MASS stays the placeholder it is added as: no record stores it, and a value would be written to IFC.
            if (state?.ReadsOwnLayout == true && id != -1001713) FillPlaceholder(e, id, StorageType.Integer, val);
        }
        foreach (var e in ElementsWithParameterEdits(info.Elements, state?.ArchiveSceneParameters))
        {
            bool curveOwner = state != null && e.Id > 0
                && (state.CurveBlockOwners.Contains((uint)e.Id) || state.CurveGeometry.ContainsKey((uint)e.Id));
            if (e.CategoryId is not int c)
            {
                if (curveOwner)
                {
                    // Uncategorized curve-block owner -> detail line.
                    AddIfMissing(e, -1004011, "CURVE_IS_DETAIL", 1);
                    // Sketch-constraint constants. Only MODEL lines carry them in the export;
                    // detail lines don't, so the extra params on true detail lines are simply not
                    // compared.
                    AddIfMissing(e, -1006009, "CURVE_LEVEL", -1);
                    AddIfMissing(e, -1006006, "DEFINES_CONSTANT_HEIGHT", 0);
                    AddIfMissing(e, -1006007, "CURVE_IS_SLOPE_DEFINING", 0);
                    AddIfMissing(e, -1152343, "ANALYTICAL_MODEL_MANUALLY_ADJUSTED", 0);
                    AddIfMissing(e, -1009523, "ANALYTICAL_MODEL_SKETCH_PROJECTION", -6);
                    AddIfMissing(e, -1009522, "ANALYTICAL_MODEL_SKETCH_ALIGNMENT_METHOD", 0);
                    if (e.ReadParameters.All(p => p.Id != -1006008))
                        e.Parameters.Add(BipHelpers.MakeBipParam(-1006008, "CURVE_HEIGHT_OFFSET", StorageType.Double, 0.0));
                    if (e.ReadParameters.All(p => p.Id != -1006015))
                        e.Parameters.Add(BipHelpers.MakeBipParam(-1006015, "CURVE_PARAM_STEEL_CANTILEVER", StorageType.Double, 0.0));
                    if (e.ReadParameters.All(p => p.Id != -1006014))
                        e.Parameters.Add(BipHelpers.MakeBipParam(-1006014, "CURVE_PARAM_CONCRETE_CANTILEVER", StorageType.Double, 0.0));
                    if (e.ReadParameters.All(p => p.Id != -1006016))
                        e.Parameters.Add(BipHelpers.MakeBipParam(-1006016, "ROOF_SLOPE", StorageType.Double, 1.0 / 12.0));
                }
                continue;
            }
            if (c == -2000051)
                AddIfMissing(e, -1004011, "CURVE_IS_DETAIL", 1);
            else if (c == -2000045)
                AddIfMissing(e, -1004011, "CURVE_IS_DETAIL", 0);
            else if (analyticalCats.Contains(c))
                AddIfMissing(e, -1013451, "ANALYTICAL_GEOMETRY_IS_VALID", 1);
            else if (c == -2000263)
            {
                AddIfMissing(e, -1006469, "SPOT_ELEV_DISPLAY_ELEVATIONS", 0);
                AddIfMissing(e, -1006441, "SPOT_ELEV_RELATIVE_BASE", -1);
                void AddStr(int id, string name)
                {
                    if (e.ReadParameters.All(p => p.Id != id))
                        e.Parameters.Add(BipHelpers.MakeBipParam(id, name, StorageType.String, "", hasNoRevitValue: true));
                }
                AddStr(-1006479, "SPOT_ELEV_SINGLE_OR_UPPER_SUFFIX");
                AddStr(-1006478, "SPOT_ELEV_SINGLE_OR_UPPER_PREFIX");
                AddStr(-1006481, "SPOT_ELEV_LOWER_SUFFIX");
                AddStr(-1006480, "SPOT_ELEV_LOWER_PREFIX");
            }
            else if (c == -2000261 && e.NativeRootClassName != null && !e.RootClassIs("Dimension"))
            {
                // A record of another class (a style, a family, a font) that took this category from a reference has no dimension style:
                // element 1412 is not in the file, and no field of the record names it.
            }
            else if (c == -2000261)
            {
                // Also DIM_LEADER=1, ref-count=2.
                if (!e.TypeFromNativePointer)
                {
                    foreach (var p in CollectionsMarshal.AsSpan(e.Parameters))
                        if (p.Id is -1002050 or -1002000 or -1002051 or -1002052)
                        { p.Value = 1412; p.StorageType = StorageType.ElementId; }
                    foreach (int pid in new[] { -1002050, -1002000, -1002051, -1002052 })
                        if (e.ReadParameters.All(p => p.Id != pid))
                            e.Parameters.Add(BipHelpers.MakeBipParam(pid, "", StorageType.ElementId, 1412));
                    e.TypeId = 1412;
                }
                AddIfMissing(e, -1004515, "DIM_LEADER", 1);
                AddIfMissing(e, -1006520, "DIM_REFERENCE_COUNT", 2);
            }
            else if (c == -2000011)
            {
                AddIfMissing(e, -1001117, "WALL_TOP_IS_ATTACHED", 0);
                AddIfMissing(e, -1001118, "WALL_BOTTOM_IS_ATTACHED", 0);
                AddIfMissing(e, -1001713, "RELATED_TO_MASS", 0);
                AddIfMissing(e, -1019100, "WALL_CROSS_SECTION", 1);
                AddIfMissing(e, -1001007, "WALL_ATTR_ROOM_BOUNDING", 1);
                if (e.ReadParameters.All(p => p.Id != -1012828))
                    e.Parameters.Add(BipHelpers.MakeBipParam(-1012828, "WALL_TOP_EXTENSION_DIST_PARAM", StorageType.Double, 0.0));
                if (e.ReadParameters.All(p => p.Id != -1012829))
                    e.Parameters.Add(BipHelpers.MakeBipParam(-1012829, "WALL_BOTTOM_EXTENSION_DIST_PARAM", StorageType.Double, 0.0));
            }
            else if (c == -2000032 || c == -2000035)
                AddIfMissing(e, -1001713, "RELATED_TO_MASS", 0);
            else if (curveOwner)
                AddIfMissing(e, -1004011, "CURVE_IS_DETAIL", 1);
        }
    }

    /// <summary>
    /// NODE_CONNECTION_STATUS for analytical nodes (Hub 0x0884 / ReferencePoint 0x0D4E pairs,
    /// OST_AnalyticalNodes) is topological: a node whose reference degree exceeds the single-member
    /// baseline is CONNECTED (2).
    /// </summary>
    private static void FixNodeConnectionStatus(RevitFileInfo info, ParsingState? state)
    {
        if (state == null || state.ElemClassIdx.Count == 0) return;
        var incoming = new Dictionary<int, int>();
        foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
            if (e.CategoryId == -2009645 && e.Id > 0
                && state.ElemClassIdx.GetValueOrDefault((uint)e.Id) == 0x0884
                && FindParameterById(e.Parameters, -1001597) == null)
                incoming.TryAdd(e.Id, 0);
        if (incoming.Count != 0)
        {
            foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
            {
                if (e.ReadReferences == null) continue;
                foreach (var r in e.ReadReferences)
                {
                    ref int count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(incoming, r);
                    if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref count)) count++;
                }
            }
        }
        foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
        {
            if (e.CategoryId != -2009645 || e.Id <= 0) continue;
            if (!state.ElemClassIdx.TryGetValue((uint)e.Id, out var cls)) continue;
            if (e.ReadParameters.Any(p => p.Id == -1001597)) continue;
            int outd = e.ReadReferences?.Count ?? 0;
            incoming.TryGetValue(e.Id, out int ind);
            int? status = null;
            if (cls == 0x0884) // Hub
            {
                if (ind >= 4 || outd >= 8) status = 2;
                else if (ind <= 2 && outd >= 1 && outd <= 4) status = 0;
            }
            else if (cls == 0x0D4E) // ReferencePoint
            {
                if (outd >= 14) status = 2;
            }
            if (status is int s)
                e.Parameters.Add(BipHelpers.MakeBipParam(-1001597, "NODE_CONNECTION_STATUS", StorageType.Integer, s));
        }
    }

    /// <summary>
    /// Emit placeholder Elements for ElemTable-known ids that have no decoded block, so they still
    /// exist in the output.
    /// </summary>
    private static void CreateElemTablePlaceholders(RevitFileInfo info, ParsingState? state,
        Dictionary<int, Element> elemById)
    {
        if (state == null) return;
        int? domPhase = null;
        foreach (var eid in state.ElemTable.Keys.Concat(state.ElemWorksets.Keys))
        {
            if (eid == 0 || eid >= 0x0F000000 || elemById.ContainsKey((int)eid)) continue;
            domPhase ??= DominantCreatedPhase(info.Elements);
            // Runs last, after all category/workset passes, so nothing else touches these.
            var el = new Element { Id = (int)eid, TypeId = 0 };
            el.Parameters.Add(BipHelpers.MakeBipParam(-1013201, "DESIGN_OPTION_ID", StorageType.ElementId, -1, hasNoRevitValue: true));
            el.Parameters.Add(BipHelpers.MakeBipParam(-1012101, "PHASE_DEMOLISHED", StorageType.ElementId, -1, hasNoRevitValue: true));
            if (domPhase > 0)
                el.Parameters.Add(BipHelpers.MakeBipParam(-1012100, "PHASE_CREATED", StorageType.ElementId, domPhase.Value));
            elemById.Add(el.Id, el);
            state.ArchiveSceneParameters?.Invoke(el);
            info.Elements.Add(el);
        }
    }

    private static void FixWallBaseConstraint(RevitFileInfo info, Action<Element>? archiveParameters)
    {
        foreach (var e in ElementsWithParameterEdits(info.Elements, archiveParameters))
            FixWallBaseConstraint(e);
    }

    private static void FixWallBaseConstraint(Element e)
    {
        if (e.CategoryId != -2000011) return; // OST_Walls
        if (e.CanSkipArchivedLocalRule(Element.LocalParameterRules.WallBaseConstraint)) return;
        int lvl = 0, baseIndex = -1, index = -1;
        bool validBase = false;
        foreach (var p in e.ReadParameters)
        {
            index++;
            if (p.Id == -1001952 && p.Value is int lv && lv > 0) lvl = lv; // LEVEL_PARAM
            else if (p.Id == -1001107) // WALL_BASE_CONSTRAINT
            {
                baseIndex = index;
                validBase = p.Value is int bv && bv > 0;
            }
        }
        if (lvl <= 0 || validBase) return;
        if (baseIndex < 0)
            e.Parameters.Add(BipHelpers.MakeBipParam(-1001107, "WALL_BASE_CONSTRAINT", StorageType.ElementId, lvl));
        else
        {
            var baseParam = e.Parameters[baseIndex];
            baseParam.Value = lvl;
            baseParam.StorageType = StorageType.ElementId;
        }
    }

    /// <summary>
    /// Reconstruct sketch topology from decoded 0x0346 sketch-line curves: associate each sketch
    /// line with the element that owns its sketch (the one whose References list it appears in),
    /// set the line's <see cref="Element.HostId"/> to that owner.
    /// </summary>
    internal static void BuildSketchTopologyForTests(RevitFileInfo info, ParsingState state) =>
        BuildSketchTopology(info, state);

    private static void BuildSketchTopology(RevitFileInfo info, ParsingState? state,
        IReadOnlyDictionary<int, Element>? byId = null)
    {
        if (state == null || state.SketchCurves.Count == 0) return;

        var sketchLineIds = new HashSet<int>();
        foreach (var k in state.SketchCurves.Keys)
            if (!state.DetailCurveStyles.ContainsKey(k)) // detail/model lines aren't sketch profiles
                sketchLineIds.Add((int)k);

        byId ??= IndexElements(info.Elements, keepLast: true);

        // owner candidate -> the sketch lines it references (a sketch owner lists all its lines;
        // dimensions/constraints reference only the 1-2 lines they measure, so require >=3).
        var ownerLines = new Dictionary<int, HashSet<int>>();
        foreach (var e in CollectionsMarshal.AsSpan(info.Elements))
        {
            if (e.ReadReferences == null || sketchLineIds.Contains(e.Id)) continue;
            HashSet<int>? set = null, dropped = null;
            foreach (var r in e.ReadReferences)
                if (sketchLineIds.Contains(r)) (set ??= new HashSet<int>()).Add(r);
                // The Revit 2022 layout also takes a sketch for a curve, so that a family lists three with a sketch of two lines and is
                // the host of both. The records of Revit 2024 and later do not show such a curve; any sketch of the family counts there.
                else if (state.DroppedSketchCurves.Contains(r)
                    || state.WideSchema?.Release >= 2024 && state.IsSketch((uint)r) && state.ElemClassIdx.GetValueOrDefault((uint)e.Id) == FamilyClass) (dropped ??= new HashSet<int>()).Add(r);
            if (set != null && set.Count + (dropped?.Count ?? 0) >= 3) ownerLines[e.Id] = set;
        }

        // The references of a file read by its own layout are every id found in the record, so an element with an id table
        // names lines of other sketches. A line whose own record names another candidate and not this element belongs to
        // that candidate only. A record whose parent lists were walked names its parents exactly and is left alone.
        if (state.ReadsOwnLayout && state.ScannedReferenceIds.Count > 0)
        {
            // Decide on the unchanged sets, so the order of the candidates does not matter.
            var trimmed = new Dictionary<int, HashSet<int>>();
            foreach (var (owner, lines) in ownerLines)
            {
                // A floor, roof or ceiling lists the lines of its own sketch; only other records hold id tables.
                if (!state.ScannedReferenceIds.Contains((uint)owner)) continue;
                if (byId.TryGetValue(owner, out var candidate) && candidate.CategoryId is -2000032 or -2000035 or -2000038) continue;
                var kept = new HashSet<int>(lines);
                foreach (var ln in lines)
                    if (byId.TryGetValue(ln, out var line) && line.ReadReferences is { Count: > 0 } own && !own.Contains(owner)
                        && own.Any(r => r != owner && ownerLines.ContainsKey(r)))
                        kept.Remove(ln);
                if (kept.Count != lines.Count) trimmed[owner] = kept;
            }
            foreach (var (owner, kept) in trimmed)
                if (kept.Count >= 3) ownerLines[owner] = kept;
                else ownerLines.Remove(owner);
        }

        // A group whose members lie behind an outline (the Revit 2022 walk can stop inside it) lists the lines of the
        // sketches it holds; each line belongs to its sketch.
        if (state.ReadsOwnLayout)
        {
            var linesOfSketches = ownerLines.Where(entry => state.IsSketch((uint)entry.Key)).SelectMany(entry => entry.Value).ToHashSet();
            foreach (var (owner, lines) in ownerLines)
                if (byId.GetValueOrDefault(owner) is { NativeRootClassName: "ElementGroup", ReferencesBehindDoubles: true })
                    lines.ExceptWith(linesOfSketches);
        }

        var lineOwner = new Dictionary<int, int>();
        foreach (var (owner, lines) in ownerLines)
            foreach (var ln in lines)
                if (!lineOwner.TryGetValue(ln, out var cur) || ownerLines[cur].Count < lines.Count)
                    lineOwner[ln] = owner;

        foreach (var (ln, owner) in lineOwner)
            if (byId.TryGetValue(ln, out var le)) le.HostId = owner;

        foreach (var (owner, lines) in ownerLines)
        {
            var ownLines = new List<int>();
            foreach (var ln in lines)
                if (lineOwner.TryGetValue(ln, out var o) && o == owner) ownLines.Add(ln);

            var loops = BuildSketchLoops(ownLines, byId);
            if (loops.Count > 0 && byId.TryGetValue(owner, out var oe))
                oe.SketchLoops = loops;
            foreach (var (lineId, key) in SketchLoopKeys(ownLines, byId))
                byId[lineId].SketchLoopKey = key;
        }

        // A line left without a key there takes it from the smallest candidate containing it, its
        // own sketch, when its loop closes simply in that set.
        var smallestOwner = new Dictionary<int, int>();
        foreach (var (owner, lines) in ownerLines)
            foreach (var ln in lines)
                if (!smallestOwner.TryGetValue(ln, out var cur)
                    || ownerLines[cur].Count > lines.Count
                    || ownerLines[cur].Count == lines.Count && owner < cur)
                    smallestOwner[ln] = owner;
        var linesBySmallestOwner = smallestOwner.GroupBy(entry => entry.Value)
            .ToDictionary(group => group.Key, group => group.Select(entry => entry.Key).ToList());
        foreach (var (owner, ownLines) in linesBySmallestOwner)
        {
            if (ownLines.All(ln => !byId.TryGetValue(ln, out var line) || line.SketchLoopKey != null)) continue;
            foreach (var (lineId, key) in SketchLoopKeys(ownLines, byId))
                byId[lineId].SketchLoopKey ??= key;
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("RVTIO_DBG_SKETCH"), out int dbgEid) && dbgEid != 0)
        {
            byId.TryGetValue(dbgEid, out var de);
            var refs = de?.ReadReferences;
            int inSketch = refs?.Count(r => sketchLineIds.Contains(r)) ?? -1;
            DiagnosticSink.WriteLine($"  [sketch-dbg] {dbgEid}: found={de != null} refs={refs?.Count ?? -1} refsInSketchLines={inSketch} isOwner={ownerLines.ContainsKey(dbgEid)} loops={(de?.SketchLoops?.Count ?? 0)}");
            if (refs != null)
                foreach (var r in refs.Take(12))
                {
                    byId.TryGetValue(r, out var re);
                    int r2 = re?.ReadReferences?.Count(x => sketchLineIds.Contains(x)) ?? -1;
                    DiagnosticSink.WriteLine($"  [sketch-dbg]   ref {r}: cat={re?.CategoryId} ownRefs={re?.ReadReferences?.Count ?? -1} refsInSketchLines={r2} isOwner={ownerLines.ContainsKey(r)}");
                }
        }
    }

    /// <summary>
    /// The smallest line id of each simple closed loop among an owner's sketch lines: a connected
    /// set of lines (by shared endpoints) in which every endpoint is shared by exactly two line
    /// ends. Lines of branching or open sets get no key.
    /// </summary>
    internal static Dictionary<int, int> SketchLoopKeys(IEnumerable<int> lineIds, IReadOnlyDictionary<int, Element> byId)
    {
        static (long, long, long) Key(double[] p) =>
            ((long)Math.Round(p[0] * 1000), (long)Math.Round(p[1] * 1000), (long)Math.Round(p[2] * 1000));

        var ends = new Dictionary<int, ((long, long, long) A, (long, long, long) B)>();
        var lineEnds = new Dictionary<(long, long, long), List<int>>();
        foreach (int id in lineIds.Distinct())
        {
            if (!byId.TryGetValue(id, out var line) || line.Location?.StartPoint is not { Length: >= 3 } a
                || line.Location.EndPoint is not { Length: >= 3 } b)
                continue;
            var ka = Key(a); var kb = Key(b);
            if (ka == kb) continue;
            ends[id] = (ka, kb);
            foreach (var k in new[] { ka, kb })
            {
                if (!lineEnds.TryGetValue(k, out var list)) lineEnds[k] = list = new();
                list.Add(id);
            }
        }

        var keys = new Dictionary<int, int>();
        var seen = new HashSet<int>();
        foreach (int start in ends.Keys)
        {
            if (!seen.Add(start)) continue;
            var component = new List<int>();
            var pending = new Stack<int>();
            pending.Push(start);
            bool simple = true;
            while (pending.Count > 0)
            {
                int id = pending.Pop();
                component.Add(id);
                foreach (var k in new[] { ends[id].A, ends[id].B })
                {
                    var shared = lineEnds[k];
                    if (shared.Count != 2) simple = false;
                    foreach (int other in shared)
                        if (seen.Add(other)) pending.Push(other);
                }
            }
            if (!simple || component.Count < 2) continue;
            int key = component.Min();
            foreach (int id in component) keys[id] = key;
        }
        return keys;
    }

    /// <summary>Order a set of sketch-line curves into closed loops by walking shared endpoints.</summary>
    private static List<List<double[]>> BuildSketchLoops(List<int> lineIds, IReadOnlyDictionary<int, Element> byId)
    {
        static (long, long, long) Key(double[] p) =>
            ((long)Math.Round(p[0] * 1000), (long)Math.Round(p[1] * 1000), (long)Math.Round(p[2] * 1000));

        // vertex -> list of (lineId, this endpoint, other endpoint)
        var adj = new Dictionary<(long, long, long), List<(int id, double[] here, double[] other)>>();
        var segs = new Dictionary<int, (double[] a, double[] b)>();
        foreach (var id in lineIds)
        {
            if (!byId.TryGetValue(id, out var e) || e.Location?.StartPoint == null || e.Location.EndPoint == null) continue;
            var a = e.Location.StartPoint; var b = e.Location.EndPoint;
            segs[id] = (a, b);
            void Add(double[] from, double[] to)
            {
                var k = Key(from);
                if (!adj.TryGetValue(k, out var list)) adj[k] = list = new();
                list.Add((id, from, to));
            }
            Add(a, b); Add(b, a);
        }

        var loops = new List<List<double[]>>();
        var used = new HashSet<int>();
        foreach (var startId in segs.Keys)
        {
            if (used.Contains(startId)) continue;
            var (sa, sb) = segs[startId];
            var pts = new List<double[]> { sa, sb };
            used.Add(startId);
            var startKey = Key(sa);
            var curKey = Key(sb);
            for (int guard = 0; guard < lineIds.Count + 1; guard++)
            {
                if (curKey == startKey) break; // closed
                if (!adj.TryGetValue(curKey, out var cand)) break;
                int nextId = -1; double[]? nextOther = null;
                foreach (var (id, here, other) in cand)
                    if (!used.Contains(id)) { nextId = id; nextOther = other; break; }
                if (nextId < 0) break; // open chain
                used.Add(nextId);
                pts.Add(nextOther!);
                curKey = Key(nextOther!);
            }
            if (pts.Count >= 3) loops.Add(pts);
        }
        return loops;
    }

    /// <summary>Resolve ElementId-valued type-level params from the 0x0725 chain.</summary>
    private static Dictionary<uint, Dictionary<int, int>> CollectFamilyElementIdValues(ParsingState state,
        IReadOnlyDictionary<int, Element> elementsById)
    {
        // Real referencable element = has a meaningful Category. Param-def sentinels have Category
        // == null. Materials have TypeId=523 too, so we filter by Category only. In a file read by its own schema a
        // definition can hold the category its family gave it; it is still no value of another parameter.
        bool IsRealElement(int id) => elementsById.TryGetValue(id, out var element) && !string.IsNullOrEmpty(element.Category)
            && (!state.ReadsOwnLayout || !state.IsParameterElement((uint)id));

        // Combine two sources of {projKey -> elementIdValue}: 1) FamilyParamMaps chain pairs where
        // binKey is itself a real element. 2) FamilySymbolBlockElemIds - direct pair scan of 0x0725
        // block.
        var symToVals = new Dictionary<uint, Dictionary<int, int>>();
        foreach (var (symId, map) in state.FamilyParamMaps)
        {
            foreach (var (binKey, projKey) in map)
            {
                int bk = (int)binKey;
                int pk = (int)projKey;
                if (bk < 200 || pk < 200) continue;
                if (!IsRealElement(bk)) continue;
                if (pk < 100_000) continue;
                if (!symToVals.TryGetValue(symId, out var v))
                    symToVals[symId] = v = new Dictionary<int, int>();
                if (!v.ContainsKey(pk)) v[pk] = bk;
            }
        }
        foreach (var (symId, pairs) in state.FamilySymbolBlockElemIds)
        {
            foreach (var (projKey, elemValue) in pairs)
            {
                if (!IsRealElement(elemValue)) continue;
                if (!symToVals.TryGetValue(symId, out var v))
                    symToVals[symId] = v = new Dictionary<int, int>();
                v[projKey] = elemValue; // pair-scan results take priority
            }
        }
        return symToVals;
    }

    // The family symbol scans pair bytes by position. An integer in the element's own parameter list, in a file read by
    // its own schema, is what the file states, so no scan replaces it, whatever its value is.
    internal static bool StoredIntegerStands(int elementId, Parameter parameter, ParsingState state)
    {
        return state.ReadsOwnLayout && parameter.StorageType == StorageType.Integer
            && state.NativeParams.TryGetValue((uint)elementId, out var native) && StoresNamedParameter(native, parameter.Id);
    }

    private static bool StoresNamedParameter(TfBlockDeserializer.NativeParams native, int parameterId)
    {
        foreach (var named in native.NamedParams)
            if (named.ParamId == parameterId) return true;
        return false;
    }

    /// <summary>The list holds the parameter with the number or the element it has here, so the value is not another symbol's. An entry has a
    /// slot for each kind of value and leaves zero in those the parameter does not use. So the kind of the parameter says which slot counts,
    /// and where it is unknown a zero is only stored if no slot has a number.</summary>
    private static bool StoresNumberOf(ParsingState state, TfBlockDeserializer.NativeParams native, Parameter parameter)
    {
        foreach (var named in native.NamedParams)
        {
            if (named.ParamId != parameter.Id) continue;
            if (parameter.StorageType == StorageType.ElementId)
            {
                if (parameter.Value is int id && id == named.ElemId) return true;
                continue;
            }
            if (parameter.Value is not (double or int)) continue;
            double number = Convert.ToDouble(parameter.Value, System.Globalization.CultureInfo.InvariantCulture);
            bool real = Math.Abs(number - named.Value) <= OwnSchemaZero, whole = Math.Abs(number - named.Int) <= OwnSchemaZero;
            if (FamilyParamStorageFromSpec(state, parameter.Id) switch
                {
                    StorageType.Double => real,
                    StorageType.Integer => whole,
                    _ => Math.Abs(number) <= OwnSchemaZero ? real && whole : real || whole,
                }) return true;
        }
        return false;
    }

    private static Parameter? FindParameterById(List<Parameter> parameters, int id)
    {
        foreach (var parameter in CollectionsMarshal.AsSpan(parameters))
            if (parameter.Id == id) return parameter;
        return null;
    }

    // Each rule edits only the current element. Other elements supply only their identity,
    // category, name and references, which none of these rules changes. With scratch storage
    // keep the editable list through all four rules, then archive it before the next element.
    internal static void ApplyFamilyParameterRules(RevitFileInfo info, ParsingState? state,
        Dictionary<int, Element> elementsById, bool enrichTypeLevels = false)
    {
        var definitions = new Dictionary<uint, Parameter.DefinitionData>();
        var archive = state?.ArchiveSceneParameters;
        if (enrichTypeLevels && archive == null) EnrichTypeLevelBips(info, state, elementsById);
        List<Action<Element>>? edits = archive == null ? null : new(4);
        PropagateChainPlaceholders(info, state, definitions, edits);
        PropagateTypeElementIdParams(info, state, elementsById, edits);
        PropagateFamilySymbolParameters(info, state, definitions, elementsById, edits, keepStored: state?.SceneOnly == true);
        FillInstanceValuesOfOwnSymbols(info, state, edits);
        CoerceParamStorageByForge(info, state, edits);
        if (edits == null) return;
        if (enrichTypeLevels)
        {
            EnrichTypeLevelBips(info, state, elementsById, edits);
            return;
        }

        foreach (var element in ElementsWithParameterEdits(info.Elements, archive))
            foreach (var edit in edits) edit(element);
    }

    /// <summary>
    /// Final pass: coerce a parameter's StorageType/Value based on its ForgeId spec when the
    /// current storage type clearly disagrees.
    /// </summary>
    internal static void CoerceParamStorageByForge(RevitFileInfo rvtInfo, ParsingState? state,
        List<Action<Element>>? edits = null)
    {
        var byForgeId = new Dictionary<string, (bool Text, bool Boolean, bool Numeric)>(StringComparer.Ordinal);
        var rules = Element.LocalParameterRules.ForgePlaceholder;
        if (state?.ForgeParamDefs.Count > 0) rules |= Element.LocalParameterRules.MissingForgeId;
        var archive = edits == null ? state?.ArchiveSceneParameters : null;
        if (edits != null) edits.Add(Apply);
        else foreach (var e in rvtInfo.Elements) Apply(e);

        void Apply(Element e)
        {
            if (e.CanSkipArchivedLocalRule(rules)) return;
            int index = -1;
            foreach (var original in e.ReadParameters)
            {
                index++;
                var p = original;
                if (string.IsNullOrEmpty(original.ForgeId) && original.Id > 0 && state != null
                    && state.ForgeParamDefs.TryGetValue((uint)original.Id, out var def))
                {
                    p = e.Parameters[index];
                    p.ForgeId = def.ForgeId;
                    if (string.IsNullOrEmpty(p.DefinitionName) && !string.IsNullOrEmpty(def.DisplayName))
                    {
                        p.Definition ??= new Definition { Id = p.Id };
                        p.Definition.Name = def.DisplayName;
                    }
                }
                var fid = p.ForgeId;
                if (string.IsNullOrEmpty(fid)) continue;
                if (!IsForgePlaceholder(p.Value)) continue;
                if (!byForgeId.TryGetValue(fid, out var spec))
                    byForgeId[fid] = spec = (fid.Contains("spec.string") || fid.Contains("string:url"),
                        fid.Contains("spec.bool") || fid.Contains("spec:bool"),
                        fid.Contains("spec.aec:") || fid.Contains("spec.number") || fid.Contains("spec:length")
                            || fid.Contains("spec:area") || fid.Contains("spec:volume") || fid.Contains("spec.int"));

                bool wasNoRevitValue = p.HasNoRevitValue
                    || p.Value == null
                    || (p.Value is string ps && ps == "-1")
                    || (p.Value is int piv && piv == -1);
                if (spec.Text && p.StorageType != StorageType.String)
                {
                    p = e.Parameters[index];
                    p.StorageType = StorageType.String;
                    p.Value = "";
                    if (wasNoRevitValue) p.HasNoRevitValue = true;
                }
                else if (spec.Boolean && p.StorageType != StorageType.Integer)
                {
                    p = e.Parameters[index];
                    p.StorageType = StorageType.Integer;
                    p.Value = Parameter.BoxParsedValue(0);
                    if (wasNoRevitValue) p.HasNoRevitValue = true;
                }
                else if (spec.Numeric && p.StorageType == StorageType.String)
                {
                    p = e.Parameters[index];
                    p.StorageType = StorageType.Double;
                    p.Value = Parameter.BoxParsedValue(0.0);
                    if (wasNoRevitValue) p.HasNoRevitValue = true;
                }
            }
            archive?.Invoke(e);
        }
    }

    internal static bool IsForgePlaceholder(object? value) =>
        value is null or "" or "-1" or 0 or -1 or 0.0;

    private static double? StoredSymbolNumber(ParsingState state, int symbolId, int parameterId)
    {
        if (state.ElemClassIdx.GetValueOrDefault((uint)symbolId) != 1829
            || !state.NativeParams.TryGetValue((uint)symbolId, out var symbol)) return null;
        double? number = null;
        foreach (var named in symbol.NamedParams)
            if (named.ParamId == parameterId && double.IsFinite(named.Value) && Math.Abs(named.Value) < 1e29) number = named.Value;
        return number;
    }

    private static Parameter.DefinitionData FamilyDefinition(uint id, ParsingState state,
        Dictionary<uint, Parameter.DefinitionData> definitions)
    {
        if (definitions.TryGetValue(id, out var definition)) return definition;
        definition = DefinitionOf(id, state);
        definitions.Add(id, definition);
        return definition;
    }

    /// <summary>
    /// The numbers a family symbol stores for its family parameters, read from the stored parameter list of the symbol. The Revit 2022
    /// layout keeps them in a raw block that is scanned; a file with its own schema has no such block, so the same table is built from the
    /// symbol's NamedParam items, which is what that block holds.
    /// </summary>
    internal static Dictionary<uint, Dictionary<uint, double>> StoredSymbolDoubles(ParsingState state)
    {
        var bySymbol = new Dictionary<uint, Dictionary<uint, double>>();
        foreach (var (id, np) in state.NativeParams)
        {
            if (state.ElemClassIdx.GetValueOrDefault(id) != 1829 || np.NamedParams.Count == 0 && np.InlineNamedParams.Count == 0) continue;
            Dictionary<uint, double>? values = null;
            foreach (var named in np.NamedParams)
            {
                if (named.ParamId <= 0 || !double.IsFinite(named.Value) || Math.Abs(named.Value) >= 1e29
                    || FamilyParamStorageFromSpec(state, named.ParamId) != StorageType.Double) continue;
                (values ??= [])[(uint)named.ParamId] = named.Value;
            }
            // The numbers of the nested components' parameters the symbol block holds too: the first one stored for a parameter stands, as
            // the scan of the Revit 2022 block takes it.
            foreach (var inline in np.InlineNamedParams)
            {
                if (inline.ParamId <= 0 || !double.IsFinite(inline.Value) || Math.Abs(inline.Value) >= 1e29
                    || FamilyParamStorageFromSpec(state, inline.ParamId) != StorageType.Double) continue;
                (values ??= []).TryAdd((uint)inline.ParamId, inline.Value);
            }
            if (values != null) bySymbol[id] = values;
        }
        return bySymbol;
    }

    /// <summary>Below this a stored family number counts as the zero of an unset slot (feet; the residue of a computed zero).</summary>
    private const double OwnSchemaZero = 1e-9;

    // Family rules change values and append parameters, but never remove or reorder them.
    // Remember the first slot of each ID across lookups, including newly appended slots.
    internal sealed class FamilyParameterIndex
    {
        private readonly Dictionary<int, int> first = new();
        private int scanned;

        internal void Clear()
        {
            first.Clear();
            scanned = 0;
        }

        internal int Find(Element element, int id)
        {
            if (first.TryGetValue(id, out int index)) return index;
            if (element.ReadParameters is List<Parameter> parameters)
            {
                while (scanned < parameters.Count)
                {
                    int slot = scanned++;
                    int current = parameters[slot].Id;
                    first.TryAdd(current, slot);
                    if (current == id) return slot;
                }
            }
            else if (scanned == 0)
            {
                // Enumerating the archive takes its read lock once for the entire list.
                foreach (var parameter in element.ReadParameters)
                    first.TryAdd(parameter.Id, scanned++);
                return first.GetValueOrDefault(id, -1);
            }
            return -1;
        }
    }

    [Flags]
    private enum FamilySymbolValues : byte
    {
        None = 0,
        Doubles = 1,
        Strings = 2,
        Integers = 4,
        ElementIds = 8,
    }

    internal static void PropagateFamilySymbolParameters(RevitFileInfo rvtInfo, ParsingState? state,
        Dictionary<uint, Parameter.DefinitionData> definitions, IReadOnlyDictionary<int, Element> elementsById,
        List<Action<Element>>? edits = null, bool keepStored = false)
    {
        if (state == null) return;
        if (state.ReadsOwnLayout) state.FamilySymbolBlockDoubles = StoredSymbolDoubles(state);
        var elementIds = CollectFamilyElementIdValues(state, elementsById);
        if (state.FamilySymbolBlockDoubles.Count == 0 && state.FamilySymbolBlockStrings.Count == 0
            && state.FamilySymbolBlockInts.Count == 0 && elementIds.Count == 0) return;
        // The sources are fixed throughout the pass. Check all four with one lookup
        // per reference, including when the reference supplies no family values.
        var available = new Dictionary<uint, FamilySymbolValues>();
        Mark(state.FamilySymbolBlockDoubles.Keys, FamilySymbolValues.Doubles);
        Mark(state.FamilySymbolBlockStrings.Keys, FamilySymbolValues.Strings);
        Mark(state.FamilySymbolBlockInts.Keys, FamilySymbolValues.Integers);
        Mark(elementIds.Keys, FamilySymbolValues.ElementIds);

        void Mark(IEnumerable<uint> symbols, FamilySymbolValues values)
        {
            foreach (uint id in symbols) available[id] = available.GetValueOrDefault(id) | values;
        }

        var doubleSymbols = new List<uint>();
        var stringSymbols = new List<uint>();
        var integerSymbols = new List<uint>();
        var elementIdSymbols = new List<uint>();
        var valuesBySymbol = new Dictionary<uint, (uint Id, object Value)[]>();
        var slots = new FamilyParameterIndex();
        if (edits != null) edits.Add(Apply);
        else foreach (var e in ElementsWithParameterEdits(rvtInfo.Elements, state.ArchiveSceneParameters)) Apply(e);

        uint CollectFamilySymbolCandidates(Element e)
        {
            doubleSymbols.Clear();
            stringSymbols.Clear();
            integerSymbols.Clear();
            elementIdSymbols.Clear();

            uint type = e.TypeId > 0 ? (uint)e.TypeId : 0;
            var typeValues = type == 0 ? FamilySymbolValues.None : available.GetValueOrDefault(type);
            if ((typeValues & FamilySymbolValues.Strings) != 0) stringSymbols.Add(type);
            if ((typeValues & FamilySymbolValues.Integers) != 0) integerSymbols.Add(type);
            // The instance names its own symbol (InstInfoBase.m_symbolId). Its other references are
            // joined, hosted or nested elements, whose symbols hold values of those elements.
            if (e.InstanceSymbolId is int own && own > 0 && (uint)own != type
                && available.TryGetValue((uint)own, out var kinds))
            {
                if ((kinds & FamilySymbolValues.Doubles) != 0) doubleSymbols.Add((uint)own);
                if ((kinds & FamilySymbolValues.Strings) != 0) stringSymbols.Add((uint)own);
                if ((kinds & FamilySymbolValues.Integers) != 0) integerSymbols.Add((uint)own);
                if ((kinds & FamilySymbolValues.ElementIds) != 0) elementIdSymbols.Add((uint)own);
            }
            // Doubles and element ids fill placeholders, so instance values go first.
            if ((typeValues & FamilySymbolValues.Doubles) != 0) doubleSymbols.Add(type);
            if ((typeValues & FamilySymbolValues.ElementIds) != 0) elementIdSymbols.Add(type);
            return type;
        }

        void Apply(Element e)
        {
            uint typeCandidate = CollectFamilySymbolCandidates(e);
            slots.Clear();
            // Where a symbol stores a number itself, a zero as well, that is its value and not the one of its type. Its
            // list may hold the number of a nested component, which no other reader gives it.
            var ownDoubles = state.ReadsOwnLayout ? state.FamilySymbolBlockDoubles.GetValueOrDefault((uint)e.Id) : null;
            // They need no other symbol that lists the same parameter. A zero is only kept from being filled in below.
            foreach (var (projKey, own) in ownDoubles ?? [])
                if (Math.Abs(own) >= OwnSchemaZero) FillDouble(projKey, own);
            foreach (var symId in doubleSymbols)
            {
                if (!valuesBySymbol.TryGetValue(symId, out var values))
                {
                    // Skip 0.0 entries - they carry no info and would crush genuine Integer/String
                    // values from other extractors.
                    values = state.FamilySymbolBlockDoubles[symId].Where(pair => pair.Value != 0.0)
                        .Select(pair => (pair.Key, (object)pair.Value)).ToArray();
                    valuesBySymbol.Add(symId, values);
                }
                foreach (var (projKey, symbolValue) in values)
                    FillDouble(projKey, ownDoubles?.TryGetValue(projKey, out double own) == true ? own : symbolValue);
            }

            foreach (var symId in stringSymbols)
                ApplyTypeStrings(e, slots, state.FamilySymbolBlockStrings[symId], state, symId != typeCandidate);

            foreach (var symId in integerSymbols)
            {
                bool isInstanceSpecific = symId != typeCandidate;
                foreach (var (projKey, value) in state.FamilySymbolBlockInts[symId])
                {
                    if (value == 0 && !isInstanceSpecific) continue; // type defaults of 0 are noise
                    int index = slots.Find(e, projKey);
                    if (index < 0) continue; // Only fill existing parameters.
                    var p = e.ReadParameters[index];
                    if (state.ReadsOwnLayout && p.FromNativeFields) continue; // the stored value of the file's own schema stands
                    if (StoredIntegerStands(e.Id, p, state)) continue;
                    if (p.StorageType != StorageType.Integer && p.StorageType != StorageType.None) continue;
                    if (p.HasRevitValue && p.Value is 0 or 0.0) continue; // a stored value wins over a symbol's
                    bool isPlaceholder = p.Value == null
                        || (p.Value is int iv && (iv == 0 || iv == -1));
                    if (!isPlaceholder && !isInstanceSpecific) continue;
                    p = e.Parameters[index];
                    p.Value = value;
                    if (p.StorageType == StorageType.None) p.StorageType = StorageType.Integer;
                }
            }

            foreach (var symId in elementIdSymbols)
            {
                foreach (var (projKey, elemValue) in elementIds[symId])
                {
                    int index = slots.Find(e, projKey);
                    if (index < 0) continue;
                    var existing = e.ReadParameters[index];
                    if (keepStored && existing.FromNativeFields) continue;
                    if (StoredIntegerStands(e.Id, existing, state)) continue;
                    if (existing.Value == null || existing.Value is int iv && (iv == 0 || iv == -1)
                        || existing.Value is string s && (string.IsNullOrEmpty(s) || s == "-1"))
                    {
                        var parameter = e.Parameters[index];
                        parameter.Value = elemValue;
                        parameter.StorageType = StorageType.ElementId;
                    }
                }
            }

            void FillDouble(uint projKey, object value)
            {
                int pid = (int)projKey;
                int index = slots.Find(e, pid);
                if (index < 0)
                {
                    var definition = FamilyDefinition(projKey, state, definitions);
                    e.Parameters.Add(new Parameter(definition)
                    {
                        Id = pid,
                        StorageType = StorageType.Double,
                        Value = value,
                    });
                }
                else if (e.ReadParameters[index] is var p && (!state.ReadsOwnLayout || !p.FromNativeFields
                    || p.Value is double { } storedZero && Math.Abs(storedZero) < OwnSchemaZero))
                {
                    // Only fill in true placeholders. Never crush real string/double values. A 0.0 of a native field is the placeholder
                    // too: the symbol block of the type holds the value the field of a class-wide row stands in for. A file
                    // with its own schema keeps the rounding residue of a computed zero (1e-13), which is no value either.
                    bool isPlaceholder = p.Value == null
                        || (p.Value is double d0 && (d0 == 0.0 || state.ReadsOwnLayout && Math.Abs(d0) < OwnSchemaZero))
                        || (p.Value is int i0 && (i0 == 0 || i0 == -1))
                        || (p.Value is string s0 && (string.IsNullOrEmpty(s0) || s0 == "-1"));
                    // A zero in the element's own parameter list is its value, not a placeholder.
                    if (isPlaceholder && p.HasRevitValue && state.NativeParams.TryGetValue((uint)e.Id, out var native)
                        && StoresNamedParameter(native, pid)) return;
                    if (isPlaceholder && p.StorageType != StorageType.String)
                    {
                        p = e.Parameters[index];
                        p.Value = value;
                        p.StorageType = StorageType.Double;
                    }
                }
            }
        }
    }

    /// <summary>
    /// In a file read by its own schema, the instance values of built-in parameters that the symbol made for the instance stores
    /// (NamedParam.m_isInstance), put where the instance has none. The scan of the Revit 2022 block finds only their integers.
    /// </summary>
    internal static void FillInstanceValuesOfOwnSymbols(RevitFileInfo info, ParsingState? state, List<Action<Element>>? edits = null)
    {
        if (state?.ReadsOwnLayout != true) return;
        var slots = new FamilyParameterIndex();
        if (edits != null) edits.Add(Apply);
        else foreach (var e in ElementsWithParameterEdits(info.Elements, state.ArchiveSceneParameters)) Apply(e);

        void Apply(Element e)
        {
            // Another family's symbol the instance refers to is no source, so the stored link to its own one is required.
            if (e.ReadReferences == null || !state.NativeParams.TryGetValue((uint)e.Id, out var own)
                || !own.Fields.TryGetValue("2237:m_symbolId", out int id) || id <= 0 || id == e.TypeId || !e.ReadReferences.Contains(id)
                || state.ElemClassIdx.GetValueOrDefault((uint)id) != 1829 || !state.NativeParams.TryGetValue((uint)id, out var symbol)) return;
            slots.Clear();
            foreach (var named in symbol.NamedParams)
            {
                if (!named.Instance || named.ParamId >= 0 || named.ElemId > 0 || !string.IsNullOrEmpty(named.Str)
                    || !double.IsFinite(named.Value) || Math.Abs(named.Value) >= 1e29) continue;
                int index = slots.Find(e, named.ParamId);
                if (index < 0 || e.ReadParameters[index] is not { StorageType: StorageType.Integer, FromNativeFields: false, Value: null or -1 }
                    || own.NamedParams.Any(p => p.ParamId == named.ParamId && p.Int == -1)) continue; // the instance states the -1
                var parameter = e.Parameters[index];
                (parameter.StorageType, parameter.Value) = named.Value == 0
                    ? (StorageType.Integer, (object)named.Int) : (StorageType.Double, named.Value);
            }
        }
    }

    internal static void ApplyTypeStrings(Element e, FamilyParameterIndex slots, Dictionary<int, string> typeStrings,
        ParsingState state, bool isInstanceSpecific)
    {
        foreach (var (projKey, value) in typeStrings)
        {
            // The scan reads the spec identifier a parameter definition stores next to its key as a string value; under a negative number
            // that is no built-in parameter it can only be that (the id of an element that is no parameter is refused below).
            if (state.ReadsOwnLayout && projKey < 0 && !Lookup.BipNames.Lookup.ContainsKey(projKey)) continue;
            int index = slots.Find(e, projKey);
            // The same identifier next to a positive key is the spec of the definition, never the value of a number or of an
            // element it has not got.
            if (state.ReadsOwnLayout && projKey > 0 && value.StartsWith("autodesk.spec", StringComparison.Ordinal)
                && (index < 0 ? null : e.ReadParameters[index])?.StorageType != StorageType.String) continue;
            if (index < 0)
            {
                if (projKey > 0)
                {
                    if (!IsStoredParameterKey((uint)projKey, state)) continue;
                    var parameter = CreateUserParameter((uint)projKey, state);
                    parameter.StorageType = StorageType.String;
                    parameter.Value = value;
                    e.Parameters.Add(parameter);
                }
                else
                {
                    string? name = projKey < 0 ? Lookup.BipNames.Lookup.GetValueOrDefault(projKey) : null;
                    var parameter = BipHelpers.MakeBipParam(projKey, name, StorageType.String, value);
                    parameter.IsReadOnly = projKey < 0 && BipHelpers.IsBipReadOnly(name);
                    e.Parameters.Add(parameter);
                }
            }
            else if (e.ReadParameters[index] is var p && (!state.ReadsOwnLayout || !p.FromNativeFields))
            {
                // Override placeholder "" / -1 / null. Shadow (instance-specific) values also
                // override non-placeholder type defaults.
                bool isPlaceholder = p.Value == null;
                if (p.Value is string s) isPlaceholder = string.IsNullOrEmpty(s) || s == "-1";
                if (p.Value is int iv) isPlaceholder = iv == -1;
                if (isPlaceholder || isInstanceSpecific)
                {
                    p = e.Parameters[index];
                    p.Value = value;
                    p.StorageType = StorageType.String;
                }
            }
        }
    }

    /// <summary>
    /// For each FamilyInstance, walk the symbol-type's references; references whose TypeId points
    /// to ANOTHER real project element (not a Tf-class index) are param defs where the parameter
    /// value IS that TypeId.
    /// </summary>
    internal static void PropagateTypeElementIdParams(RevitFileInfo rvtInfo, ParsingState? state,
        Dictionary<int, Element> elemById, List<Action<Element>>? edits = null)
    {
        if (state == null) return;
        var missing = new HashSet<int>();
        var definitionsByType = new Dictionary<int, List<InheritedTypeParameter>?>();
        var definitionsById = new Dictionary<int, InheritedTypeParameter?>();
        if (edits != null) edits.Add(Apply);
        else foreach (var e in ElementsWithParameterEdits(rvtInfo.Elements, state.ArchiveSceneParameters)) Apply(e);

        void Apply(Element e)
        {
            if (e.TypeId <= 0 || !elemById.TryGetValue(e.TypeId, out var typeElem)
                || typeElem.ReadReferences is not { Count: > 0 } references) return;
            if (!definitionsByType.TryGetValue(e.TypeId, out var definitions))
            {
                foreach (int id in references)
                {
                    if (id <= 0) continue;
                    if (!definitionsById.TryGetValue(id, out var definition))
                    {
                        if (!state.IsParameterElement((uint)id) || !elemById.TryGetValue(id, out var definitionElement)) continue;
                        definition = Describe(definitionElement);
                        definitionsById.Add(id, definition);
                    }
                    if (definition is { } inherited) (definitions ??= new()).Add(inherited);
                }
                definitionsByType.Add(e.TypeId, definitions);
            }
            if (definitions == null) return;

            // A text placeholder of the type is not filled with a number or id the symbols list for the instance: the instance prints
            // none, as the Revit 2022 layout reading does. A number the instance stores itself stands, and so does one its type stores
            // where the references of the type lie behind an outline, inside which the Revit 2022 walk can stop.
            // The surrogate of a loaded family's symbol is no instance: it keeps the numbers its symbol stores.
            if (state.ReadsOwnLayout && state.ElemClassIdx.GetValueOrDefault((uint)e.Id) != 1829
                && e.NativeRootClassName != "FamSymSurrogate" && state.ElemClassIdx.GetValueOrDefault((uint)e.TypeId) == 1829
                && state.NativeParams.TryGetValue((uint)e.Id, out var instanceNative))
            {
                // An instance can name another symbol than the type it is listed with: the number that symbol stores is its own.
                int ownSymbol = instanceNative.Fields.GetValueOrDefault("2237:m_symbolId") is int symbolOfInstance ? symbolOfInstance : 0;
                if (ownSymbol == e.TypeId) ownSymbol = 0;
                TfBlockDeserializer.NativeParams? typeNative = null;
                if (typeElem.ReferencesBehindDoubles) state.NativeParams.TryGetValue((uint)e.TypeId, out typeNative);
                foreach (var definition in definitions)
                {
                    if (definition.Storage != StorageType.String || !definition.Placeholder) continue;
                    var listed = e.ParameterById(definition.Id);
                    if (listed is not { StorageType: StorageType.Double or StorageType.Integer or StorageType.ElementId, HasNoRevitValue: false }
                        || StoresNamedParameter(instanceNative, definition.Id)
                        || (typeNative != null && StoresNumberOf(state, typeNative, listed))) continue;
                    // an element the type names (a material) stays; the id of another parameter is a link of the definitions
                    if (listed is { StorageType: StorageType.ElementId, Value: int target } && target > 0 && elemById.ContainsKey(target)
                        && !state.IsParameterElement((uint)target)) continue;
                    if (ownSymbol > 0 && listed.StorageType == StorageType.Double
                        && StoredSymbolNumber(state, ownSymbol, definition.Id) is double ownNumber && ownNumber != 0
                        && ownNumber != StoredSymbolNumber(state, e.TypeId, definition.Id)) continue;
                    listed.StorageType = StorageType.String;
                    listed.Value = definition.Value;
                    listed.HasNoRevitValue = true;
                }
            }
            missing.Clear();
            foreach (var definition in definitions) missing.Add(definition.Id);
            e.RemovePresentPositiveParameterIds(missing);
            foreach (var definition in definitions)
            {
                if (!missing.Remove(definition.Id)) continue;
                e.Parameters.Add(new Parameter(definition.Data)
                {
                    Id = definition.Id,
                    StorageType = definition.Storage,
                    Value = definition.Value,
                    HasNoRevitValue = definition.Placeholder,
                });
            }
        }

        InheritedTypeParameter? Describe(Element definition)
        {
            int id = definition.Id, valueId = definition.TypeId;
            if (valueId == id) return null;
            if (valueId > 1000 && elemById.ContainsKey(valueId)
                && (definition.Category is "OST_Entourage" or "OST_GenericAnnotation"
                    || (definition.Category == null && !string.IsNullOrEmpty(definition.Name))))
                return new(new Parameter.DefinitionData(id, string.IsNullOrEmpty(definition.Name) ? null : definition.Name),
                    StorageType.ElementId, valueId, false);
            if (valueId > 0 || definition.Category != null) return null;

            // The record name can hold a value; prefer the parameter definition's display name.
            var (forgeId, displayName) = state.ForgeParamDefs.GetValueOrDefault((uint)id);
            string? name = displayName ?? definition.Name;
            if (string.IsNullOrEmpty(name) || !IsParamDefName(name)) return null;
            Guid? guid = state.ParamDefGuids.TryGetValue((uint)id, out var binaryGuid)
                ? binaryGuid : BipHelpers.ParseGuidFromForgeId(forgeId);
            StorageType storage;
            object value;
            // A file with its own schema stores the kind of every parameter it defines; the scan behind ForgeParamSpecs pairs a spec with
            // the wrong definition there (a Yes/No parameter gets a number spec and would print 0.0). Such a placeholder takes the
            // kind a parameter without a spec has always had.
            if (state.ReadsOwnLayout && StoredDefinitionStorage(state, id) != StorageType.None)
                (storage, value) = InferTypeFromName(name);
            else if (forgeId != null && state.ForgeParamSpecs.TryGetValue(forgeId, out var spec))
            {
                if (spec.Contains("bool") || spec.Contains("int"))
                { storage = StorageType.Integer; value = 0; }
                else if (spec.Contains("number") || spec.Contains("length") || spec.Contains("area")
                    || spec.Contains("volume") || spec.Contains("currency") || spec.StartsWith("autodesk.spec.aec"))
                { storage = StorageType.Double; value = 0.0; }
                else if (spec.Contains("material") || spec.Contains("reference"))
                { storage = StorageType.ElementId; value = -1; }
                else { storage = StorageType.String; value = ""; }
            }
            else (storage, value) = InferTypeFromName(name);
            return new(new Parameter.DefinitionData(id, name, guid: guid, forgeId: forgeId), storage, value, true);
        }
    }

    private readonly record struct InheritedTypeParameter(
        Parameter.DefinitionData Data, StorageType Storage, object Value, bool Placeholder)
    {
        internal int Id => Data.Id;
    }

    /// <summary>
    /// Heuristic: does the string look like a Revit family parameter name? True if it doesn't look
    /// like a verbose description (no spaces > certain length, no period inside a sentence) - it's
    /// a short identifier-like name.
    /// </summary>
    private static bool IsParamDefName(string name)
    {
        if (name.Length > 60) return false; // descriptions are long
        if (name.Count(c => c == '.') > 1) return false;
        if (name.EndsWith('.')) return false; // sentences end with period
        return true;
    }

    /// <summary>Infer storage type + default value from Russian-language param def name.</summary>
    private static (StorageType, object) InferTypeFromName(string name)
    {
        string nl = name.ToLowerInvariant();
        // Localized names that contain a depth-like substring but should be String (handled
        // FIRST so they don't fall into Double bucket)
        if (nl.Contains("дата") || nl.Contains("статус") || nl.Contains("раздел")
            || nl.Contains("создатель") || nl.Contains("примечан") || nl.Contains("марка")
            || nl.Contains("позиция") || nl.Contains("единицы измерения")
            || nl.Contains("префикс") || nl.Contains("формула")
            || nl.Contains("составное имя") || nl.Contains("уровень") || nl.Contains("уровни")
            || nl.Contains("сокращение системы") || nl.Contains("имя системы")
            || nl.Contains("точк") || nl.Contains("ид ") || nl.Contains("id ")
            || nl.Contains("уникальный id") || nl.Contains("уник id") || nl.Contains("уник. id")
            || nl.Contains("версия") || nl.Contains("код изделия")
            || nl.Contains("категория основы") || nl.Contains("относительная отметка")
            || nl.Contains("автоглубин") == false && nl.Contains("имя ")
            || nl.Contains("прорезано") || nl.Contains("файла")
            || nl.Contains("imen") || nl.Contains("текст"))
            return (StorageType.String, "");
        // Bool-like: switches, flags
        if (nl.Contains("вкл") || nl.Contains("выкл") || nl.Contains("выключ")
            || nl.Contains("автоглубин") || nl.Contains("круглое") || nl.Contains("ручн")
            || nl.Contains("ось") || (nl.StartsWith("обозначение_") && nl.EndsWith("_тип"))
            || nl.Contains("ниша") || nl.Contains("удален") || nl.Contains("устаревш")
            || nl.Contains("согласован") || nl.Contains("исключить")
            || nl.Contains("в перекрыти") || nl.Contains("в стене")
            || nl.Contains("элементы_управ"))
            return (StorageType.Integer, 0);
        // Doubles: dimensions, areas
        if (nl.Contains("глубин") || nl.Contains("толщин") || nl.Contains("длин")
            || nl.Contains("ширин") || nl.Contains("высот") || nl.Contains("диаметр")
            || nl.Contains("площад") || nl.Contains("объем")
            || nl.Contains("отметка") || nl.Contains("корректировка")
            || nl.Contains("кругвопрос") || nl.Contains("количество") || nl.Contains("расч_"))
            return (StorageType.Double, 0.0);
        // ElementId: material/type references
        if (nl.Contains("материал") || nl.Contains("согласование")
            || nl.StartsWith("тип") || nl.StartsWith("обозначение "))
            return (StorageType.ElementId, -1);
        // Default: string
        return (StorageType.String, "");
    }

    private static void PropagateFamilyTypeValues(RevitFileInfo rvtInfo, ParsingState? state)
    {
        if (state == null || state.FamilyTypeValues.Count == 0) return;
        foreach (var e in rvtInfo.Elements)
        {
            if (e.TypeId <= 0) continue;
            if (!state.FamilyTypeValues.TryGetValue((uint)e.TypeId, out var typeVals)) continue;
            // Chain map remaps the binKey (family-local) to the project param def ID, same as for
            // instance 0x0702 values.
            state.FamilyParamMaps.TryGetValue((uint)e.TypeId, out var binToProj);

            foreach (var (binKey, value) in typeVals)
            {
                // Remap binKey -> projKey via chain. Fall back to binKey if not mapped (some
                // type-level entries may use direct IDs for params not in the chain).
                uint projKey = binToProj != null && binToProj.TryGetValue(binKey, out uint pk) ? pk : binKey;
                int pid = (int)projKey;

                var existingParam = e.ParameterByIdForEdit(pid);
                if (existingParam != null)
                {
                    // Only fill in if existing value is a sentinel (null / -1 / "" / 0.0)
                    bool isSentinel = existingParam.Value == null;
                    if (existingParam.Value is string s) isSentinel = string.IsNullOrEmpty(s) || s == "-1";
                    if (existingParam.Value is int iv) isSentinel = iv == -1 || iv == 0;
                    if (existingParam.Value is double dv) isSentinel = dv == 0.0;
                    if (!isSentinel) continue;
                    existingParam.Value = value;
                    if (existingParam.StorageType == StorageType.None || existingParam.StorageType == StorageType.String)
                    {
                        if (value is double) existingParam.StorageType = StorageType.Double;
                        else if (value is int) existingParam.StorageType = StorageType.Integer;
                        else existingParam.StorageType = StorageType.String;
                    }
                    continue;
                }
                e.Parameters.Add(new Parameter(DefinitionOf(projKey, state))
                {
                    Id = pid,
                    StorageType = value is string ? StorageType.String
                        : value is double ? StorageType.Double
                        : StorageType.None,
                    Value = value,
                });
            }
        }
    }

    /// <summary>
    /// Enrich elements with type-level BuiltInParameters that aren't extracted from the binary
    /// directly but can be inferred from References + Category: STRUCTURAL_MATERIAL_PARAM from any
    /// OST_Materials reference; CLEAR_COVER_OTHER/INTERIOR/EXTERIOR from OST_CoverType references.
    /// </summary>
    private struct RefScan
    {
        public int? MaterialId, CoverTypeId, FillPatternId, SecondLevelId;
        public int? PhaseId, WallId;
        public int FirstLevelId;

        internal readonly bool Selected(int id) => id > 0 && (MaterialId == id || CoverTypeId == id
            || FillPatternId == id || FirstLevelId == id || SecondLevelId == id);
    }

    private readonly struct TypeLevelDefault(int id, string name, StorageType storage, object value)
    {
        private readonly Parameter.DefinitionData _definition = new(id, name, name);
        private readonly bool _readOnly = BipHelpers.IsBipReadOnly(name);

        public int Id => _definition.Id;

        public Parameter Create() => new(_definition)
        {
            Id = Id, IsReadOnly = _readOnly, StorageType = storage,
            Value = value, HasNoRevitValue = true,
        };
    }

    private static readonly TypeLevelDefault[] CommonTypeLevelDefaults =
    [
        new(-1010103, "ALL_MODEL_DESCRIPTION", StorageType.String, ""),
        new(-1010104, "ALL_MODEL_URL", StorageType.String, ""),
        new(-1010105, "ALL_MODEL_TYPE_COMMENTS", StorageType.String, ""),
        new(-1010106, "ALL_MODEL_INSTANCE_COMMENTS", StorageType.String, ""),
        new(-1010108, "ALL_MODEL_MANUFACTURER", StorageType.String, ""),
        new(-1010109, "ALL_MODEL_MODEL", StorageType.String, ""),
        new(-1001203, "ALL_MODEL_MARK", StorageType.String, ""),
        new(-1140422, "KEYNOTE_PARAM", StorageType.String, ""),
        new(-1002500, "UNIFORMAT_CODE", StorageType.String, ""),
        new(-1002501, "UNIFORMAT_DESCRIPTION", StorageType.String, ""),
        new(-1002502, "OMNICLASS_CODE", StorageType.String, ""),
        new(-1002503, "OMNICLASS_DESCRIPTION", StorageType.String, ""),
        new(-1152384, "ALL_MODEL_TYPE_IMAGE", StorageType.ElementId, -1),
        new(-1002002, "ALL_MODEL_FAMILY_NAME", StorageType.String, ""),
        new(-1002001, "SYMBOL_NAME_PARAM", StorageType.String, ""),
        new(-1001405, "WINDOW_TYPE_ID", StorageType.String, ""),
        new(-1001206, "FIRE_RATING", StorageType.String, ""),
        new(-1005556, "STRUCTURAL_FAMILY_CODE_NAME", StorageType.String, ""),
        new(-1001205, "ALL_MODEL_COST", StorageType.Double, 0.0),
    ];

    internal static void EnrichTypeLevelBips(RevitFileInfo rvtInfo, ParsingState? state,
        Dictionary<int, Element> elemById, List<Action<Element>>? familyEdits = null)
    {
        if (state == null || rvtInfo.Elements.Count == 0) return;

        // Other elements only read a level's existing elevation during this pass.
        var levelElevations = new Dictionary<int, (double Elevation, bool Verified)>();
        foreach (var (id, element) in elemById)
        {
            if (element.CategoryId == -2000240 && FirstLevelElevation(element) is double elevation)
            {
                var stored = element.ParameterById(-1007102);
                bool verified = stored is { HasRevitValue: true, ReplacesNativeFields: false, Value: double value }
                    && (stored.FromNativeFields || stored.EqualsNativeFields) && elevation == value;
                levelElevations.Add(id, (elevation, verified));
            }
        }
        if (state.ArchiveSceneParameters != null)
        {
            EnrichTypeLevelBipRange(rvtInfo.Elements, 0, rvtInfo.Elements.Count, state, elemById, levelElevations, familyEdits);
            return;
        }
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, rvtInfo.Elements.Count),
            range => EnrichTypeLevelBipRange(rvtInfo.Elements, range.Item1, range.Item2, state, elemById, levelElevations));
    }

    private static void EnrichTypeLevelBipRange(IReadOnlyList<Element> elements, int start, int end,
        ParsingState state, Dictionary<int, Element> elemById, Dictionary<int, (double Elevation, bool Verified)> levelElevations,
        List<Action<Element>>? familyEdits = null)
    {
        void Finish(Element element)
        {
            if (familyEdits != null)
                foreach (var edit in familyEdits) edit(element);
            state.ArchiveSceneParameters?.Invoke(element);
        }

        // The exports take the value of the rule. A scene shows what the file stores, or nothing.
        bool ReplaceStored(Parameter parameter, object value)
        {
            bool isStored = parameter.FromNativeFields || parameter.EqualsNativeFields;
            if (isStored && state.SceneOnly) return false;
            parameter.Value = value;
            parameter.ReplacesNativeFields = true;
            return true;
        }

        var typeScans = new Dictionary<(int TypeId, bool IsWall), RefScan>();

        void Accumulate(ref RefScan scan, int rid, int ownerId, bool isWall)
        {
            if (!elemById.TryGetValue(rid, out var refElem)) return;
            int? category = refElem.CategoryId;
            // The phase and host rules also consider zero ids and self references.
            if (category == -2000112) scan.PhaseId ??= rid;
            if (category == -2000011) scan.WallId ??= rid;
            if (rid == ownerId || rid <= 0) return;
            switch (category)
            {
                case -2000700: // OST_Materials: an element has this category by inheritance from what it refers to, but is a material
                    // only when the file stores it as one (MaterialElem, class 2486)
                    if (state.ElemClassIdx.GetValueOrDefault((uint)rid) == 2486) scan.MaterialId ??= rid;
                    break;
                case -2009014: scan.CoverTypeId ??= rid; break; // OST_CoverType
                case -2000240: // OST_Levels - first is base, second is top
                    // A header that stores no category (-1) is no level: the level category was a guess that is taken back later.
                    if (state.ReadsOwnLayout && refElem.NativeHeaderCategoryId == Compact.CompactHeaderCategory.NullCategory) break;
                    if (scan.FirstLevelId == -1) scan.FirstLevelId = rid;
                    else if (scan.SecondLevelId == null && rid != scan.FirstLevelId) scan.SecondLevelId = rid;
                    break;
            }
            // The cover type may be identified by category name alone.
            if (scan.CoverTypeId == null && refElem.Category == "OST_CoverType") scan.CoverTypeId = rid;
            // A category can be inherited. Require the FillPatternElem record even when the category matches.
            // Named fill patterns without a category can still be used for walls within the existing ID range.
            if (scan.FillPatternId == null
                && (category == -2000081 || refElem.Category == "OST_FillPatterns"
                    || (refElem.Category == null && isWall && rid > 100 && rid < 10000 && !string.IsNullOrEmpty(refElem.Name)))
                && state.ElemClassIdx.GetValueOrDefault((uint)rid) == 1851)
                scan.FillPatternId = rid;
        }
        RefScan ScanRefs(Element e, IReadOnlyList<int>? typeRefs, bool isWall)
        {
            var scan = new RefScan { FirstLevelId = -1 };
            if (typeRefs is { Count: > 0 })
            {
                if (!typeScans.TryGetValue((e.TypeId, isWall), out var typeScan))
                {
                    typeScan = new RefScan { FirstLevelId = -1 };
                    foreach (var r in typeRefs) Accumulate(ref typeScan, r, int.MinValue, isWall);
                    typeScans[(e.TypeId, isWall)] = typeScan;
                }
                // A skipped self reference only changes the result if it supplied a selected value.
                if (typeScan.Selected(e.Id))
                    foreach (var r in typeRefs) Accumulate(ref scan, r, e.Id, isWall);
                else scan = typeScan;
            }
            if (e.ReadReferences != null) foreach (var r in e.ReadReferences) Accumulate(ref scan, r, e.Id, isWall);
            return scan;
        }

        var firstIndex = new Dictionary<int, int>();
        var pendingParameters = new List<Parameter>();
        Parameter[]? archiveDefaults = null;

        void IndexResident(List<Parameter> parameters)
        {
            firstIndex.Clear();
            for (int i = 0; i < parameters.Count; i++)
                if (parameters[i].Id < 0) firstIndex.TryAdd(parameters[i].Id, i);
        }

        // A negative slot denotes a pending addition. Only a lookup of an old
        // value needs the editable list and takes the ordinary archive path.
        Parameter? Find(Element element, int id)
        {
            if (!firstIndex.TryGetValue(id, out int index)) return null;
            return index < 0 ? pendingParameters[~index] : element.Parameters[index];
        }

        void AddParameter(Parameter parameter)
        {
            firstIndex.Add(parameter.Id, ~pendingParameters.Count);
            pendingParameters.Add(parameter);
        }

        void EnsureBip<T>(int id, string name, StorageType st, T value, bool isApproximate = false, bool hasNoRevitValue = false)
        {
            if (firstIndex.ContainsKey(id)) return;
            var parameter = BipHelpers.MakeBipParam(id, name, st, value, hasNoRevitValue: hasNoRevitValue);
            parameter.IsApproximate = isApproximate;
            AddParameter(parameter);
        }

        bool NeedsReferenceEdit(int current, int value, int? category) =>
            value > 0 && (current is -1 or 0 || !elemById.TryGetValue(current, out var target)
                || (category.HasValue && target.CategoryId != category.Value));

        // Like EnsureBip but ALSO overrides existing sentinel (-) OR existing-wrong-id values.
        // expectedCategoryId optionally filters: existing value must be of that category, else
        // override. With keepStored a scene keeps what the file stores, "no reference" included; the level and the phase, which
        // every element has, are left to the rule.
        void EnsureBipOrFixNull(Element e, int id, string name, StorageType st, int value,
            int? expectedCategoryId = null, bool keepStored = false)
        {
            if (Find(e, id) is not { } existing)
            {
                AddParameter(BipHelpers.MakeBipParam(id, name, st, value));
                return;
            }
            if (existing.Value is not int iv || NeedsReferenceEdit(iv, value, expectedCategoryId))
            {
                bool byCategory = id == -1005500 && existing.Value is -1 && (existing.FromNativeFields || existing.EqualsNativeFields);
                if (!keepStored) existing.Value = value;
                else if (ReplaceValue(existing, value, state.SceneOnly) && byCategory) e.StoresMaterialByCategory = true;
            }
        }

        for (int index = start; index < end; index++)
        {
            var e = elements[index];
            if (e.CategoryId == null)
            {
                if (familyEdits != null) Finish(e);
                continue;
            }
            int cat = e.CategoryId.Value;
            bool isWall = cat == -2000011;
            pendingParameters.Clear();
            // PropagateChainPlaceholders always opens the list for a nonempty family map.
            // Keep the additions resident until Finish to avoid an intermediate archive write.
            bool needsFamilyList = familyEdits != null && e.TypeId > 0
                && state.FamilyParamMaps.TryGetValue((uint)e.TypeId, out var familyMap) && familyMap.Count != 0;
            var archived = !isWall && !needsFamilyList && state.ArchiveSceneParameters != null
                ? e.ReadParameters as Element.IArchivedParameters : null;
            firstIndex.Clear();
            if (archived == null || !archived.TryIndexBuiltIns(firstIndex))
            {
                archived = null;
                IndexResident(e.Parameters);
            }

            // Fix type-related BIPs to use the resolved TypeId (set during PostProcess).
            // AddComputedElementParams runs before TypeId resolution and stores the Tf-class index,
            // so we need to overwrite here once the real TypeId is known.
            Element? type = e.TypeId > 0 ? elemById.GetValueOrDefault(e.TypeId) : null;
            if (type != null)
            {
                // Preserve a real reference unless the resolved type improves its category.
                bool NeedsTypeEdit(int id) => id != e.TypeId && (id <= 0 || !elemById.TryGetValue(id, out var currentType)
                    || (currentType.CategoryId != e.CategoryId && type.CategoryId == e.CategoryId));

                ReadOnlySpan<int> typeBips = [-1002050, -1002000, -1002052, -1002051];
                foreach (int pid in typeBips)
                {
                    if (archived != null)
                    {
                        int target = pid == -1002051 ? archived.FamilyNameReferenceId
                            : archived.ReadTypeParameterReference((BuiltIns.BuiltInParameter)pid).TargetId;
                        if (target > 0 && !NeedsTypeEdit(target)) continue;
                    }
                    if (Find(e, pid) is { Value: int iv } p && NeedsTypeEdit(iv)) p.Value = e.TypeId;
                }
            }
            else if (e.TypeIdOnNoType > 0 && elemById.TryGetValue(e.TypeIdOnNoType, out var noType) && noType.CategoryId == e.CategoryId)
            {
                // The type id named a graphic style or a category element that has the category of the element, which replaced a
                // voted type of another category. There is no such type: the voted one goes, and no other takes its place.
                foreach (int pid in (ReadOnlySpan<int>)[-1002050, -1002000, -1002052, -1002051])
                {
                    if (Find(e, pid) is not { } p || p.FromNativeFields || p.Value is not int iv
                        || !elemById.TryGetValue(iv, out var currentType) || currentType.CategoryId == e.CategoryId) continue;
                    e.Parameters.Remove(p);
                    IndexResident(e.Parameters);
                    e.TypeGuessOnNoType = e.TypeIdOnNoType;
                }
            }

            var refScan = ScanRefs(e, type?.ReadReferences, isWall);
            int? materialId = refScan.MaterialId, coverTypeId = refScan.CoverTypeId,
                fillPatternId = refScan.FillPatternId, secondLevelId = refScan.SecondLevelId;
            int firstLevelId = refScan.FirstLevelId;

            if (materialId.HasValue)
                EnsureBipOrFixNull(e, -1005500, "STRUCTURAL_MATERIAL_PARAM", StorageType.ElementId, materialId.Value, -2000700, keepStored: true);
            if (coverTypeId.HasValue)
            {
                EnsureBipOrFixNull(e, -1013437, "CLEAR_COVER_OTHER", StorageType.ElementId, coverTypeId.Value, -2009014, keepStored: true);
                EnsureBipOrFixNull(e, -1013435, "CLEAR_COVER_EXTERIOR", StorageType.ElementId, coverTypeId.Value, -2009014, keepStored: true);
                EnsureBipOrFixNull(e, -1013436, "CLEAR_COVER_INTERIOR", StorageType.ElementId, coverTypeId.Value, -2009014, keepStored: true);
            }
            if (fillPatternId.HasValue)
                EnsureBipOrFixNull(e, -1002106, "COARSE_SCALE_FILL_PATTERN_ID_PARAM", StorageType.ElementId, fillPatternId.Value, keepStored: true);

            if (isWall)
            {
                // The second general reference is a legacy export fallback, not the stored top constraint.
                if (!state.SceneOnly && secondLevelId.HasValue)
                    EnsureBipOrFixNull(e, -1001103, "WALL_HEIGHT_TYPE", StorageType.ElementId, secondLevelId.Value, -2000240, keepStored: true);

                // FUNCTION_PARAM from extracted compound structure data on the type
                if (e.TypeId > 0 && state.WallTypeFunctions.TryGetValue((uint)e.TypeId, out int fn))
                    EnsureBip(-1001006, "FUNCTION_PARAM", StorageType.Integer, fn);

                // Wall default-ish int/string BIPs
                EnsureBip(-1002111, "WRAPPING_AT_ENDS_PARAM", StorageType.Integer, 0, hasNoRevitValue: true);
                EnsureBip(-1002112, "WRAPPING_AT_INSERTS_PARAM", StorageType.Integer, 0, hasNoRevitValue: true);
                EnsureBip(-1002110, "COARSE_SCALE_FILL_PATTERN_COLOR", StorageType.Integer, 0, hasNoRevitValue: true);
                EnsureBip(-1002103, "WALL_STRUCTURE_ID_PARAM", StorageType.None, -1, hasNoRevitValue: true);

                // WALL_ATTR_ROOM_BOUNDING (-1001007): physical walls default to "room bounding" = 1
                var rbParam = Find(e, -1001007);
                if (rbParam == null)
                    EnsureBip(-1001007, "WALL_ATTR_ROOM_BOUNDING", StorageType.Integer, 1);
                else if (rbParam.Value is int iv && iv == 0) ReplaceStored(rbParam, 1); // override extracted 0

                // STRUCTURAL_ANALYTICAL_MODEL (-1001552): walls default to 1 when structural
                // significant
                var samParam = Find(e, -1001552);
                bool isStructural = e.Parameters.Any(p => p.Id == -1001596 && p.Value is int i && i == 1);
                if (samParam == null)
                    EnsureBip(-1001552, "STRUCTURAL_ANALYTICAL_MODEL", StorageType.Integer, isStructural ? 1 : 0);
                else if (samParam.Value is int iv && iv == 0 && isStructural) ReplaceStored(samParam, 1);
            }

            // FAMILY_LEVEL_PARAM = first OST_Levels reference (the "Level" field for
            // FamilyInstances).
            if (firstLevelId > 0)
            {
                bool ValidLevel(int id) => id > 0 && elemById.TryGetValue(id, out var level) && level.CategoryId == -2000240;
                if (archived?.EditableFamilyLevel is int current && ReferenceEquals(archived, e.ReadParameters))
                {
                    if (!ValidLevel(current)) archived.ReplaceFamilyLevel(firstLevelId);
                }
                else
                {
                    var flp = Find(e, -1001352);
                    if (flp == null)
                        AddParameter(BipHelpers.MakeBipParam(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, firstLevelId));
                    else if (flp.Value is int iv && !ValidLevel(iv))
                        flp.Value = firstLevelId;
                }

                // SCHEDULE_LEVEL_PARAM mirrors FAMILY_LEVEL_PARAM for FamilyInstances
                if (!e.ScheduleLevelFromStoredFields)
                    EnsureBipOrFixNull(e, -1002062, "SCHEDULE_LEVEL_PARAM", StorageType.ElementId, firstLevelId, -2000240);
            }
            else
            {
                // No level - emit sentinel so the param exists
                EnsureBip(-1001352, "FAMILY_LEVEL_PARAM", StorageType.ElementId, -1, hasNoRevitValue: true);
            }

            // PHASE_CREATED / PHASE_DEMOLISHED: phase IDs from references (OST_Phases = -2000112)
            int? phaseCreatedId = refScan.PhaseId;
            if (phaseCreatedId.HasValue)
            {
                if (archived?.ProductParameters.PhaseCreated is not int currentPhase
                    || !ReferenceEquals(archived, e.ReadParameters) || NeedsReferenceEdit(currentPhase, phaseCreatedId.Value, -2000112))
                    EnsureBipOrFixNull(e, -1012100, "PHASE_CREATED", StorageType.ElementId, phaseCreatedId.Value, -2000112);
            }
            else
                EnsureBip(-1012100, "PHASE_CREATED", StorageType.ElementId, -1, hasNoRevitValue: true);

            // HOST_ID_PARAM: id of the host element. For FamilyInstances we use HostId if resolved,
            // else -1 (Revit returns -1 for free-standing instances).
            int hostId = e.HostId ?? -1;
            if (e.CategoryId is -2000171 or -2000170 && refScan.WallId is int wallId) hostId = wallId;
            EnsureBip(-1002108, "HOST_ID_PARAM", StorageType.ElementId, hostId, hasNoRevitValue: hostId <= 0);

            // INSTANCE_FREE_HOST_PARAM: human-readable host label "Level: <levelName>" (localized). Applies
            // to free-standing family instances where host is the level.
            if (firstLevelId > 0 && elemById.TryGetValue(firstLevelId, out var lvlE) && !string.IsNullOrEmpty(lvlE.Name))
                EnsureBip(-1001363, "INSTANCE_FREE_HOST_PARAM", StorageType.String, $"Уровень : {lvlE.Name}");

            // INSTANCE_ELEVATION_PARAM: instance elevation relative to its level. bbox.MinZ -
            // level.elev.
            // Override existing -1 sentinel.
            if (GeometryBox(e) is { Length: 6 } box && firstLevelId > 0
                && levelElevations.TryGetValue(firstLevelId, out var level))
            {
                // Only when the level's elevation actually resolved - assuming 0 for an unresolved
                // level produced garbage elevations (= raw bbox z).
                double minZ = box[2];
                double elev = Math.Round(minZ - level.Elevation, 12);
                var iepExisting = Find(e, -1001360);
                if (iepExisting == null)
                    AddParameter(BipHelpers.MakeBipParam(-1001360, "INSTANCE_ELEVATION_PARAM", StorageType.Double, elev));
                else
                {
                    // Override -1 sentinel; preserve explicitly stored values that aren't sentinels
                    if (iepExisting.Value is double iev && iev == -1.0) ReplaceStored(iepExisting, elev);
                    else if (iepExisting.Value is int ievi && ievi == -1) iepExisting.Value = elev;
                    if (iepExisting.StorageType == StorageType.None) iepExisting.StorageType = StorageType.Double;
                }
            }

            // INSTANCE_OFFSET_POS_PARAM: face-flip flag, defaults to 0
            EnsureBip(-1001370, "INSTANCE_OFFSET_POS_PARAM", StorageType.Integer, 0, hasNoRevitValue: true);

            // INSTANCE_FREE_HOST_OFFSET_PARAM = INSTANCE_ELEVATION_PARAM for free-host instances
            var iep = Find(e, -1001360);
            if (iep?.Value is double iepVal)
                EnsureBip(-1001364, "INSTANCE_FREE_HOST_OFFSET_PARAM", StorageType.Double, iepVal);

            // FAMILY_FREEINST_DEFAULT_ELEVATION: type-level default elevation, usually 0
            EnsureBip(-1154647, "FAMILY_FREEINST_DEFAULT_ELEVATION", StorageType.Double, 0.0, hasNoRevitValue: true);

            // INSTANCE_SILL_HEIGHT_PARAM: for wall-hosted inserts the stored 0x08BE value
            // (extracted in BlockParser) is authoritative.
            if (e.Transform?.Origin is { Length: 3 } org)
            {
                bool opening = cat is -2000014 or -2000023;
                int associatedLevel = opening && e.ScheduleLevelFromStoredFields
                    && state.NativeParams.TryGetValue((uint)e.Id, out var native)
                    ? native.Fields.GetValueOrDefault("m_assocLevelId", -1) : -1;
                int sillLevelId = opening && state.SceneOnly ? associatedLevel : firstLevelId;
                (double Elevation, bool Verified) sillLevel = default;
                bool levelKnown = sillLevelId > 0 && levelElevations.TryGetValue(sillLevelId, out sillLevel)
                    && (!opening || sillLevelId == associatedLevel && sillLevel.Verified);
                var sillExisting = Find(e, -1001361);
                if (opening && state.SceneOnly && !levelKnown)
                {
                    // A saved sill still stands on its own; a generic reference cannot supply one.
                    e.SillLevelUnknown = sillExisting == null || !(sillExisting.FromNativeFields || sillExisting.EqualsNativeFields);
                }
                else
                {
                    double computedSill = Math.Round(org[2] - sillLevel.Elevation, 12);
                    bool computed = sillExisting == null;
                    if (sillExisting == null)
                        AddParameter(BipHelpers.MakeBipParam(-1001361, "INSTANCE_SILL_HEIGHT_PARAM", StorageType.Double, computedSill));
                    else if (e.HostId is null or <= 0)
                    {
                        computed = ReplaceStored(sillExisting, computedSill); // free instance: stored value is a 0 placeholder
                        if (computed && state.SceneOnly && levelKnown) sillExisting.ReplacesNativeFields = false;
                    }
                    if (computed && !levelKnown) e.SillLevelUnknown = true;
                }
            }

            // Wall- and instance-common ANALYTICAL_* BIPs propagated from the structural material.
            // For walls, ANALYTICAL_THERMAL_RESISTANCE = thickness /
            // ANALYTICAL_HEAT_TRANSFER_COEFFICIENT.
            if (isWall && materialId.HasValue && elemById.ContainsKey(materialId.Value))
            {
                // Legacy thermal estimates: retain their values for compatibility, but do not label
                // them as exact own RVT parameters.
                EnsureBip(-1005430, "ANALYTICAL_HEAT_TRANSFER_COEFFICIENT", StorageType.Double, 3.4866666666666668, isApproximate: true);
                EnsureBip(-1005436, "ANALYTICAL_ROUGHNESS", StorageType.Integer, 3, isApproximate: true);
                EnsureBip(-1005435, "ANALYTICAL_ABSORPTANCE", StorageType.Double, 0.7, isApproximate: true);
                EnsureBip(-1005434, "ANALYTICAL_THERMAL_MASS", StorageType.Double, 453330.0, isApproximate: true);
                if (Find(e, -1001000)?.Value is double width)
                    EnsureBip(-1005431, "ANALYTICAL_THERMAL_RESISTANCE", StorageType.Double,
                        width / 3.4866666666666668, isApproximate: true);
            }

            // Common string/scalar defaults Revit always returns. Unset String params read back
            // from Revit as an empty string "" (has_value=true), NOT a -1 sentinel.
            if (archived != null && !state.ReadsOwnLayout && ReferenceEquals(archived, e.ReadParameters))
            {
                // The archive serializes these immediately. Only resident lists need fresh mutable parameters.
                archiveDefaults ??= Array.ConvertAll(CommonTypeLevelDefaults, static item => item.Create());
                uint mask = 0;
                for (int i = 0; i < archiveDefaults.Length; i++)
                {
                    var parameter = archiveDefaults[i];
                    if (firstIndex.ContainsKey(parameter.Id)) continue;
                    pendingParameters.Add(parameter);
                    mask |= 1u << i;
                }
                archived.AppendDefaults(CollectionsMarshal.AsSpan(pendingParameters), archiveDefaults.Length <= 32 ? mask : 0);
            }
            else
            {
                foreach (var parameter in CommonTypeLevelDefaults)
                {
                    if (!firstIndex.ContainsKey(parameter.Id)) pendingParameters.Add(parameter.Create());
                    else if (state.ReadsOwnLayout) TakeTypeLevelDefault(Find(e, parameter.Id)!, parameter.Create());
                }
                e.Parameters.AddRange(pendingParameters);
            }
            Finish(e);
        }
    }

    /// <summary>A placeholder that a field table left in a file with its own schema takes the constant it took before; so does a text
    /// parameter that the regeneration history of the header names without an element (-1), which is no text.</summary>
    internal static void TakeTypeLevelDefault(Parameter held, Parameter constant)
    {
        bool placeholder = held.HasNoRevitValue && !held.FromNativeFields;
        bool unsetText = constant.StorageType == StorageType.String && held.Value is -1;
        if (!placeholder && !unsetText) return;
        held.StorageType = constant.StorageType;
        held.Value = constant.Value;
        held.HasNoRevitValue = constant.HasNoRevitValue;
    }

    /// <summary>
    /// For each instance, ensure all family chain entries have a corresponding parameter on the
    /// instance. If the entry's projKey isn't in the instance's parameters, add it as an empty
    /// placeholder.
    /// </summary>
    private static void PropagateChainPlaceholders(RevitFileInfo rvtInfo, ParsingState? state,
        Dictionary<uint, Parameter.DefinitionData> definitions, List<Action<Element>>? edits)
    {
        if (state == null || state.FamilyParamMaps.Count == 0) return;
        var byType = new Dictionary<uint, InheritedTypeParameter[]>();
        var byId = new Dictionary<uint, InheritedTypeParameter>();
        var slots = new FamilyParameterIndex();
        if (edits != null) edits.Add(Apply);
        else foreach (var e in ElementsWithParameterEdits(rvtInfo.Elements, state.ArchiveSceneParameters)) Apply(e);

        void Apply(Element e)
        {
            if (e.TypeId <= 0 || !state.FamilyParamMaps.TryGetValue((uint)e.TypeId, out var map))
                return;
            // Each chain entry produces a (binKey, projKey) mapping; the projKey is the actual
            // project param def ID. Ensure it exists on the instance with the right type.
            uint type = (uint)e.TypeId;
            if (!byType.TryGetValue(type, out var placeholders))
            {
                placeholders = map.Values.Distinct().Select(Describe).ToArray();
                byType.Add(type, placeholders);
            }
            slots.Clear();
            foreach (var placeholder in placeholders)
            {
                int index = slots.Find(e, placeholder.Id);
                StorageType st = placeholder.Storage;
                object value = placeholder.Value;
                if (index < 0)
                {
                    e.Parameters.Add(new Parameter(placeholder.Data)
                    {
                        Id = placeholder.Id,
                        StorageType = st,
                        Value = value,
                        HasNoRevitValue = true,
                    });
                }
                else
                {
                    var existingParam = e.Parameters[index];
                    // Upgrade existing param if its current value/storage is the wrong shape: - ""
                    // string when we now know it's Integer/Double/ElementId - -1/null for any type
                    // with a better default
                    bool isEmptyStr = existingParam.Value is string s && string.IsNullOrEmpty(s);
                    bool isNull = existingParam.Value == null;
                    bool isMinusOne = existingParam.Value is int iv && iv == -1;
                    if ((isEmptyStr || isNull || isMinusOne) && st != StorageType.String)
                    {
                        bool wasNoRevitValue = existingParam.HasNoRevitValue || isNull || isMinusOne;
                        existingParam.StorageType = st;
                        existingParam.Value = value;
                        if (wasNoRevitValue) existingParam.HasNoRevitValue = true;
                    }
                    // Also fill in missing metadata
                    existingParam.FillMissingExternalIds(placeholder.Data);
                    if (string.IsNullOrEmpty(existingParam.DefinitionName))
                        existingParam.SetDefinitionData(placeholder.Data);
                }
            }
        }

        InheritedTypeParameter Describe(uint id)
        {
            if (byId.TryGetValue(id, out var placeholder)) return placeholder;
            var definition = FamilyDefinition(id, state, definitions);
            StorageType storage = StorageType.String;
            object value = "";
            string? spec = definition.External?.ForgeId is { } forgeId ? state.ForgeParamSpecs.GetValueOrDefault(forgeId) : null;
            if (spec != null)
            {
                if (spec.Contains("bool") || spec.Contains("int"))
                { storage = StorageType.Integer; value = 0; }
                else if (spec.StartsWith("autodesk.spec.aec:")
                      || spec.StartsWith("autodesk.spec.aec.")
                      || spec.Contains("number") || spec.Contains("length")
                      || spec.Contains("area") || spec.Contains("volume")
                      || spec.Contains("currency"))
                { storage = StorageType.Double; value = 0.0; }
                else if (spec.Contains("material") || spec.Contains("reference") || spec.Contains("category"))
                { storage = StorageType.ElementId; value = -1; }
            }
            else if (definition.Name is { } displayName)
            {
                // Heuristic by display name (Russian Revit family params)
                string name = displayName.ToLowerInvariant();
                if (name.Contains("удален") || name.Contains("ниша") || name.Contains("вкл")
                    || name.Contains("устаревш") || name.Contains("согласован")
                    || name.Contains("исключить") || name.Contains("ручн")
                    || name.Contains("круглое") || name.Contains("ось") || name.Contains("кругл")
                    || name.Contains("автоглубин") || name.Contains("элементы_управ")
                    || name.Contains("в перекрыти") || name.Contains("в стене")
                    || name.StartsWith("обозначение_") && name.EndsWith("_тип"))
                { storage = StorageType.Integer; value = 0; }
                else if (name.Contains("глубин") || name.Contains("толщин") || name.Contains("длин")
                    || name.Contains("ширин") || name.Contains("высот") || name.Contains("диаметр")
                    || name.Contains("площад") || name.Contains("объем")
                    || name.Contains("отметка") || name.Contains("корректировка")
                    || name.Contains("крутвопрос") || name.Contains("количество")
                    || name.Contains("расч_"))
                { storage = StorageType.Double; value = 0.0; }
                else if (name.Contains("материал") || name.StartsWith("тип") || name.StartsWith("обозначение "))
                { storage = StorageType.ElementId; value = -1; }
            }
            placeholder = new(definition, storage, value, true);
            byId.Add(id, placeholder);
            return placeholder;
        }
    }

    /// <summary>
    /// Compute extruded solid geometry for wall elements. Uses world-coordinate GRep face data when
    /// available (the largest vertical face gives wall direction, position, length, and height).
    /// </summary>
    internal static void ComputeWallSolids(List<Element> elements)
    {
        foreach (var elem in elements)
        {
            if (elem.Category != "OST_Walls" || ProductRules.IsGeometrylessUnresolvedWall(elem)) continue;

            double[]? bbox = elem.BoundingBox ?? elem.Geometry?.BoundingBox;
            if (bbox == null || bbox.Length < 6) continue;

            double dx = Math.Abs(bbox[3] - bbox[0]);
            double dy = Math.Abs(bbox[4] - bbox[1]);
            double dz = Math.Abs(bbox[5] - bbox[2]);
            if (dx < 1e-6 || dy < 1e-6 || dz < 1e-6) continue;

            bool wallAlongX = dx >= dy;
            double wallLength = wallAlongX ? dx : dy;
            double wallWidth = wallAlongX ? dy : dx;

            foreach (var p in elem.ReadParameters)
            {
                if (p.DefinitionName == "WALL_ATTR_WIDTH_PARAM"
                    && p.StorageType == StorageType.Double && p.Value is double wFt)
                {
                    if (wFt > 0.001 && wFt < wallLength)
                        wallWidth = wFt;
                    break;
                }
            }

            double cx = (bbox[0] + bbox[3]) / 2;
            double cy = (bbox[1] + bbox[4]) / 2;
            double z0 = bbox[2];
            double dirX = wallAlongX ? 1 : 0;
            double dirY = wallAlongX ? 0 : 1;
            bool hasWorldDir = false;

            // Universal approach: extract direction and position from world-coordinate faces. The
            // GRep block with world-coordinate faces has XVectors that show the actual wall
            // direction in world space (not axis-aligned).
            if (elem.Geometry?.ReadFaces != null)
            {
                GeoFace? bestFace = null;
                double bestArea = 0;

                foreach (var face in elem.Geometry.ReadFaces)
                {
                    if (Math.Abs(face.Normal[2]) > 0.5) continue;
                    if (face.Envelope == null || face.Envelope.Length < 4) continue;

                    double uLen = face.Envelope[2] - face.Envelope[0];
                    double vLen = face.Envelope[3] - face.Envelope[1];
                    double area = uLen * vLen;

                    double ax = Math.Abs(face.XVector[0]), ay = Math.Abs(face.XVector[1]);
                    bool isWorldFace = ax > 0.01 && ay > 0.01;

                    if (isWorldFace && area > bestArea)
                    {
                        bestFace = face;
                        bestArea = area;
                    }
                }

                if (bestFace != null)
                {
                    double fx = bestFace.XVector[0], fy = bestFace.XVector[1];
                    double fLen = Math.Sqrt(fx * fx + fy * fy);
                    if (fLen > 0.01)
                    {
                        dirX = fx / fLen;
                        dirY = fy / fLen;
                        hasWorldDir = true;

                        double midU = (bestFace.Envelope![0] + bestFace.Envelope[2]) / 2;
                        cx = bestFace.Origin[0] + midU * bestFace.XVector[0];
                        cy = bestFace.Origin[1] + midU * bestFace.XVector[1];

                        // Adjust from face surface to wall centerline (wallWidth/2 in -Normal
                        // direction)
                        double nx = bestFace.Normal[0], ny = bestFace.Normal[1];
                        cx -= (wallWidth / 2) * nx;
                        cy -= (wallWidth / 2) * ny;

                        // Wall length and height from envelope
                        double uLen = bestFace.Envelope[2] - bestFace.Envelope[0];
                        double vLen = bestFace.Envelope[3] - bestFace.Envelope[1];

                        // Determine which envelope dimension is length vs height by checking which
                        // face vector is horizontal
                        if (Math.Abs(bestFace.YVector[2]) > 0.5)
                        {
                            // YVector is vertical -> uLen=wall length, vLen=wall height
                            wallLength = uLen;
                            dz = vLen;
                        }
                        else
                        {
                            wallLength = vLen;
                            dz = uLen;
                        }

                        // z0 = wall base (minimum Z from face)
                        z0 = bestFace.Origin[2] + Math.Min(
                            bestFace.Envelope[1] * bestFace.YVector[2],
                            bestFace.Envelope[3] * bestFace.YVector[2]);
                    }
                }

                // Fallback: use GRep Transform if available (contains world coordinate system)
                // Transform layout: [dirX,dirY,0,originX, perpX,perpY,0,originY, 0,0,1,originZ] The
                // origin (xf[3], xf[7], xf[11]) is a world-space point from the face data.
                if (!hasWorldDir && elem.Geometry.Transform != null)
                {
                    var xf = elem.Geometry.Transform;
                    double tx = xf[0], ty = xf[1];
                    double tLen = Math.Sqrt(tx * tx + ty * ty);
                    if (tLen > 0.01 && Math.Abs(tx) > 0.02 && Math.Abs(ty) > 0.02)
                    {
                        dirX = tx / tLen;
                        dirY = ty / tLen;
                        hasWorldDir = true;

                        // The transform origin is a world point on the wall face. For the wall
                        // center, we need to find where the face center maps to in world.
                        GeoFace? largestFace = null;
                        double largestArea = 0;
                        foreach (var face in elem.Geometry.ReadFaces)
                        {
                            if (Math.Abs(face.Normal[2]) > 0.5) continue;
                            if (face.Envelope == null) continue;
                            double a = (face.Envelope[2] - face.Envelope[0]) * (face.Envelope[3] - face.Envelope[1]);
                            if (a > largestArea) { largestFace = face; largestArea = a; }
                        }

                        if (largestFace?.Envelope != null)
                        {
                            // Face center in local coords
                            double localMidU = (largestFace.Envelope[0] + largestFace.Envelope[2]) / 2;
                            double localMidV = (largestFace.Envelope[1] + largestFace.Envelope[3]) / 2;
                            double lx = largestFace.Origin[0] + localMidU * largestFace.XVector[0];
                            double ly = largestFace.Origin[1] + localMidU * largestFace.XVector[1];

                            // Bbox center in local
                            double bx = (bbox[0] + bbox[3]) / 2;
                            double by = (bbox[1] + bbox[4]) / 2;

                            // The local face center offset from bbox center, rotated to world
                            double dx2 = lx - bx, dy2 = ly - by;
                            double worldDx = dx2 * dirX - dy2 * dirY;
                            double worldDy = dx2 * dirY + dy2 * dirX;

                            // World center = transform origin (a point on wall) + adjustment
                            // Transform origin is xf[3], xf[7] which is a world face vertex. The
                            // face origin in local is at one corner of the face.
                            double faceDx = localMidU * largestFace.XVector[0];
                            double faceDy = localMidU * largestFace.XVector[1];
                            double worldFaceDx = faceDx * dirX - faceDy * dirY;
                            double worldFaceDy = faceDx * dirY + faceDy * dirX;

                            cx = xf[3] + worldFaceDx;
                            cy = xf[7] + worldFaceDy;

                            double uLen = largestFace.Envelope[2] - largestFace.Envelope[0];
                            double vLen = largestFace.Envelope[3] - largestFace.Envelope[1];
                            if (Math.Abs(largestFace.YVector[2]) > 0.5)
                            { wallLength = uLen; dz = vLen; }
                            else
                            { wallLength = vLen; dz = uLen; }
                        }

                        z0 = bbox[2];
                    }
                }
            }

            var solid = new GeoSolid
            {
                Position = [cx, cy, z0],
                RefDirection = [dirX, dirY, 0],
                ExtrusionDirection = [0, 0, 1],
                ProfileWidth = wallLength,
                ProfileDepth = wallWidth,
                ExtrusionHeight = dz,
            };

            if (elem.Geometry?.ReadFaces != null)
            {
                var openings = new List<GeoOpening>();
                foreach (var face in elem.Geometry.ReadFaces)
                {
                    if (face.InnerVertices == null || face.InnerVertices.Count == 0) continue;

                    // Only faces perpendicular to wall thickness direction
                    double normalComp;
                    if (hasWorldDir)
                    {
                        // Perpendicular to wall direction = (-dirY, dirX)
                        normalComp = Math.Abs(face.Normal[0] * (-dirY) + face.Normal[1] * dirX);
                    }
                    else
                    {
                        normalComp = wallAlongX ? Math.Abs(face.Normal[1]) : Math.Abs(face.Normal[0]);
                    }
                    if (normalComp < 0.5) continue;

                    foreach (var innerVerts in face.InnerVertices)
                    {
                        if (innerVerts.Count < 4) continue;

                        double[] v0 = innerVerts[0], v1 = innerVerts[1], v3 = innerVerts[3];

                        double openWidth = Math.Sqrt(
                            (v1[0] - v0[0]) * (v1[0] - v0[0]) +
                            (v1[1] - v0[1]) * (v1[1] - v0[1]) +
                            (v1[2] - v0[2]) * (v1[2] - v0[2]));
                        double openHeight = Math.Sqrt(
                            (v3[0] - v0[0]) * (v3[0] - v0[0]) +
                            (v3[1] - v0[1]) * (v3[1] - v0[1]) +
                            (v3[2] - v0[2]) * (v3[2] - v0[2]));

                        if (openWidth < 0.01 || openHeight < 0.01) continue;

                        // Opening center in world coords
                        double wcx = (innerVerts[0][0] + innerVerts[1][0] + innerVerts[2][0] + innerVerts[3][0]) / 4;
                        double wcy = (innerVerts[0][1] + innerVerts[1][1] + innerVerts[2][1] + innerVerts[3][1]) / 4;
                        double wcz = (innerVerts[0][2] + innerVerts[1][2] + innerVerts[2][2] + innerVerts[3][2]) / 4;

                        double localX = (wcx - cx) * dirX + (wcy - cy) * dirY;
                        double localZ = wcz - z0;

                        bool dup = false;
                        foreach (var existing in openings)
                        {
                            if (Math.Abs(existing.Position[0] - localX) < 0.05
                                && Math.Abs(existing.Position[2] - localZ) < 0.05)
                            {
                                dup = true;
                                break;
                            }
                        }
                        if (dup) continue;

                        openings.Add(new GeoOpening
                        {
                            Position = [localX, 0, localZ],
                            Width = openWidth,
                            Height = openHeight,
                        });
                    }
                }

                if (openings.Count > 0)
                    solid.Openings = openings;
            }

            elem.Geometry ??= new GeometryData();
            elem.Geometry.Solids = [solid];
        }
    }

    /// <summary>
    /// UniqueId of an element from an external dump's episode index ({episodeGUID}-{elemId:x8}); null otherwise.
    /// <see cref="ApplyExportIds"/> later sets the UniqueId of every element whose ElemRec history and episode are read
    /// exactly. An element without them has no UniqueId: its creation episode is not in the file, and any other episode
    /// GUID gives a wrong id.
    /// </summary>
    internal static string? BuildUniqueId(uint elemId, ParsingState state)
    {
        if (state.EpisodeGuids.Count > 0
            && state.ElemEpisodeNumbers.TryGetValue(elemId, out int episodeNum)
            && episodeNum >= 0 && episodeNum < state.EpisodeGuids.Count)
        {
            var episodeGuid = state.EpisodeGuids[episodeNum];
            if (!string.IsNullOrEmpty(episodeGuid))
                return $"{episodeGuid}-{elemId:x8}";
        }

        return null;
    }


    // The field and GUID maps are complete before building elements in parallel. Share the
    // immutable metadata, not the Parameter or its publicly editable Definition.
    internal static Dictionary<uint, Parameter.DefinitionData> ReaderParameterDefinitions(ParsingState state)
    {
        var definitions = new Dictionary<uint, Parameter.DefinitionData>(state.ForgeParamDefs.Count);
        foreach (uint id in state.ForgeParamDefs.Keys) definitions.Add(id, ReadDefinition(id, state));
        foreach (var (id, guid) in state.ParamDefGuids)
            if (!definitions.ContainsKey(id)) definitions.Add(id, new((int)id, null, guid: guid));
        return definitions;
    }

    private static Parameter.DefinitionData ReadDefinition(uint id, ParsingState state)
    {
        var (forgeId, name) = state.ForgeParamDefs.GetValueOrDefault(id);
        Guid? guid = state.ParamDefGuids.TryGetValue(id, out var stored) ? stored : BipHelpers.ParseGuidFromForgeId(forgeId);
        return new((int)id, name, guid: guid, forgeId: forgeId);
    }

    private static Parameter.DefinitionData DefinitionOf(uint id, ParsingState state) =>
        state.ReaderParameterDefinitions?.TryGetValue(id, out var definition) == true
            ? definition : ReadDefinition(id, state);

    /// <summary>In a file read by its own schema a positive key is a parameter only when it names a parameter element: the keys a
    /// scan finds beside a string (control bytes, a neighbour's id) name no element and are not parameters. A file read by the
    /// walk, or one whose element classes are not indexed, keeps every key.</summary>
    internal static bool IsStoredParameterKey(uint id, ParsingState state) =>
        !state.ReadsOwnLayout || state.OwnedElementClassRoots.Count == 0 || state.IsParameterElement(id);

    private static Parameter CreateUserParameter(uint id, ParsingState state) =>
        new(DefinitionOf(id, state)) { Id = (int)id };

    private static void AddBodyBipParams(Element elem, ElementRecord rec, uint elemId, ParsingState state, HashSet<int> seenIds)
    {
        if (rec.BipParams.Count == 0) return;
        foreach (var b in rec.BipParams)
        {
            if (b.BipId == 0 || b.BipId > 0 && !IsStoredParameterKey((uint)b.BipId, state) || !seenIds.Add(b.BipId)) continue;
            var param = b.BipId < 0 ? BipHelpers.MakeBipParam(b.BipId, b.BipName, null, null)
                : CreateUserParameter((uint)b.BipId, state);

            if (b.BipId < 0)
            {
                bool resolvedStored = false;
                if (param.StorageType == StorageType.Double
                    && state.TryReadBipDoubles(elemId, out var bipDoubleVals)
                    && bipDoubleVals.TryGetValue(b.BipId, out double dv))
                { param.Value = dv; resolvedStored = true; }
                else if ((param.StorageType == StorageType.ElementId || param.StorageType == StorageType.Integer)
                    && state.TryReadBipInts(elemId, out var bipIntVals)
                    && bipIntVals.TryGetValue(b.BipId, out int iv))
                { param.Value = iv; resolvedStored = true; }
                else if (param.StorageType == StorageType.None
                    && state.TryReadBipDoubles(elemId, out var bipDblFallback)
                    && bipDblFallback.TryGetValue(b.BipId, out double dvFallback))
                {
                    param.StorageType = StorageType.Double;
                    param.Value = dvFallback;
                    resolvedStored = true;
                }
                else
                {
                    // A record names another element it refers to without saying the value is inherited, so what that element
                    // stores is not this element's own: only the body's value is taken.
                    param.Value = b.Value is int value ? Parameter.BoxParsedValue(value) : null;
                }
                if (!resolvedStored
                    && (param.Value == null
                        || param.StorageType == StorageType.None
                        || (b.Value == -1 && (param.StorageType != StorageType.Integer || b.BipId is >= -1019017 and <= -1019012))))
                    param.HasNoRevitValue = true;
            }
            else
            {
                param.IsReadOnly = !rec.IsWritable(b.BipId);
                if (state.TryReadBipDoubles(elemId, out var userDblVals)
                    && userDblVals.TryGetValue(b.BipId, out double userDbl))
                { param.StorageType = StorageType.Double; param.Value = userDbl; }
                else if (state.TryReadParamStrings(elemId, out var paramStrMap)
                    && paramStrMap.TryGetValue((uint)b.BipId, out string? strVal))
                { param.StorageType = StorageType.String; param.Value = strVal; }
                else
                {
                    param.StorageType = b.Value.HasValue ? StorageType.Integer : StorageType.None;
                    param.Value = b.Value is int value ? Parameter.BoxParsedValue(value) : null;
                    if (!b.Value.HasValue || b.Value.Value == -1) param.HasNoRevitValue = true;
                }
            }
            elem.Parameters.Add(param);
        }
    }

    private static void AddUserParams(Element elem, ElementRecord rec, uint elemId, ParsingState state, HashSet<int> existingIds)
    {
        if (!state.TryReadParamStrings(elemId, out var paramStrMap)) return;
        foreach (var (paramDefId, strVal) in paramStrMap)
        {
            if (!IsStoredParameterKey(paramDefId, state)) continue;
            if (!existingIds.Add((int)paramDefId)) continue;
            var parameter = CreateUserParameter(paramDefId, state);
            parameter.StorageType = StorageType.String;
            parameter.Value = strVal;
            parameter.IsReadOnly = !rec.IsWritable((int)paramDefId);
            elem.Parameters.Add(parameter);
        }
    }

    internal static void AddBipDoubles(Element elem, uint elemId, ParsingState state, HashSet<int> existing)
    {
        if (!state.TryReadBipDoubles(elemId, out var bipDblMap)) return;
        foreach (var (bipKey, bipVal) in bipDblMap)
        {
            // the scan of a block can take other bytes for a key: a parameter that holds an element has no number
            if (state.ReadsOwnLayout && ApiParameterDefinitions.TryGetStorage(bipKey, out var apiStorage)
                && apiStorage == StorageType.ElementId) continue;
            if (!existing.Add(bipKey)) continue;
            if (bipKey < 0)
            {
                BipNames.Lookup.TryGetValue(bipKey, out string? bipName);
                elem.Parameters.Add(BipHelpers.MakeBipParam(bipKey, bipName, StorageType.Double, bipVal));
            }
            else
            {
                var parameter = CreateUserParameter((uint)bipKey, state);
                parameter.StorageType = StorageType.Double;
                parameter.Value = Parameter.BoxParsedValue(bipVal);
                elem.Parameters.Add(parameter);
            }
        }
    }

    private static void AddBipInts(Element elem, uint elemId, ParsingState state, HashSet<int> existing)
    {
        if (!state.TryReadBipInts(elemId, out var bipIntMap)) return;
        foreach (var (bipKey, bipVal) in bipIntMap)
        {
            if (!existing.Add(bipKey)) continue;
            if (bipKey < 0)
            {
                BipNames.Lookup.TryGetValue(bipKey, out string? bipName);
                elem.Parameters.Add(BipHelpers.MakeBipParam(bipKey, bipName, null, bipVal));
            }
            else
            {
                var parameter = CreateUserParameter((uint)bipKey, state);
                parameter.StorageType = StorageType.Integer;
                parameter.Value = Parameter.BoxParsedValue(bipVal);
                elem.Parameters.Add(parameter);
            }
        }
    }

    private static void AddBaseFields(Element elem, uint elemId, ParsingState state, HashSet<int> existing)
    {
        if (!state.ElemBaseFields.TryGetValue(elemId, out var bf)) return;
        if (bf.AssocLevelId != -1 && existing.Add(-1001952))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1001952, "LEVEL_PARAM", StorageType.ElementId, bf.AssocLevelId));
        if (existing.Add(-1002051))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1002051, "ELEM_FAMILY_PARAM", StorageType.ElementId, bf.FamId));
        if (bf.CreatedPhaseId > 0 && existing.Add(-1012100))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1012100, "PHASE_CREATED", StorageType.ElementId, bf.CreatedPhaseId));
        if (bf.DemolishedPhaseId > 0 && existing.Add(-1012101))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1012101, "PHASE_DEMOLISHED", StorageType.ElementId, bf.DemolishedPhaseId));
        // In a file read by its own schema the fields are found by a pattern of the block: an option that is no element of the file
        // is not one, and the element is in the main model.
        int designOption = state.ReadsOwnLayout && bf.BaseDesignOptionId >= 0 && !state.ElemTable.ContainsKey((uint)bf.BaseDesignOptionId)
            ? -1 : bf.BaseDesignOptionId;
        if (existing.Add(-1013201))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1013201, "DESIGN_OPTION_ID", StorageType.ElementId, designOption));
    }

    /// <summary>
    /// Add computed params from element fields: ELEM_TYPE_PARAM, ELEM_CATEGORY_PARAM,
    /// SYMBOL_ID_PARAM, etc. These parameters exist in Revit but are computed at runtime from
    /// element properties.
    /// </summary>
    private static void AddComputedElementParams(Element elem, HashSet<int> existing)
    {
        // ElemTable contains no type link. ELEM_TYPE_PARAM / ELEM_FAMILY_AND_TYPE_PARAM /
        // SYMBOL_ID_PARAM / ELEM_FAMILY_PARAM must reference real type/family elements (id >
        // 100000).

        // PHASE_CREATED (-1012100), PHASE_DEMOLISHED (-1012101) - defaults if not set
        if (!existing.Contains(-1012101))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1012101, "PHASE_DEMOLISHED", StorageType.ElementId, -1, hasNoRevitValue: true));

        // DESIGN_OPTION_ID (-1013201) - default -1 (main model)
        if (!existing.Contains(-1013201))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1013201, "DESIGN_OPTION_ID", StorageType.ElementId, -1, hasNoRevitValue: true));

        if (!existing.Contains(-1140362) && elem.CategoryId.HasValue)
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1140362, "ELEM_CATEGORY_PARAM", StorageType.ElementId, elem.CategoryId.Value, hasNoRevitValue: elem.CategoryId.Value == -1));

        if (!existing.Contains(-1140363) && elem.CategoryId.HasValue)
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1140363, "ELEM_CATEGORY_PARAM_MT", StorageType.ElementId, elem.CategoryId.Value, hasNoRevitValue: elem.CategoryId.Value == -1));

        if (!existing.Contains(-1152385))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1152385, "ALL_MODEL_IMAGE", StorageType.ElementId, -1, hasNoRevitValue: true));

        // Wall-specific default BIPs
        bool isWall = elem.CategoryId == -2000011;
        if (isWall)
        {
            if (!existing.Contains(-1001107))
            {
                var levelParam = elem.ParameterById(-1001952);
                if (levelParam?.Value is int levelId && levelId > 0)
                    elem.Parameters.Add(BipHelpers.MakeBipParam(-1001107, "WALL_BASE_CONSTRAINT", StorageType.ElementId, levelId));
            }
            if (!existing.Contains(-1001117))
                elem.Parameters.Add(BipHelpers.MakeBipParam(-1001117, "WALL_TOP_IS_ATTACHED", StorageType.Integer, 0));
            if (!existing.Contains(-1001118))
                elem.Parameters.Add(BipHelpers.MakeBipParam(-1001118, "WALL_BOTTOM_IS_ATTACHED", StorageType.Integer, 0));
        }

        if (!existing.Contains(-1001552))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1001552, "STRUCTURAL_ANALYTICAL_MODEL", StorageType.Integer, 0, hasNoRevitValue: true));

        if (!existing.Contains(-1001713))
            elem.Parameters.Add(BipHelpers.MakeBipParam(-1001713, "RELATED_TO_MASS", StorageType.Integer, 0, hasNoRevitValue: true));
    }

    /// <summary>
    /// Approximate face-derived centreline for host search when no serialized curve is available.
    /// </summary>
    private static void BuildLocationFromTailLine(Element elem, uint elemId, ParsingState state)
    {
        // Walls only, and only when the wall has extracted face geometry: synthesize the centreline
        // from the LARGEST VERTICAL face (world coords): direction = the face's in-plane axis,
        // extent = outer vertices projected on it.
        if (elem.CategoryId != -2000011 || elem.Geometry?.ReadFaces is not { Count: > 0 } faces) return;

        double widFt = 0;
        foreach (var p in elem.Parameters)
            if (p.Id == -1001000 && p.Value is double wv && wv > 0.001 && wv < 50) { widFt = wv; break; }
        if (widFt <= 0) return;

        Model.GeoFace? best = null;
        double bestArea = 0;
        foreach (var f in faces)
        {
            if (f.OuterVertices is not { Count: >= 3 } vs) continue;
            double nz = Math.Abs(f.Normal[2]);
            double nl = Math.Sqrt(f.Normal[0] * f.Normal[0] + f.Normal[1] * f.Normal[1] + f.Normal[2] * f.Normal[2]);
            if (nl < 0.5 || nz / nl > 0.3) continue; // want a vertical face
            double a = f.Area ?? 0;
            if (!double.IsFinite(a) || a <= 0)
            {
                // rough area from vertex spread
                a = vs.Count;
            }
            bool corrupt = false;
            foreach (var v in vs)
                if (v.Length < 3 || !double.IsFinite(v[0]) || Math.Abs(v[0]) > 1e6
                    || !double.IsFinite(v[1]) || Math.Abs(v[1]) > 1e6
                    || !double.IsFinite(v[2]) || Math.Abs(v[2]) > 1e6) { corrupt = true; break; }
            if (corrupt) continue;
            if (a > bestArea) { bestArea = a; best = f; }
        }
        if (best == null) return;

        // In-plane horizontal direction: normal x Z (guaranteed horizontal, in the face plane).
        double ux = best.Normal[1], uy = -best.Normal[0];
        double ul = Math.Sqrt(ux * ux + uy * uy);
        if (ul < 1e-6) return;
        ux /= ul; uy /= ul;

        var vs2 = best.OuterVertices!;
        double t0 = double.MaxValue, t1 = double.MinValue, zMin = double.MaxValue;
        foreach (var v in vs2)
        {
            double t = v[0] * ux + v[1] * uy;
            if (t < t0) t0 = t;
            if (t > t1) t1 = t;
            if (v[2] < zMin) zMin = v[2];
        }
        if (t1 - t0 < 0.05) return;
        // Reject wrong-face picks (end caps, opening reveals): the axis extent must cover most of
        // the element's plan footprint.
        if (elem.BoundingBox is { Length: >= 6 } bbC)
        {
            double planMax = Math.Max(bbC[3] - bbC[0], bbC[4] - bbC[1]);
            if (planMax > 0.1 && (t1 - t0) < 0.7 * planMax) return;
        }

        // Face plane point -> midline: shift half width along the horizontal normal, towards the
        // element bbox centre when known.
        double nx = best.Normal[0], ny = best.Normal[1];
        double nh = Math.Sqrt(nx * nx + ny * ny);
        if (nh < 1e-6) return;
        nx /= nh; ny /= nh;
        double px = vs2[0][0], py = vs2[0][1];
        double sgn = 1;
        if (GeometryBox(elem) is { Length: >= 6 } bb)
        {
            double cx = (bb[0] + bb[3]) / 2, cy = (bb[1] + bb[4]) / 2;
            sgn = ((cx - px) * nx + (cy - py) * ny) >= 0 ? 1 : -1;
        }
        double mx = px + sgn * nx * widFt / 2, my = py + sgn * ny * widFt / 2;
        // project midline point onto the u axis to anchor start/end
        double tm = mx * ux + my * uy;
        double sx = mx + (t0 - tm) * ux, sy = my + (t0 - tm) * uy;
        double ex = mx + (t1 - tm) * ux, ey = my + (t1 - tm) * uy;

        elem.Location = new LocationCurve
        {
            // "LineSynth": face-derived approximation (midline can be off by up to the wall width
            // when the shift sign is ambiguous) - good enough for door-host search/orientation, NOT
            // used for the wall's own IFC geometry.
            CurveType = "LineSynth",
            StartPoint = [sx, sy, zMin],
            EndPoint = [ex, ey, zMin],
            Direction = [ux, uy, 0],
            Length = t1 - t0,
        };
    }

    /// <summary>
    /// Build LocationCurve from CurveDriver candidates. Multiple GLine matches may exist in the
    /// 0xFFFF block - some in local coords, some in world. Revit wall location curves lie in the
    /// wall's base plane.
    /// </summary>
    private static void BuildLocationCurve(Element elem, uint elemId, ParsingState state)
    {
        state.CurveDriverCandidates.TryGetValue(elemId, out var candidates);
        if ((candidates == null || candidates.Count == 0) && state.StaleCopiesRemoved
            && state.ExactCurveDrivers.TryGetValue(elemId, out var exactCandidates))
            candidates = exactCandidates;
        CurveDriverData? ownLine = state.OwnWallLocationLines.GetValueOrDefault(elemId);
        if ((candidates == null || candidates.Count == 0) && ownLine == null)
        {
            BuildLocationFromTailLine(elem, elemId, state);
            return;
        }

        // The direction of the first face chooses between candidates: without them the block is not read for it.
        double[]? worldDir = null;
        if (candidates is { Count: > 0 } && state.GrepBlocks.TryGetValue(elemId, out var grep) && grep.Faces.Count > 0)
        {
            worldDir = grep.Faces[0].XVector;
        }

        CurveDriverData cd = candidates is { Count: > 0 }
            ? SelectWallLocationCurveCandidate(candidates, worldDir) : ownLine!;

        SetLocationCurve(elem, cd, state.Directions);
    }

    internal static void SetLocationCurve(Element elem, CurveDriverData cd, DirectionVector.Pool directions)
    {
        var loc = new LocationCurve();

        if (!cd.IsArc)
        {
            loc.CurveType = "Line";

            double sx = cd.OriginPoint[0] + cd.EndParams[0] * cd.DirectionVector[0];
            double sy = cd.OriginPoint[1] + cd.EndParams[0] * cd.DirectionVector[1];
            double sz = cd.OriginPoint[2] + cd.EndParams[0] * cd.DirectionVector[2];
            double ex = cd.OriginPoint[0] + cd.EndParams[1] * cd.DirectionVector[0];
            double ey = cd.OriginPoint[1] + cd.EndParams[1] * cd.DirectionVector[1];
            double ez = cd.OriginPoint[2] + cd.EndParams[1] * cd.DirectionVector[2];

            loc.StartPoint = [sx, sy, sz];
            loc.EndPoint = [ex, ey, ez];
            loc.Direction = directions.Share(cd.DirectionVector[0], cd.DirectionVector[1], cd.DirectionVector[2]);
            loc.DriverOrigin = cd.OriginPoint; loc.DriverDirection = cd.DirectionVector; loc.DriverEndParams = cd.EndParams;

            double dx = ex - sx, dy = ey - sy, dz = ez - sz;
            loc.Length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        else
        {
            loc.CurveType = "Arc";

            double cx = cd.CenterPoint![0], cy = cd.CenterPoint[1], cz = cd.CenterPoint[2];
            loc.ArcCenter = [cx, cy, cz];
            loc.ArcRadius = cd.Radius;

            // P(t) = Center + R * (cos(t) * XDir + sin(t) * YDir)
            double t0 = cd.EndParams[0], t1 = cd.EndParams[1];
            double xdx = cd.XDirection![0], xdy = cd.XDirection[1], xdz = cd.XDirection[2];
            double ydx = cd.YDirection![0], ydy = cd.YDirection[1], ydz = cd.YDirection[2];
            loc.ArcXDirection = [xdx, xdy, xdz];
            loc.ArcYDirection = [ydx, ydy, ydz];
            loc.ArcStartParameter = t0;
            loc.ArcEndParameter = t1;
            double r = cd.Radius;

            loc.StartPoint = [
                cx + r * (Math.Cos(t0) * xdx + Math.Sin(t0) * ydx),
                cy + r * (Math.Cos(t0) * xdy + Math.Sin(t0) * ydy),
                cz + r * (Math.Cos(t0) * xdz + Math.Sin(t0) * ydz),
            ];
            loc.EndPoint = [
                cx + r * (Math.Cos(t1) * xdx + Math.Sin(t1) * ydx),
                cy + r * (Math.Cos(t1) * xdy + Math.Sin(t1) * ydy),
                cz + r * (Math.Cos(t1) * xdz + Math.Sin(t1) * ydz),
            ];

            loc.Length = r * Math.Abs(t1 - t0);
        }

        elem.Location = loc;
    }

    internal static CurveDriverData SelectWallLocationCurveCandidate(
        IReadOnlyList<CurveDriverData> candidates, double[]? worldDirection)
    {
        if (candidates.Count == 0)
            throw new ArgumentException("At least one CurveDriver candidate is required.", nameof(candidates));

        static double VerticalComponent(CurveDriverData candidate)
        {
            if (!candidate.IsArc)
                return Math.Abs(candidate.DirectionVector[2]);

            if (candidate.XDirection == null || candidate.YDirection == null)
                return double.PositiveInfinity;

            return Math.Max(Math.Abs(candidate.XDirection[2]), Math.Abs(candidate.YDirection[2]));
        }

        double minimumVerticalComponent = candidates.Min(VerticalComponent);
        var planarCandidates = candidates
            .Where(candidate => VerticalComponent(candidate) == minimumVerticalComponent)
            .ToList();

        var arcs = planarCandidates.Where(candidate => candidate.IsArc).ToList();
        var compatibleCandidates = arcs.Count > 0 ? arcs : planarCandidates;
        if (compatibleCandidates.Count == 1 || worldDirection == null)
            return compatibleCandidates[0];

        CurveDriverData selected = compatibleCandidates[0];
        double bestScore = double.NegativeInfinity;
        foreach (var candidate in compatibleCandidates)
        {
            double[] direction = candidate.IsArc
                ? candidate.XDirection!
                : candidate.DirectionVector;
            double score = Math.Abs(
                direction[0] * worldDirection[0]
                + direction[1] * worldDirection[1]
                + direction[2] * worldDirection[2]);
            if (score > bestScore)
            {
                bestScore = score;
                selected = candidate;
            }
        }

        return selected;
    }

    private static void BuildInstanceTransform(Element elem, uint elemId, ParsingState state)
    {
        if (!state.FamilyInstanceTransforms.TryGetValue(elemId, out var fi)) return;

        // A scene read only reads the axes, and most instances repeat a few turns.
        double[] Axis(int column)
        {
            double[] axis = [fi.Trf[column], fi.Trf[column + 3], fi.Trf[column + 6]];
            return state.SceneOnly ? state.Vectors.Share(axis) : axis;
        }

        elem.Transform = new InstanceTransform
        {
            Origin = [fi.Trf[9], fi.Trf[10], fi.Trf[11]],
            // Trf[0..8] is stored row-major: Trf[0..2] = row 0 = (Xx, Yx, Zx). Basis vectors are
            // the COLUMNS, so stride by 3.
            BasisX = Axis(0),
            BasisY = Axis(1),
            BasisZ = Axis(2),
            SymbolId = fi.SymbolId,
        };
    }
}
