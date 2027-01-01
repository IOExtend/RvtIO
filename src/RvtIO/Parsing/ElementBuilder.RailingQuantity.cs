using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    private static Dictionary<int, TfBlockDeserializer.SavedRailingPlanLoop[]>? ReadSavedRailingPlans(ParsingState state)
    {
        if (state.LegacyStairRoots.Count == 0) return null;
        Dictionary<int, TfBlockDeserializer.SavedRailingPlanLoop[]>? plans = null;
        foreach (var (id, source) in state.RailingQuantityInputs)
        {
            if (source is not (1, { ClassId: 485, SymbolId: > 0 and int symbolId } occurrence)
                || occurrence.OwnerId != id || state.StairClassRoot(id) is not { BlockCount: 1, ClassId: 485 }
                || state.StairClassRoot((uint)symbolId) is not { BlockCount: 1, ClassId: 492 }
                || state.RailingQuantityInputs.GetValueOrDefault((uint)symbolId) is not
                    (1, { ClassId: 492, PlanLoops: { Length: > 0 } loops } symbol)
                || symbol.OwnerId != symbolId || symbol.RailingId != occurrence.OwnerId) continue;
            (plans ??= []).Add(occurrence.OwnerId, loops);
        }
        return plans;
    }

    /// <summary>What the stream walk read of a railing or its symbol. A file with its own schema has the same facts in the stored fields of the
    /// record, which stand in where the walk read nothing (it is not run for a file of 64-bit ids, and fails on a symbol whose class changed
    /// in a later release).</summary>
    private static (int BlockCount, TfBlockDeserializer.OwnRailingQuantityInput? Input) RailingInputOf(ParsingState state, uint id, ushort classId)
    {
        var walked = state.RailingQuantityInputs.GetValueOrDefault(id);
        if (walked.Input != null || walked.BlockCount > 1 || !(state.ReadsOwnLayout || state.SceneOnly && state.WideSchema != null)
            || state.NativeParams.GetValueOrDefault(id) is not { } stored
            || !stored.Fields.TryGetValue("m_id", out int owner) || owner != (int)id)
            return walked;
        return (1, classId == 485
            ? new(485, owner, stored.Fields.TryGetValue("m_baseRailingSymbolId", out int symbol) ? symbol : null, null, null)
            : new(492, owner, null, stored.Fields.TryGetValue("492:m_baseRailingId", out int railing) ? railing : null,
                stored.DoubleFields.TryGetValue("492:m_approxLength", out double length) ? length : null));
    }

    internal static void ApplyValidatedRailingLengths(IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (var element in elements) element.ValidatedRailingLengthFeet = null;
        foreach (var group in elements.Where(e => e.CategoryId == -2000126 && !e.IsBlockOnly).GroupBy(e => e.Id))
        {
            if (group.Count() != 1) continue;
            var element = group.Single();
            // The stream walk's own root count: a file with its own class schema is seeded by the schema index and the walk
            // counts the same block again, so the seeded table alone reads every such id as a duplicate.
            if (state.StairClassRoot((uint)element.Id) is not { BlockCount: 1, ClassId: 485 }
                || RailingInputOf(state, (uint)element.Id, 485) is not { BlockCount: 1, Input: { ClassId: 485, SymbolId: > 0 } own }
                || own.OwnerId != element.Id || own.SymbolId == element.Id
                || state.StairClassRoot((uint)own.SymbolId.Value) is not { BlockCount: 1, ClassId: 492 }
                || RailingInputOf(state, (uint)own.SymbolId.Value, 492) is not { BlockCount: 1, Input: { ClassId: 492, LengthFeet: > 0 } source }
                || source.OwnerId != own.SymbolId || source.RailingId != element.Id
                || !Parameter.IsSetDouble(source.LengthFeet.Value)) continue;
            // Native CURVE_ELEM_LENGTH reads this stored value; a negative value needs the separate
            // path calculator.
            element.ValidatedRailingLengthFeet = source.LengthFeet.Value;
        }
    }
}
