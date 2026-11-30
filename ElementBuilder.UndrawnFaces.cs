using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>The ids of the group templates: the instance that defines a group, and its members.</summary>
    internal static HashSet<int> GroupTemplateIds(ParsingState state)
    {
        var templateIds = new HashSet<int>();
        foreach (var native in state.NativeParams.Values)
            if (native.Fields.TryGetValue("1333:m_definingGroupInstId", out int defining) && defining > 0)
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
            bool box = state.GrepBlocks.TryGetValue((uint)symbolId, out var symbol)
                && symbol.Faces.Count > ScaledComponentFaceBudget && IsRescaledPlacement(transform);
            if (!box) placed.Add(symbolId);
        }
        foreach (var (owner, block) in state.GrepBlocks)
        {
            if (neverDrawn.Contains(owner)) continue;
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

    /// <summary>The bytes of a block are kept in place of its faces only when they are fewer than this for each face: less than
    /// half of what the object of one face takes, its lists and vertices not counted. A block of a few faces and much else is
    /// larger than the faces it gives.</summary>
    internal const int UndrawnBlockBytesPerFace = 128;

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: chooses the blocks whose owner's faces nothing on the
    /// way to a scene reads, and copies their bytes while the streams they lie in are still held. The owner is never drawn, no
    /// element places it whole, and the block is faces alone: a block with placements of its own builds the faces of other
    /// blocks too. Every block forgets where its bytes were.</summary>
    internal static ParsingState.UndrawnFaceSource ChooseUndrawnFaces(ParsingState state, bool elemTableIsExact,
        int bytesPerFace = UndrawnBlockBytesPerFace)
    {
        var chosen = new ParsingState.UndrawnFaceSource();
        var neverDrawn = OwnersNeverDrawn(state, elemTableIsExact);
        var placedWhole = neverDrawn.Count == 0 ? null : SymbolsPlacedWhole(state, neverDrawn);
        foreach (var (owner, block) in state.GrepBlocks)
        {
            if (block.Source is not { } source) continue;
            block.Source = null;
            if (block.Faces.Count == 0 || block.Instances.Count > 0 || block.SymbolElemId != 0
                || !neverDrawn.Contains(owner) || owner > int.MaxValue || placedWhole!.Contains((int)owner))
                continue;
            if (GRepParserV2.BlockLength(source.Data, source.Start, source.Size) >= (long)bytesPerFace * block.Faces.Count) continue;
            chosen.Blocks[owner] = (GRepParserV2.BlockBytes(source.Data, source.Start, source.Size), source.Size);
        }
        return chosen;
    }

    /// <summary>What a reader on the way to a scene asks of faces that are not there (see GeometryData.FaceFacts).</summary>
    private static GeometryData.FaceFacts FactsOf(GeometryData geometry, List<GeoFace> faces, bool measureShell = true) => new(
        faces.Count, faces.Any(face => face.GeometryNode > 0),
        faces.All(face => face.GInfoFlags is uint flags && (flags & ProductRules.FaceFillFlag) == 0),
        measureShell ? SolidQuantities.OfSingleClosedShell(geometry) : null) { ShellMeasured = measureShell };

    /// <summary>The categories whose faces a finalization pass reads, whether the element is drawn or not: the solids and the
    /// axis of a wall, the area and the volume of a floor, of a curtain panel and of a mullion. An element of one of them
    /// keeps its faces. The category is the one the element was built with or the one its class will give it; an element
    /// that gets such a category from its type or from an element it refers to builds its faces again.</summary>
    private static bool FinalizationReadsFaces(int? categoryId) => categoryId is -2000011 or -2000032 or -2000170 or -2000171;

    /// <summary>With <see cref="RvtReaderOptions.UndrawnFacesOnDemand"/>: an element that is never drawn, that no element
    /// places whole and whose geometry is the faces of its own block gives up those faces, and the lists of the block its
    /// geometry holds besides them. They are built again, the same, from the bytes of the block when one of them is read. The
    /// last step of the build of the element: the steps before it read the faces.</summary>
    private static void LeaveUndrawnFacesToDemand(Element elem, uint elemId, ParsingState state)
    {
        if (state.UndrawnFaces is not { } undrawn || !undrawn.Blocks.TryGetValue(elemId, out var block)
            || FinalizationReadsFaces(elem.CategoryId) || FinalizationReadsFaces(CategoryOfClass(elem, state))
            || elem.Geometry is not { ExactMappedInstances: null, Instances: null, Vertices: null, Edges: null } geometry
            || geometry.FacesOnDemand != null || geometry.Faces is not { Count: > 0 } faces)
            return;
        // The shell of a block of hundreds of thousands of faces is long to measure and nothing on the way to a scene asks for it.
        geometry.LeaveGeometryToDemand(FactsOf(geometry, faces, measureShell: false),
            GeometryOf(block.Bytes, block.Size, state.ShareEqualVertices, state.SeparateFacesWithDistinctOpenings, undrawn.Rebuilt));
        Interlocked.Increment(ref undrawn.Left.Value);
        Interlocked.Add(ref undrawn.LeftFaces.Value, faces.Count);
    }

    // A method of its own: the delegate holds its arguments and nothing else, so not the state of the read.
    private static Func<GeometryData?> GeometryOf(byte[] bytes, uint size, bool shareEqualVertices, bool separateFacesWithDistinctOpenings,
        System.Runtime.CompilerServices.StrongBox<int> rebuilt) => () =>
    {
        Interlocked.Increment(ref rebuilt.Value);
        return GRepParserV2.Parse(bytes, 0, size, shareEqualVertices: shareEqualVertices) is { } block
            ? BuildGeometryData(block, separateFacesWithDistinctOpenings) : null;
    };

    /// <summary>After the finalization: how many of the geometries left to demand a pass of the read itself built again.</summary>
    internal static void ReportUndrawnFacesBuiltAgain(ParsingState state, TextWriter? diag)
    {
        if (state.UndrawnFaces is { } undrawn)
            diag?.WriteLine($"Faces of elements that are never drawn built again by the read: {undrawn.Rebuilt.Value} elements");
    }
}
