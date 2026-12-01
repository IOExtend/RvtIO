namespace RvtIO.Families;

/// <summary>What an element is for the shape of the family at its saved type.</summary>
internal enum FamilyContentKind
{
    /// <summary>Part of the shape.</summary>
    Shown,

    /// <summary>Hidden only by the family parameter that drives its visibility: another type can show it.</summary>
    Hidden,

    /// <summary>Not part of the shape of any type.</summary>
    Excluded,

    /// <summary>It may be part of the shape, but it cannot be shown: the shape is incomplete.</summary>
    Gap,
}

internal static class FamilyContent
{
    /// <summary>The reason codes of an incomplete shape (<see cref="Meshes.MeshSet.FamilyGaps"/>).</summary>
    internal const string VoidGap = "void", VisibilityGap = "visibility", MissingGeometryGap = "missing-geometry",
        UnknownGeometryGap = "unknown-geometry";

    /// <summary>What the element is for the shape, and why the shape is incomplete because of it (null: it is not). A shown
    /// element can leave the shape incomplete too.</summary>
    internal static (FamilyContentKind Kind, string? Gap) Classify(in FamilyElementFacts facts)
    {
        if (facts.DrawnInViewsOnly || FamilyRules.IsNeverShown(facts.ClassName)) return (FamilyContentKind.Excluded, null);
        // An element that only places forms adds nothing: each of those is classified itself.
        if (!facts.IsForm)
            return facts.HasGeometry && !facts.PlacesOwnFormsOnly ? (FamilyContentKind.Gap, UnknownGeometryGap) : (FamilyContentKind.Excluded, null);
        // A void is never shown. The faces of the forms it cuts are stored uncut: the combination of both holds the shape.
        if (facts.Cutting) return (FamilyContentKind.Excluded, null);
        if (facts.CombinationMember)
            return facts.MemberShownAlways ? (FamilyContentKind.Gap, VisibilityGap) : (FamilyContentKind.Excluded, null);
        if (facts.ShownInFine is not bool shown || facts.HiddenBySavedType is not bool hidden)
            return (FamilyContentKind.Gap, VisibilityGap);
        if (!shown) return (FamilyContentKind.Excluded, null);
        if (hidden) return (FamilyContentKind.Hidden, null);
        if (!facts.HasGeometry) return (FamilyContentKind.Gap, MissingGeometryGap);
        // Whether the recorded faces include a cut of the element's own is not established.
        return (FamilyContentKind.Shown, facts.CutByOwnStep ? VoidGap : null);
    }
}
