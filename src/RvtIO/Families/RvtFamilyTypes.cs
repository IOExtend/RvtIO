using RvtIO.Model;

namespace RvtIO;

/// <summary>One type of the family of a family document.</summary>
/// <param name="Name">The name as stored; blank for the type Revit keeps for a family without named types.</param>
/// <param name="Parameters">The values the type stores, with ids that are keys of <see cref="RvtDocument.Elements"/> for the
/// parameters of the family and negative for built-in ones. A value is in Revit's internal units. A built-in parameter whose
/// kind of value is not established has <see cref="StorageType.None"/> and no value.</param>
public sealed record RvtFamilyType(string Name, IReadOnlyList<Parameter> Parameters);

/// <summary>One row of the type catalogue of a family: the type Revit would load from it.</summary>
/// <param name="Name">The name of the type the row gives.</param>
/// <param name="Type">The values of the type: the saved type with the cells of the row over it and the formulas calculated. A
/// parameter the row leaves open, such as a measured one, has no value. Null when the row is refused.</param>
/// <param name="Refusal">Why the row is not understood; null when <paramref name="Type"/> is given.</param>
public sealed record RvtCatalogType(string Name, RvtFamilyType? Type, Families.RvtFamilyRefusal? Refusal);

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

    /// <summary>For types with the rows of a catalogue after them (<c>FamilyTypeCatalog.Extended</c>), the types before the
    /// rows; null otherwise.</summary>
    internal RvtFamilyTypes? BeforeRows { get; init; }
}
