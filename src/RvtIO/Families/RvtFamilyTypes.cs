using RvtIO.Model;

namespace RvtIO;

/// <summary>One type of the family of a family document.</summary>
/// <param name="Name">The name as stored; blank for the type Revit keeps for a family without named types.</param>
/// <param name="Parameters">The values the type stores, with ids that are keys of <see cref="RvtDocument.Elements"/> for the
/// parameters of the family and negative for built-in ones. A value is in Revit's internal units. A built-in parameter whose
/// kind of value is not established has <see cref="StorageType.None"/> and no value.</param>
public sealed record RvtFamilyType(string Name, IReadOnlyList<Parameter> Parameters);

/// <summary>The types of the family of a family document, in stored order.</summary>
/// <param name="CurrentIndex">The type the file was saved at, whose geometry the file holds.</param>
/// <param name="Types">The types.</param>
public sealed record RvtFamilyTypes(int CurrentIndex, IReadOnlyList<RvtFamilyType> Types)
{
    /// <summary>The source parameter ids that differ from their document-local keys.</summary>
    internal IReadOnlyDictionary<long, long> SourceParameterIds { get; init; } = new Dictionary<long, long>();

    /// <summary>The parameters every type stores the same value for, read or not.</summary>
    internal IReadOnlySet<long> StoredAlike { get; init; } = new HashSet<long>();

    /// <summary>For each type, by its index, the parameters it and the saved type store the same value for (see
    /// <see cref="StoredAlike"/>).</summary>
    internal IReadOnlyList<IReadOnlySet<long>> AlikeSaved { get; init; } = [];
}
