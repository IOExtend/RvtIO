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

    /// <summary>Whether the element is a form no type draws. A member of a combination is drawn as part of it: a solid one
    /// unless it is off at the Fine detail level, which leaves its combination not shown, and a void one when a combination
    /// whose shape is computed cuts it out (<paramref name="cuts"/>).</summary>
    internal static bool IsUndrawnForm(in FamilyElementFacts facts, bool cuts) =>
        facts.IsForm && (!facts.CombinationMember || (facts.Cutting ? !cuts : facts.ShownInFine == false))
        && Classify(facts).Kind == FamilyContentKind.Excluded;

    /// <summary>What the element is for the shape, and why the shape is incomplete because of it (null: it is not). A shown
    /// element can leave the shape incomplete too.</summary>
    internal static (FamilyContentKind Kind, string? Gap) Classify(in FamilyElementFacts facts)
    {
        // An instance that only cuts what it is placed on is no part of the shape: the form it cuts holds the cut.
        if (facts.DrawsNothing || facts.OnlyCuts || facts.DrawnInViewsOnly || FamilyRules.IsNeverShown(facts.ClassName))
            return (FamilyContentKind.Excluded, null);
        // An element that only places forms adds nothing: each of those is classified itself. An imported drawing and a model text
        // are geometry of their own, shown and hidden as a form is.
        if (!facts.IsForm && facts.ClassName is not (FamilyRules.ImportClass or FamilyRules.TextClass))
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
        // The recorded faces of these classes include a cut of the element's own: they have every point of the faces Revit gives
        // for it, over the same area. Whether those of another class do is not established.
        bool unknownCut = facts.CutByOwnStep && facts.ClassName is not ("ExtrusionElem" or "BlendElem" or "SweptBlendElem" or "SweepElem" or "FamilyInstance");
        return (FamilyContentKind.Shown, unknownCut ? VoidGap : null);
    }
}
