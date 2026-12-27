using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>The ids of the group templates: the instance that defines a group, and its members.</summary>
    internal static HashSet<int> GroupTemplateIds(ParsingState state)
    {
        var templateIds = new HashSet<int>();
        foreach (int defining in state.NativeParams.DefiningGroupInstances())
        {
            templateIds.Add(defining);
            if (state.GroupMembers.TryGetValue((uint)defining, out var templateMembers))
                foreach (int member in templateMembers) templateIds.Add(member);
        }
        return templateIds;
    }

    /// <summary>The owners of geometry blocks that a mesh extraction never draws as elements, whatever the finalization finds
    /// later (see ElementMeshes.DrawableElements): the content of the document of a loaded family, a group template, and, when
    /// the element table is exact, an owner outside it (a record found outside the table, or a definition that is a block
    /// alone).</summary>
    internal static HashSet<uint> OwnersNeverDrawn(ParsingState state, bool elemTableIsExact)
    {
        var owners = new HashSet<uint>();
        if (state.FamilyDocumentElements is { } familyContent) owners.UnionWith(familyContent.Keys);
        foreach (int id in GroupTemplateIds(state))
            if (id > 0) owners.Add((uint)id);
        if (elemTableIsExact)
            foreach (uint owner in state.GrepBlocks.Keys)
                if (!state.ElemTable.ContainsKey(owner)) owners.Add(owner);
        return owners;
    }

    /// <summary>The symbols that an element which may be drawn places whole at its own top level: every symbol its block or its
    /// placement record names, but for a placement that <see cref="BuildPlacedSymbolGeometry"/> replaces by the box of the
    /// symbol. A mesh extraction reads the faces of a symbol element only for such a placement: it asks for the symbols of the
    /// elements it draws, and an element with a boxed symbol is drawn from its own faces.</summary>
    internal static HashSet<int> SymbolsPlacedWhole(ParsingState state, HashSet<uint> neverDrawn)
    {
        var placed = new HashSet<int>();
        void Place(int symbolId, double[] transform)
        {
            if (symbolId <= 0) return;
            bool box = state.GrepBlocks.PlacementOf((uint)symbolId) is { FaceCount: > ScaledComponentFaceBudget }
                && IsRescaledPlacement(transform);
            if (!box) placed.Add(symbolId);
        }
        foreach (uint owner in state.GrepBlocks.Keys)
        {
            if (neverDrawn.Contains(owner) || state.GrepBlocks.PlacementOf(owner) is not { } block) continue;
            if (block.SymbolElemId > 0) Place(block.SymbolElemId, block.InstanceTransform ?? []);
            foreach (var instance in block.Instances) Place(instance.SymbolElemId, instance.Transform);
        }
        foreach (var (owner, placement) in state.FamilyInstanceTransforms)
            if (!neverDrawn.Contains(owner)) Place(placement.SymbolId, placement.Trf);
        // The geometry of a computed symbol is built by a placement of its own.
        foreach (var computed in state.ComputedFamilySymbols.Values)
            if (computed.Symbol is { SymbolId: > 0 } symbol) placed.Add(symbol.SymbolId);
        return placed;
    }

    /// <summary>The symbols whose faces a placement reads: every symbol <see cref="BuildPlacedSymbolGeometry"/> is called with
    /// and does not replace by its box, from the placements of every block, of every placement record and of every computed
    /// symbol, through the symbols those place in their turn. It walks as that method walks: the same composition of the
    /// transforms, the same test of the box, the same stop at a symbol that places itself. It follows the placements of the
    /// Fine level, the one the build of the elements places; the measures at the other detail levels place those of their own
    /// (the reader asks for no block to give up its faces when it takes them).</summary>
    /// <param name="decoded">A block that is decoded and not stored yet, with its owner: the walk reads it as the block of
    /// that owner.</param>
    internal static HashSet<int> SymbolsReadByPlacements(ParsingState state, (int Owner, GRepData Block)? decoded = null)
    {
        var read = new HashSet<int>();
        var path = new HashSet<int>();
        void Walk(int symbolId, double[] transform)
        {
            if (symbolId <= 0 || transform.Length < 12 || !path.Add(symbolId)) return;
            var placement = decoded is { } one && one.Owner == symbolId
                ? new GRepBlockStore.PlacementInfo(one.Block) : state.GrepBlocks.PlacementOf((uint)symbolId);
            if (placement is { } symbol && !(symbol.FaceCount > ScaledComponentFaceBudget && IsRescaledPlacement(transform)))
            {
                read.Add(symbolId);
                foreach (var child in symbol.Instances) Walk(child.SymbolElemId, ComposeTransforms(transform, child.Transform));
            }
            path.Remove(symbolId);
        }
        foreach (uint owner in state.GrepBlocks.Keys)
            foreach (var instance in state.GrepBlocks.Instances(owner)) Walk(instance.SymbolElemId, instance.Transform);
        foreach (var placement in state.FamilyInstanceTransforms.Values) Walk(placement.SymbolId, placement.Trf);
        foreach (var computed in state.ComputedFamilySymbols.Values)
            if (computed.Symbol is { SymbolId: > 0 } symbol)
            {
                // the faces of the symbol are read before it is placed (see AttachComputedSymbolGeometry)
                read.Add(symbol.SymbolId);
                if (symbol.Transform is { } transform) Walk(symbol.SymbolId, transform);
            }
        return read;
    }

    /// <summary>The most frequent face material and graphics style of a block (the smaller id on a tie, -1 for none), which the
    /// box of a large symbol takes: from the faces, or from their summary while they are left to demand.</summary>
    internal static (int Material, int Style) MostFrequentMaterialAndStyle(GRepData block)
    {
        if (block.FacesOnDemand is { } left) return (left.Material, left.Style);
        static int MostFrequent(IEnumerable<int> values) => values.GroupBy(value => value)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
            .Select(group => group.Key).FirstOrDefault(-1);
        return (MostFrequent(block.Faces.Select(face => face.RenderStyleId ?? 0).Where(id => id > 0)),
            MostFrequent(block.Faces.Select(face => face.GeometryStyle).Where(id => id > 0)));
    }

    /// <summary>The materials and the graphics styles the faces name, each once, in the order the faces first name them: the
    /// material of a face before its graphics style.</summary>
    internal static IEnumerable<(bool IsStyle, int Id)> NamedByFaces(List<GRepFace> faces)
    {
        var seen = new HashSet<(bool, int)>();
        foreach (var face in faces)
        {
            if (face.RenderStyleId is > 0 and int material && seen.Add((false, material))) yield return (false, material);
            if (face.GeometryStyle > 0 && seen.Add((true, face.GeometryStyle))) yield return (true, face.GeometryStyle);
        }
    }

    /// <summary>The number of faces of a geometry, without building them when they are left to demand.</summary>
    private static int FaceCountOf(GeometryData? geometry) => geometry == null ? 0 : geometry.FacesOnDemand?.Count ?? geometry.Faces.Count;

    /// <summary>The geometry of the block of an element: the one made when the block gave up its faces, or the one built from
    /// the block now.</summary>
    internal static GeometryData? OwnGeometry(uint elemId, GRepData block, ParsingState state)
    {
        // A block that replaced the one the geometry was made from (the native body of a wall) has a geometry of its own.
        if (state.UndrawnFaces is not { } undrawn || !undrawn.Prebuilt.TryRemove(elemId, out var prebuilt) || !ReferenceEquals(prebuilt.Block, block))
            return BuildGeometryData(block, state.SeparateFacesWithDistinctOpenings, includeEdgesAndInstances: true, state.Placements, state.Vectors);
        Interlocked.Increment(ref undrawn.Left.Value);
        Interlocked.Add(ref undrawn.LeftFaces.Value, prebuilt.Geometry.FacesOnDemand?.Count ?? 0);
        return prebuilt.Geometry;
    }

    /// <summary>The categories whose faces the build of an element reads from its block: the quantities of a floor, a ceiling, a
    /// roof and a foundation (see <see cref="AddComputedBipsFromGeometry"/>).</summary>
    private static bool BuildReadsFacesOfTheBlock(int? categoryId) => categoryId is -2000032 or -2000038 or -2000035 or -2001300;

    /// <summary>The bytes of a block are kept in place of its faces only when they are fewer than this for each face: less than
    /// half of what the object of one face takes, its lists and vertices not counted. A block of a few faces and much else is
    /// larger than the faces it gives.</summary>
    internal const int UndrawnBlockBytesPerFace = 128;

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: chooses the blocks whose owner's faces nothing on the
    /// way to a scene reads, and copies their bytes while the streams they lie in are still held. The owner is never drawn, no
    /// element places it whole, and the block is faces alone: a block with placements of its own builds the faces of other
    /// blocks too. Every block forgets where its bytes were.</summary>
    /// <param name="leaveBlocks">Also drop the faces of a chosen block itself, here, when no placement reads them and the
    /// category the owner will have is not one whose faces the read measures: the geometry of the owner is built from the
    /// faces first and left to demand, and the block answers from a summary until one of its lists is read. A state that
    /// already holds the choice of a decode says so itself (UndrawnFaceSource.LeaveBlocks).</param>
    internal static ParsingState.UndrawnFaceSource ChooseUndrawnFaces(ParsingState state, bool elemTableIsExact,
        int bytesPerFace = UndrawnBlockBytesPerFace, bool leaveBlocks = false)
    {
        var chosen = state.UndrawnFaces ?? new ParsingState.UndrawnFaceSource { LeaveBlocks = leaveBlocks };
        leaveBlocks = chosen.LeaveBlocks;
        chosen.AtDecode = null;
        var neverDrawn = OwnersNeverDrawn(state, elemTableIsExact);
        // Only the placed faces ask for it while the elements are built.
        chosen.NeverDrawn = state.PlacedFaces != null ? neverDrawn : null;
        HashSet<int>? placedWhole = null;
        foreach (var (owner, block) in state.GrepBlocks.ResidentBlocks())
        {
            if (block.Source is not { } source) continue;
            block.Source = null;
            if (block.Faces.Count == 0 || block.Instances.Count > 0 || block.SymbolElemId != 0
                || !neverDrawn.Contains(owner) || owner > int.MaxValue)
                continue;
            placedWhole ??= SymbolsPlacedWhole(state, neverDrawn);
            if (placedWhole.Contains((int)owner)) continue;
            if (GRepParserV2.BlockLength(source.Data, source.Start, source.Size) >= (long)bytesPerFace * block.Faces.Count) continue;
            chosen.Blocks[owner] = (GRepParserV2.BlockBytes(source.Data, source.Start, source.Size), source.Size, block);
        }
        if (leaveBlocks && chosen.Blocks.Count > 0) LeaveBlocksToDemand(state, chosen);
        return chosen;
    }

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>, in the thread that has just decoded a block and before
    /// the block is stored: a large block of an owner that waits gives up its faces at once, as
    /// <see cref="LeaveBlocksToDemand"/> would make it when all blocks are decoded, so that the largest blocks of a model are
    /// not held together. An owner that waits (content of a family document, a record outside the element table) is never
    /// drawn, and its block is decoded only after the blocks that refer to it are stored: the placements read here are those
    /// of the blocks stored so far, and a placement that turns up in a later wave and reads the faces has the block decoded
    /// again. A definition that is a block alone and a group template are decoded with the blocks that place them, before
    /// any of those is stored: they wait for the choice made when all blocks are decoded. So does the own root of a wall,
    /// whose block that pass may replace. Nothing is stored while blocks are decoded side by side, so the state is only read
    /// here.</summary>
    /// <param name="onlyBlock">The block is the one its owner keeps: the first that decodes for an owner that has none. A
    /// collected block is that when it is the only one collected for its owner.</param>
    internal static void LeaveBlockAtDecode(ParsingState state, uint owner, GRepData block, byte[] data, int start, uint size, bool onlyBlock = false)
    {
        if (state.UndrawnFaces is not { AtDecode: { } rule } undrawn || owner > int.MaxValue
            || block.Faces.Count < rule.MinFaces || block.Faces.Count == 0 || block.Instances.Count > 0 || block.SymbolElemId != 0
            || block is not { Coarse: null, Medium: null }
            || !(onlyBlock || rule.Collected.GetValueOrDefault(owner) == 1) || state.GrepBlocks.ContainsKey(owner)
            || !(state.FamilyDocumentElements?.ContainsKey(owner) == true
                || state.Records.ContainsKey(owner) && !state.ElemTable.ContainsKey(owner))
            || state.OwnedElementClassRoots.TryGetValue(owner, out var root) && root.ClassId is 3524 or 361
            || GRepParserV2.BlockLength(data, start, size) >= (long)rule.BytesPerFace * block.Faces.Count
            || !block.Faces.All(face => face.Vertices is { Count: >= 3 })
            || NeedsTheFacesOfItsBlock(owner, state)
            || SymbolsReadByPlacements(state, ((int)owner, block)).Contains((int)owner))
            return;
        if (!LeaveBlockToDemand(state, undrawn, owner, block, GRepParserV2.BlockBytes(data, start, size), size)) return;
        block.Source = null;
        Interlocked.Increment(ref undrawn.BlocksLeftAtDecode.Value);
    }

    private static void LeaveBlocksToDemand(ParsingState state, ParsingState.UndrawnFaceSource chosen)
    {
        var read = SymbolsReadByPlacements(state);
        // A face without three vertices of its own is drawn from its envelope, and the geometry then holds lists of vertices
        // and edges that do not go with the faces: such a block keeps its faces.
        var owners = chosen.Blocks.Keys.Where(owner => !read.Contains((int)owner)
            && state.GrepBlocks[owner] is { Coarse: null, Medium: null } block
            && block.Faces.All(face => face.Vertices is { Count: >= 3 })
            && !NeedsTheFacesOfItsBlock(owner, state)).ToArray();
        // The blocks chosen are the largest of a model: their geometries are built side by side.
        Parallel.ForEach(owners, owner =>
            LeaveBlockToDemand(state, chosen, owner, state.GrepBlocks[owner], chosen.Blocks[owner].Bytes, chosen.Blocks[owner].Size));
    }

    /// <summary>Makes the geometry of the owner from the faces of the block and leaves it to demand, then makes the block give
    /// up its faces. False when the geometry the faces give is not faces alone: the block then keeps them.</summary>
    private static bool LeaveBlockToDemand(ParsingState state, ParsingState.UndrawnFaceSource chosen, uint owner, GRepData block, byte[] bytes, uint size)
    {
        // the candidates of a Light Source are read from the block when its element is built: a block that holds some stays whole
        if (block.LightSourceFaces is { Count: > 0 }) return false;
        var (material, style) = MostFrequentMaterialAndStyle(block);
        var summary = new GRepData.FaceSummary(block.Faces.Count, material, style, NamedByFaces(block.Faces).ToArray());
        // An owner that gets no element needs no geometry: only its block gives up its faces.
        if (IsBuilt(owner, state))
        {
            if (BuildGeometryData(block, state.SeparateFacesWithDistinctOpenings)
                is not { ExactMappedInstances: null, Instances: null, Vertices: null, Edges: null, Faces.Count: > 0 } geometry)
                return false;
            geometry.LeaveGeometryToDemand(FactsOf(geometry, geometry.Faces, measureShell: false),
                GeometryOf(bytes, size, state.ShareEqualVertices, state.FineCircularEdges, state.KeepSurfaces, state.SeparateFacesWithDistinctOpenings,
                    chosen.Rebuilt));
            chosen.Prebuilt[owner] = (geometry, block);
        }
        block.LeaveFacesToDemand(summary, BlockOf(bytes, size, state.ShareEqualVertices, state.FineCircularEdges, state.KeepSurfaces, chosen.BlocksDecodedAgain));
        Interlocked.Increment(ref chosen.BlocksLeft.Value);
        return true;
    }

    /// <summary>Before the blocks are decoded, when the owners that wait are known (the element table is exact and the family
    /// of every element has been read): lets the decode make a large block of such an owner give up its faces as soon as it
    /// is decoded.</summary>
    internal static void LeaveBlocksAtDecode(ParsingState state, int minFaces = ScaledComponentFaceBudget + 1, int bytesPerFace = UndrawnBlockBytesPerFace)
    {
        if (state.UndrawnFaces is not { } undrawn) return;
        var collected = new Dictionary<uint, int>();
        foreach (var pass in state.CollectedGReps ?? [])
            foreach (var job in pass)
                if (!job.IsFamilyCut) collected[job.Eid] = collected.GetValueOrDefault(job.Eid) + 1;
        undrawn.AtDecode = new(collected, minFaces, bytesPerFace);
    }

    /// <summary>Whether the reader builds an element for the owner: one outside the element table that has a record only
    /// where such records are built (<see cref="ParsingState.BuildsRecordsOutsideTheTable"/>).</summary>
    private static bool IsBuilt(uint owner, ParsingState state) =>
        state.BuildsRecordsOutsideTheTable || state.ElemTable.ContainsKey(owner) || !state.Records.ContainsKey(owner);

    /// <summary>Whether the build of the element of this owner, or the finalization after it, reads the faces: the element will
    /// have a category whose faces are measured (the category of its record, of its header, or the one its class gives it),
    /// or it has a placement record, whose symbol is placed into a geometry of fewer than three faces.</summary>
    private static bool NeedsTheFacesOfItsBlock(uint owner, ParsingState state)
    {
        if (state.FamilyInstanceTransforms.ContainsKey(owner)) return true;
        int? ofRecord = state.Records.TryGetValue(owner, out var record) ? record.CategoryId : null;
        int? ofHeader = state.HeaderCategories.GetValueOrDefault(owner);
        int? ofClass = CategoryOfClass((int)owner, ofHeader, state);
        return new[] { ofRecord, ofHeader, ofClass }.Any(category => FinalizationReadsFaces(category) || BuildReadsFacesOfTheBlock(category));
    }

    // A method of its own: the delegate holds its arguments and nothing else, so not the state of the read.
    private static Func<GRepData?> BlockOf(byte[] bytes, uint size, bool shareEqualVertices, bool fineCircularEdges, bool keepSurfaces,
        System.Runtime.CompilerServices.StrongBox<int> decodedAgain)
    {
        // The decode runs when the faces are asked for, after the file's own layout (if it is read by one) has gone out of scope.
        var reenter = TfBlockDeserializer.CaptureView();
        return () =>
        {
            using var view = reenter();
            Interlocked.Increment(ref decodedAgain.Value);
            return GRepParserV2.Parse(bytes, 0, size, shareEqualVertices: shareEqualVertices, fineCircularEdges: fineCircularEdges,
                keepSurfaces: keepSurfaces);
        };
    }

    /// <summary>What a reader on the way to a scene asks of faces that are not there (see GeometryData.FaceFacts).</summary>
    private static GeometryData.FaceFacts FactsOf(GeometryData geometry, List<GeoFace> faces, bool measureShell = true) => new(
        faces.Count, faces.Any(face => face.GeometryNode > 0),
        faces.All(ProductRules.IsUnfilledFace),
        measureShell ? SolidQuantities.OfSingleClosedShell(geometry) : null) { ShellMeasured = measureShell };

    /// <summary>The categories whose faces a finalization pass reads, whether the element is drawn or not: the solids and the
    /// axis of a wall, the area and the volume of a floor, of a curtain panel and of a mullion. An element of one of them
    /// keeps its faces. The category is the one the element was built with or the one its class will give it; an element
    /// that gets such a category from its type or from an element it refers to builds its faces again.</summary>
    private static bool FinalizationReadsFaces(int? categoryId) => categoryId is -2000011 or -2000032 or -2000170 or -2000171;

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: whether nothing on the way to a scene reads the faces
    /// of this element, whatever they are: it is never drawn, and no finalization pass measures it. A mesh extraction takes a
    /// symbol from the faces of its element only where they are the symbol placed whole.</summary>
    private static bool FacesAreNeverRead(Element elem, uint elemId, ParsingState state) =>
        state.UndrawnFaces?.NeverDrawn?.Contains(elemId) == true
        && !FinalizationReadsFaces(elem.CategoryId)
        && !FinalizationReadsFaces(CategoryOfClass(elem.Id, elem.NativeHeaderCategoryId, state));

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: an element that is never drawn, that no element
    /// places whole and whose geometry is the faces of its own block gives up those faces, and the lists of the block its
    /// geometry holds besides them. They are built again, the same, from the bytes of the block when one of them is read. The
    /// last step of the build of the element: the steps before it read the faces.</summary>
    private static void LeaveUndrawnFacesToDemand(Element elem, uint elemId, ParsingState state)
    {
        // The bytes are those of the block that was chosen: a block that has taken its place since keeps its faces.
        if (state.UndrawnFaces is not { } undrawn || !undrawn.Blocks.TryGetValue(elemId, out var block)
            || !state.GrepBlocks.TryGetValue(elemId, out var current) || !ReferenceEquals(current, block.Block)
            || FinalizationReadsFaces(elem.CategoryId)
            || FinalizationReadsFaces(CategoryOfClass(elem.Id, elem.NativeHeaderCategoryId, state))
            || elem.Geometry is not { ExactMappedInstances: null, Instances: null, Vertices: null, Edges: null } geometry
            || geometry.FacesOnDemand != null || geometry.Faces is not { Count: > 0 } faces)
            return;
        // The shell of a block of hundreds of thousands of faces is long to measure and nothing on the way to a scene asks for it.
        geometry.LeaveGeometryToDemand(FactsOf(geometry, faces, measureShell: false),
            GeometryOf(block.Bytes, block.Size, state.ShareEqualVertices, state.FineCircularEdges, state.KeepSurfaces,
                state.SeparateFacesWithDistinctOpenings, undrawn.Rebuilt));
        Interlocked.Increment(ref undrawn.Left.Value);
        Interlocked.Add(ref undrawn.LeftFaces.Value, faces.Count);
    }

    // A method of its own: the delegate holds its arguments and nothing else, so not the state of the read.
    private static Func<GeometryData?> GeometryOf(byte[] bytes, uint size, bool shareEqualVertices, bool fineCircularEdges,
        bool keepSurfaces, bool separateFacesWithDistinctOpenings,
        System.Runtime.CompilerServices.StrongBox<int> rebuilt)
    {
        // The decode runs when the faces are asked for, after the file's own layout (if it is read by one) has gone out of scope.
        var reenter = TfBlockDeserializer.CaptureView();
        return () =>
        {
            using var view = reenter();
            Interlocked.Increment(ref rebuilt.Value);
            return GRepParserV2.Parse(bytes, 0, size, shareEqualVertices: shareEqualVertices, fineCircularEdges: fineCircularEdges,
                keepSurfaces: keepSurfaces) is { } block
                ? BuildGeometryData(block, separateFacesWithDistinctOpenings) : null;
        };
    }

    /// <summary>After the finalization: how many of the geometries left to demand a pass of the read itself built again.</summary>
    internal static void ReportUndrawnFacesBuiltAgain(ParsingState state, TextWriter? diag)
    {
        if (state.UndrawnFaces is { } undrawn)
            diag?.WriteLine($"Faces of elements that are never drawn built again by the read: {undrawn.Rebuilt.Value} elements; "
                + $"blocks decoded again: {undrawn.BlocksDecodedAgain.Value}");
        if (state.PlacedFaces is { } placed)
            diag?.WriteLine($"Placed faces left to demand though clipped, by elements that are never drawn: {placed.LeftClipped.Value}; "
                + $"placed faces built again by the read: {placed.Rebuilt.Value}");
    }
}
