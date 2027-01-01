using RvtIO.Parsing;
using static RvtIO.Writing.LoadedFamilyParameterWriter;
using static RvtIO.Writing.ParameterWriter;
using static RvtIO.Writing.UserParameterWriter;

namespace RvtIO.Families;

/// <summary>The type table of the record of a family (class FamilyTypeTable), for the reader and the writer.</summary>
internal static class FamilyTypeTable
{
    internal sealed record StoredType(string Name, FamilyStore Values);

    /// <summary>A loaded family (one of a block other than the first) may store no types: it is then one type, the current one, with
    /// the values its family parameters store. So does the family of the file, where <paramref name="loaded"/> asks for that.</summary>
    internal static (StoredType[] Types, int Current) OfLoaded(StoredType[] types, int current, bool loaded, Func<FamilyStore> parameters) =>
        types.Length == 0 && loaded ? ([new("", parameters())], 0) : (types, current);

    /// <summary>The types in stored order and the index of the current one; a family that stores no types has none and the
    /// index -1. Throws <see cref="RvtWriteRefusedException"/> for a table that is not read exactly.</summary>
    internal static (StoredType[] Types, int Current) Read(WideBlockWalker walker, WideBlockWalker.Walk family)
    {
        if (!family.Exact || Integer(family, "FamilyBase.m_pFamilyTypes") is not long tag
            || walker.Class((int)tag)?.Name != "FamilyTypeTable"
            || family.Queue.Select((cls, index) => (cls, index)).Where(p => p.cls == tag).ToArray() is not [{ index: var slot }])
            throw Unverified("The family type table could not be read exactly.");
        var fields = family.Captures.Where(c => c.QueueIndex == slot).ToArray();
        var names = fields.Select((capture, index) => (capture, index)).Where(p => p.capture.Key == "FamilyTypePair.name").ToArray();
        if (Integer(family, "FamilyTypeTable.m_pairs#", slot) != names.Length
            || Integer(family, "FamilyTypeTable.m_idx", slot) is not long current
            || (names.Length == 0 ? current != -1 : current < 0 || current >= names.Length)
            || names.Any(p => p.capture.Text is null)
            || names.Select(p => p.capture.Text).Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw Unverified("The family type names or current type could not be verified.");
        var types = new StoredType[names.Length];
        for (int i = 0; i < types.Length; i++)
        {
            int end = i + 1 == types.Length ? fields.Length : names[i + 1].index;
            types[i] = new StoredType(names[i].capture.Text!, ReadStore(fields[(names[i].index + 1)..end]));
        }
        return (types, (int)current);
    }
}
