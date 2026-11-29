using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>Builds, of the record ids <paramref name="outsideTable"/>, the elements that the built elements refer to, wave by
    /// wave, and appends them to <paramref name="elements"/> in id order. Returns the ids that were not built.</summary>
    internal static HashSet<uint> BuildReferredToOutsideTheTable(ParsingState state, List<Element> elements,
        IReadOnlyList<uint> outsideTable, Func<IReadOnlyList<uint>, IEnumerable<Element>> build)
    {
        var leftOut = outsideTable.ToHashSet();
        var reached = new HashSet<uint>();
        var built = new List<Element>();
        // A definition that exists as a geometry block alone is built after these: what its block places is needed as well.
        var wave = ReachOutsideTheElementTable(state, elements, reached,
            state.GrepBlocks.Keys.Where(id => !state.ElemTable.ContainsKey(id) && !state.Records.ContainsKey(id)));
        // An element built here can refer to a record outside the table in its turn.
        while (wave.Where(leftOut.Contains).Order().ToList() is { Count: > 0 } ids)
        {
            int first = built.Count;
            built.AddRange(build(ids));
            wave = ReachOutsideTheElementTable(state, built.Skip(first).ToList(), reached);
        }
        // in the order they have without the option
        built.Sort((left, right) => ((uint)left.Id).CompareTo((uint)right.Id));
        elements.AddRange(built);
        leftOut.ExceptWith(reached);
        return leftOut;
    }

    /// <summary>Adds to <paramref name="reached"/> the ids outside the element table that <paramref name="elements"/> refer to:
    /// the type of an element, the ids among its references and integer parameters, the ids its own records name (type, symbol,
    /// host, cutters), the symbols that its geometry block or its instance record places (through nested symbols as well) and the
    /// materials its faces name. The reader state of <paramref name="blockOwners"/>, ids that are no elements yet, is followed
    /// the same way: it holds everything an element is created with. Returns the ids this call added.</summary>
    internal static List<uint> ReachOutsideTheElementTable(ParsingState state, IEnumerable<Element> elements, HashSet<uint> reached,
        IEnumerable<uint>? blockOwners = null)
    {
        var added = new List<uint>();
        var pending = new Queue<uint>();
        foreach (var element in elements)
        {
            Reach(element.TypeId);
            // The later passes look up the ids an element refers to, whatever the reference means.
            if (element.References != null)
                foreach (int reference in element.References) Reach(reference);
            // an integer parameter as well: a type id can be stored as a plain integer
            foreach (var parameter in element.Parameters)
                if (parameter.Value is int id) Reach(id);
            if (element.Id > 0) ReachFromState((uint)element.Id);
        }
        foreach (uint owner in blockOwners ?? []) ReachFromState(owner);
        while (pending.Count > 0) ReachFromState(pending.Dequeue());
        return added;

        void Reach(long id)
        {
            if (id <= 0 || id > uint.MaxValue || state.ElemTable.ContainsKey((uint)id) || !reached.Add((uint)id)) return;
            added.Add((uint)id);
            pending.Enqueue((uint)id);
        }

        void ReachFromState(uint owner)
        {
            // The references of an element are those of its record, and the integer parameters it is created with are those of
            // its record, of its blocks and its base fields: followed here, they are known before the elements are built.
            if (state.Records.TryGetValue(owner, out var record))
            {
                foreach (uint reference in record.References) Reach(reference);
                foreach (var entry in record.BipParams) Reach(entry.Value ?? 0);
            }
            if (state.ElemBipInts.TryGetValue(owner, out var integers))
                foreach (int value in integers.Values) Reach(value);
            if (state.ElemBaseFields.TryGetValue(owner, out var fields))
            {
                Reach(fields.AssocLevelId);
                Reach(fields.FamId);
                Reach(fields.CreatedPhaseId);
                Reach(fields.DemolishedPhaseId);
                Reach(fields.BaseDesignOptionId);
            }
            if (state.GrepBlocks.TryGetValue(owner, out var block))
                // The other detail levels of a block can place other symbols.
                // shortcut: the quantity view of a block (GRepData.CoarseQuantities) is not followed, reading it would decode it
                // for every block; follow it for doors and windows if a symbol turns up that only that view places.
                foreach (var level in new[] { block, block.Coarse, block.Medium })
                {
                    if (level == null) continue;
                    Reach(level.SymbolElemId);
                    foreach (var instance in level.Instances) Reach(instance.SymbolElemId);
                    // the material of a face: its own, or the one of the graphics style of its node
                    foreach (var face in level.Faces)
                    {
                        if (face.RenderStyleId is > 0 and int material) Reach(material);
                        if (face.GeometryStyle > 0 && state.GraphicsStyles.TryGetValue((uint)face.GeometryStyle, out var style)
                            && style.MaterialId is > 0 and int styleMaterial)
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
            if (state.NativeParams.TryGetValue(owner, out var native))
            {
                foreach (var (_, id) in native.ElementIds) Reach(id);
                foreach (var (_, value) in native.Ints) Reach(value);
                // a field of the record that holds an id (type, master symbol, host, level, super instance) is an integer field
                foreach (int value in native.Fields.Values) Reach(value);
            }
            if (state.RebarBars.TryGetValue(owner, out var bars)) Reach(bars.BarTypeId);
        }
    }
}
