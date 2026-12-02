using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>What the records of a family document say about the elements of its own family.</summary>
internal sealed class FamilyData
{
    /// <summary>The elements that can be part of the shape of the family, in document order: forms, combinations, nested
    /// instances and every other own element with geometry.</summary>
    internal required IReadOnlyList<FamilyElementFacts> Elements { get; init; }

    /// <summary>The types of the family; null when the type table was not read exactly.</summary>
    internal RvtFamilyTypes? Types { get; init; }

    /// <summary>Why <see cref="Types"/> is null for a table that exists.</summary>
    internal string? TypesError { get; init; }

    /// <summary>What places the forms of the family; null when the family has no types to recompute or its records were
    /// not read.</summary>
    internal FamilyRecords? Records { get; init; }

    /// <summary>What computing a type needs, made at the first one that is computed.</summary>
    internal FamilyPreparation? Prepared { get; set; }
}

/// <summary>A model of a family whose saved state it reproduces, with the stored face each of its faces is and the elements
/// of the saved type in document order; or why no type of the family is computed.</summary>
internal sealed record FamilyPreparation(FamilyModel? Model,
    IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, IReadOnlyList<int> Elements,
    RvtFamilyRefusal? Refusal);

/// <summary>What the file records about one element, for the shape of the family at its saved type in a 3D view at the Fine
/// detail level.</summary>
/// <param name="ElementId">The key of the element in <see cref="RvtDocument.Elements"/>.</param>
/// <param name="ClassName">The class of the element.</param>
/// <param name="IsForm">A form (a sweep of any kind), a combination of forms or a nested family instance.</param>
/// <param name="HasGeometry">The reader holds faces or placed symbols for it.</param>
/// <param name="Cutting">The form is a void.</param>
/// <param name="ShownInFine">Whether the element's own settings show it: its visibility flags, and its "Visible" checkbox when
/// no family parameter drives it. Null when the record does not give them in a recognised form.</param>
/// <param name="HiddenBySavedType">Whether a family parameter that drives its visibility hides it in the saved type. Null when
/// not recognised.</param>
/// <param name="CombinationMember">The form is part of a combination, which holds the combined shape.</param>
/// <param name="MemberShownAlways">The combination records that this member is shown besides the combined shape.</param>
/// <param name="CutByOwnStep">The geometry of the element records a cut of its own.</param>
/// <param name="DrawnInViewsOnly">A nested instance that only views draw, such as an annotation or a detail item.</param>
/// <param name="PlacesOwnFormsOnly">All its geometry places other forms of the family, as a model group places its
/// members.</param>
/// <param name="Members">The forms a combination joins, by element key; null for an element that is no combination.</param>
internal readonly record struct FamilyElementFacts(int ElementId, string ClassName, bool IsForm, bool HasGeometry,
    bool Cutting, bool? ShownInFine, bool? HiddenBySavedType, bool CombinationMember = false, bool MemberShownAlways = false,
    bool CutByOwnStep = false, bool DrawnInViewsOnly = false, bool PlacesOwnFormsOnly = false,
    IReadOnlyList<int>? Members = null);
