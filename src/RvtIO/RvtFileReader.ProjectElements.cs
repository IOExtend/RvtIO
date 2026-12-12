using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>The elements of the element table that belong to the document of a loaded family, with the id of the family:
    /// their own record names it (m_famId above zero), the value an element gets as its family id. The content of a family
    /// modelled in place is not among them: its forms are the body of its one instance, a part of the model and not a
    /// definition loaded into it. A family counts as loaded when its own record says that it is not in place.</summary>
    internal static Dictionary<uint, int> FamilyDocumentElementsOf(ParsingState state)
    {
        var family = new Dictionary<uint, int>();
        foreach (var (id, native) in state.NativeParams.Having(NativeParameterStore.Features.FamilyMember))
            if (native.Fields.TryGetValue("m_famId", out int familyId) && familyId > 0 && state.ElemTable.ContainsKey(id)
                && state.NativeParams.TryGetValue((uint)familyId, out var owner)
                && owner.Fields.TryGetValue("1773:m_inPlace", out int inPlace) && inPlace == 0)
                family.Add(id, familyId);
        return family;
    }

    // Project elements are already built. A family listing its own content is not a use
    // of that content, but an independent reference to the same id must still count.
    private static bool NeedsProjectReference(ParsingState state, uint id, uint source) =>
        state.FamilyDocumentElements?.TryGetValue(id, out int family) == true
            ? family != source
            : !state.ElemTable.ContainsKey(id);

    internal static void CollectParameterReferences(ParsingState state, Element element, HashSet<int> references)
    {
        // Filter before deduplication, while each parameter still has its owner. The
        // dependency walk can then consume one set without reopening archived lists.
        uint source = element.Id > 0 ? (uint)element.Id : 0;
        foreach (var parameter in element.ReadParameters)
            if (parameter.Value is int id && id > 0 && NeedsProjectReference(state, (uint)id, source))
                references.Add(id);
    }

    /// <summary>Builds, of the ids <paramref name="outsideTable"/> (the records outside the element table and the elements of
    /// family documents), the elements that the built elements refer to, wave by wave. Those of the table join
    /// <paramref name="elements"/>, the elements of the table, in id order; the others follow in id order. Returns the ids that
    /// were not built.</summary>
    internal static HashSet<uint> BuildReferredToOutsideTheTable(ParsingState state, List<Element> elements,
        IReadOnlyList<uint> outsideTable, Func<IReadOnlyList<uint>, IEnumerable<Element>> build,
        HashSet<int>? archivedParameterReferences = null)
    {
        var leftOut = outsideTable.ToHashSet();
        var reached = new HashSet<uint>();
        var built = new List<Element>();
        // A definition that exists as a geometry block alone is built after these: what its block places is needed as well.
        var wave = ReachOutsideTheElementTable(state, elements, reached,
            state.GrepBlocks.Keys.Where(id => !state.ElemTable.ContainsKey(id) && !state.Records.ContainsKey(id)),
            archivedParameterReferences);
        // An element built here can refer to a record outside the table in its turn.
        while (wave.Where(leftOut.Contains).Order().ToList() is { Count: > 0 } ids)
        {
            int first = built.Count;
            built.AddRange(build(ids));
            wave = ReachOutsideTheElementTable(state, built.Skip(first), reached, archivedParameterReferences: archivedParameterReferences);
        }
        // in the order they have without the option: the elements of the table by id, then the records outside it by id
        static int ById(Element left, Element right) => ((uint)left.Id).CompareTo((uint)right.Id);
        built.Sort(ById);
        var ofTheTable = built.Where(element => state.ElemTable.ContainsKey((uint)element.Id)).ToList();
        if (ofTheTable.Count > 0)
        {
            elements.AddRange(ofTheTable);
            elements.Sort(ById);
        }
        elements.AddRange(built.Where(element => !state.ElemTable.ContainsKey((uint)element.Id)));
        leftOut.ExceptWith(reached);
        return leftOut;
    }

    /// <summary>Drops from the tables of the read what belongs to <paramref name="leftOut"/>, the records that were not built,
    /// once the elements are there: on a project with many loaded families that is most of every table. For a caller that
    /// does not keep the state of the read. The records themselves go for every id of <paramref name="leftOut"/>; the header
    /// outline goes unless the id is one of the element table or of the workset table; the header categories and design
    /// options go for every id, built or not, because only the creation of an element reads them. Of the parsed parameters
    /// (<c>NativeParams</c>) what a later pass can still ask for under an id of
    /// <paramref name="leftOut"/> stays:
    /// <list type="bullet">
    /// <item>an id of the element table or of the workset table: the read ends by making an empty element for each of them
    /// that has none, and the system and connector passes read its parsed parameters;</item>
    /// <item>a record that names the group instance it defines: the template ids are gathered from every record;</item>
    /// <item>the definition of a family parameter: an element names it by the id of the parameter, which no reference follows;</item>
    /// <item>id 0 and an id above the positive integers: a pass can ask for an id it did not find;</item>
    /// <item>every id that is held by a record that stays, or by what no reach followed: an id of the two tables (the element
    /// made for it at the end was never a source of the reach), an element whose id is not positive, a definition that is a
    /// geometry block alone.</item>
    /// </list>
    /// Returns the number of records whose parsed parameters were dropped.</summary>
    internal static int ReleaseRecordsLeftOut(ParsingState state, HashSet<uint> leftOut, IReadOnlyList<Element> elements)
    {
        bool OfATable(uint id) => state.ElemTable.ContainsKey(id) || state.ElemWorksets.ContainsKey(id);

        // After the build only the record of a built element is read.
        foreach (uint id in leftOut)
        {
            state.Records.Remove(id);
            if (!OfATable(id)) state.HeaderBoundingBoxes.Remove(id);
        }
        state.Records.TrimExcess();
        state.HeaderBoundingBoxes.TrimExcess();
        // Only the creation of an element reads these two.
        state.HeaderCategories.Clear();
        state.HeaderCategories.TrimExcess();
        state.HeaderDesignOptions.Clear();
        state.HeaderDesignOptions.TrimExcess();
        state.RecordsNotReferredTo = null;

        var stays = new HashSet<uint>();
        var pending = new Queue<uint>();
        foreach (uint id in leftOut)
            if (id == 0 || id > int.MaxValue || OfATable(id)
                || state.NativeParams.TryGetValue(id, out var native)
                    && (native.Fields.ContainsKey("1333:m_definingGroupInstId") || native.Fields.ContainsKey("2870:m_pParamDef.class")))
            {
                stays.Add(id);
                pending.Enqueue(id);
            }
        // An id of the two tables that got no element gets an empty one at the end, whether it is among the records left out
        // or not; for one that has an element this follows what the reach already built.
        foreach (uint id in state.ElemTable.Keys) Follow(id);
        foreach (uint id in state.ElemWorksets.Keys) Follow(id);
        foreach (var element in elements)
            if (element.Id <= 0) Follow((uint)element.Id);
        foreach (uint blockOnly in state.BlockOnlyIds) Follow(blockOnly);
        while (pending.Count > 0) Follow(pending.Dequeue());

        var dropped = leftOut.Where(id => !stays.Contains(id) && state.NativeParams.ContainsKey(id)).ToList();
        // A pass returns early on an empty table, so the table is left alone when every record of it would go.
        if (dropped.Count == 0 || dropped.Count == state.NativeParams.Count) return 0;
        foreach (uint id in dropped) state.NativeParams.Remove(id);
        state.NativeParams.TrimExcess();
        return dropped.Count;

        void Follow(uint owner)
        {
            if (!state.NativeParams.TryGetValue(owner, out var native)) return;
            foreach (var (_, id) in native.ElementIds) Stay(id);
            foreach (var (_, value) in native.Ints) Stay(value);
            foreach (var (_, value) in native.Fields) Stay(value);
        }

        void Stay(int id)
        {
            if (id > 0 && leftOut.Contains((uint)id) && stays.Add((uint)id)) pending.Enqueue((uint)id);
        }
    }

    /// <summary>Adds to <paramref name="reached"/> the ids outside the elements of the project (outside the element table, or
    /// in it as content of a family document) that <paramref name="elements"/> refer to:
    /// the type of an element, the ids among its references and integer parameters, the ids its own records name (type, symbol,
    /// host, cutters), the symbols that its geometry block or its instance record places (through nested symbols as well) and the
    /// materials its faces name. The reader state of <paramref name="blockOwners"/>, ids that are no elements yet, is followed
    /// the same way: it holds everything an element is created with. Returns the ids this call added.</summary>
    internal static List<uint> ReachOutsideTheElementTable(ParsingState state, IEnumerable<Element> elements, HashSet<uint> reached,
        IEnumerable<uint>? blockOwners = null, HashSet<int>? archivedParameterReferences = null)
    {
        var added = new List<uint>();
        var pending = new Queue<uint>();
        // the id whose references are followed
        uint source = 0;
        Action<long> reachElement = Reach;
        Action<uint> reachStyle = ReachStyle;
        foreach (var element in elements)
        {
            source = element.Id > 0 ? (uint)element.Id : 0;
            Reach(element.TypeId);
            // The later passes look up the ids an element refers to, whatever the reference means. Read as stored: the editable
            // list would replace the compact array, or the list kept in scratch, of every element for the rest of the read.
            if (element.ReadReferences is { } references)
                foreach (int reference in references) Reach(reference);
            // an integer parameter as well: a type id can be stored as a plain integer
            if (archivedParameterReferences == null)
                foreach (var parameter in element.ReadParameters)
                    if (parameter.Value is int id) Reach(id);
            if (element.Id > 0) ReachFromState((uint)element.Id);
        }
        // The scene builder collects these ids before moving each parameter list to scratch.
        if (archivedParameterReferences != null)
        {
            source = 0;
            foreach (int id in archivedParameterReferences) Reach(id);
            archivedParameterReferences.Clear();
        }
        foreach (uint owner in blockOwners ?? []) ReachFromState(owner);
        while (pending.Count > 0) ReachFromState(pending.Dequeue());
        return added;

        void Reach(long id)
        {
            if (id <= 0 || id > uint.MaxValue || !NeedsProjectReference(state, (uint)id, source) || !reached.Add((uint)id))
                return;
            added.Add((uint)id);
            pending.Enqueue((uint)id);
        }

        void ReachStyle(uint styleId)
        {
            if (state.GraphicsStyles.TryGetValue(styleId, out var style) && style.MaterialId is > 0 and int material)
                Reach(material);
        }

        void ReachFromState(uint owner)
        {
            source = owner;
            // The references of an element are those of its record, and the integer parameters it is created with are those of
            // its record, of its blocks and its base fields: followed here, they are known before the elements are built.
            if (state.Records.TryGetValue(owner, out var record))
            {
                foreach (uint reference in record.References) Reach(reference);
                foreach (var entry in record.BipParams) Reach(entry.Value ?? 0);
            }
            if (state.TryReadBipInts(owner, out var integers))
                foreach (int value in integers.Values) Reach(value);
            if (state.ElemBaseFields.TryGetValue(owner, out var fields))
            {
                Reach(fields.AssocLevelId);
                Reach(fields.FamId);
                Reach(fields.CreatedPhaseId);
                Reach(fields.DemolishedPhaseId);
                Reach(fields.BaseDesignOptionId);
            }
            if (state.GrepBlocks.HasArchivedProjectReferences(owner))
                state.GrepBlocks.VisitProjectReferences(owner, reachElement, reachStyle);
            else if (state.GrepBlocks.TryGetValue(owner, out var block))
                // The other detail levels of a block can place other symbols.
                // shortcut: the quantity view of a block (GRepData.CoarseQuantities) is not followed, reading it would decode it
                // for every block; follow it for doors and windows if a symbol turns up that only that view places.
                foreach (var level in new[] { block, block.Coarse, block.Medium })
                {
                    if (level == null) continue;
                    Reach(level.SymbolElemId);
                    foreach (var instance in level.Instances) Reach(instance.SymbolElemId);
                    // the material of a face: its own, or the one of the graphics style of its node; of faces left to be decoded
                    // again, the same ones in the order the faces first name them
                    foreach (var (isStyle, id) in (IEnumerable<(bool IsStyle, int Id)>?)level.FacesOnDemand?.Named ?? RvtIO.Parsing.ElementBuilder.NamedByFaces(level.Faces))
                    {
                        if (!isStyle) Reach(id);
                        else if (state.GraphicsStyles.TryGetValue((uint)id, out var style) && style.MaterialId is > 0 and int styleMaterial)
                            Reach(styleMaterial);
                    }
                }
            if (state.FamilyInstanceTransforms.TryGetValue(owner, out var placed)) Reach(placed.SymbolId);
            if (state.ComputedFamilySymbols.TryGetValue(owner, out var computed) && computed.Symbol is { } symbol) Reach(symbol.SymbolId);
            // The passes that follow the build take these ids from the records of the element, not from the element.
            if (state.FamilyInstanceSymbolIds.TryGetValue(owner, out var instanceSymbol)) Reach(instanceSymbol.TypeId ?? 0);
            if (state.SystemOccurrenceTypeIds.TryGetValue(owner, out var systemType)) Reach(systemType.TypeId ?? 0);
            if (state.RoofOrRailingTypeIds.TryGetValue(owner, out var hostType)) Reach(hostType.TypeId ?? 0);
            if (state.HostCuttingElementIds.TryGetValue(owner, out var cutters))
                foreach (uint cutter in cutters) Reach(cutter);
            // A record can keep type, host, level and instance IDs in plain integer fields.
            state.NativeParams.VisitProjectReferences(owner, reachElement);
            if (state.RebarBars.TryGetValue(owner, out var bars)) Reach(bars.BarTypeId);
        }
    }
}
