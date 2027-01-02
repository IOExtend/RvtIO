using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>What the records of a family document say about the elements of its own family.</summary>
internal sealed class FamilyData
{
    /// <summary>The elements that can be part of the shape of the family, in document order: forms, combinations, nested
    /// instances and every other own element with geometry.</summary>
    internal required IReadOnlyList<FamilyElementFacts> Elements { get; init; }

    /// <summary>Whether the records of the elements were read: when not, <see cref="Elements"/> may lack some of them.</summary>
    internal bool ElementRecordsRead { get; init; }

    /// <summary>The filled faces of the imported drawings that the element reader holds no geometry of, by drawing, where nothing
    /// else is missing from <see cref="Elements"/>. <see cref="ElementRecordsRead"/> is false then; only the shape of the types
    /// that are shaped as saved takes these.</summary>
    internal IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> DrawingFaces { get; init; } =
        new Dictionary<int, IReadOnlyList<GeoFace>>();

    /// <summary>The types of the family; null when the type table was not read exactly.</summary>
    internal RvtFamilyTypes? Types { get; init; }

    /// <summary>The measured parameters that the types of catalogue rows are given as the saved type has them
    /// (<c>FamilyTypeCatalog</c>).</summary>
    internal IReadOnlySet<int> AssumedMeasured { get; set; } = new HashSet<int>();

    /// <summary>Why <see cref="Types"/> is null for a table that exists.</summary>
    internal string? TypesError { get; init; }

    /// <summary>What places the forms of the family; null when the family has no types to recompute or its records were
    /// not read.</summary>
    internal FamilyRecords? Records { get; init; }

    /// <summary>The families loaded into the family that its shown instances are of, with their documents; null when it has no
    /// shown instance or one of those cannot be read (<see cref="NestedError"/> says why).</summary>
    internal IReadOnlyList<NestedFamilyData>? Nested { get; init; }

    /// <summary>Why <see cref="Nested"/> is null for a family with a shown instance.</summary>
    internal string? NestedError { get; init; }

    /// <summary>The families of instances that no type shows and that a dimension or an alignment names, with their documents;
    /// those that cannot be read are left out. Only what they hold at their origin is taken from them.</summary>
    internal IReadOnlyList<NestedFamilyData>? Unshown { get; init; }

    /// <summary>The form that stands for the face a family placed on one is hosted by; no instance of the family holds it.
    /// Null for another family, or when the record does not name it.</summary>
    internal int? HostStandIn { get; init; }

    /// <summary>What computing a type needs, made at the first one that is computed.</summary>
    internal FamilyPreparation? Prepared { get; set; }
}

/// <summary>A family loaded into the family: where its document is, what its records say and what its formulas and size tables
/// give.</summary>
internal sealed record NestedFamilyData(LoadedFamily Link, FamilyData Data, FamilyFormulas Formulas);

/// <summary>What one placed instance of a loaded family needs to be computed: the model of the loaded family and the stored face
/// each face of it is in the instance at the saved type, by the element of the loaded family and the face of its model.</summary>
internal sealed record NestedPlacementState(NestedShape Shape,
    IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace> Stored)
{
    /// <summary>The parameters of the loaded family that parameters of the host give the instance.</summary>
    public IReadOnlySet<long> Given { get; init; } = new HashSet<long>();

    /// <summary>What an instance is where a parameter that chooses its type gives it a symbol of another loaded family, by that
    /// symbol: imported drawings or free forms, which its document alone says (<see cref="NestedShape.Imports"/>), or the plain forms of
    /// that family (<see cref="FamilyNested.Swapped"/>).</summary>
    internal IReadOnlyDictionary<int, NestedPlacementState> Variants { get; init; } = new Dictionary<int, NestedPlacementState>();

    /// <summary>The state the instance has for the values of its host: itself, or the variant of the family its chooser gives it a
    /// symbol of. The placement of that variant stands on the symbol chosen.</summary>
    internal (NestedPlacementState State, FamilyPlacement Placement) For(FamilyPlacement placement, FamilyRecords host,
        IReadOnlyDictionary<long, double> values)
    {
        // A length the host stretches is one of the stored family: another family chosen has none to take it. An instance that cuts
        // is cut with as the void it was read as, so a type that chooses another family for it is refused.
        if (Variants.Count == 0 || placement.Flex != null || Shape.IsCutter) return (this, placement);
        // Choices that disagree stand on the original placement, where Values refuses them.
        if (FamilyNested.Chosen(placement, host, values) is not int chosen) return (this, placement);
        return Variants.TryGetValue(chosen, out var variant) ? (variant, placement.WithSelectedSymbol(chosen))
            : (this, placement);
    }

    /// <summary>The parameter whose value gives a face of the instance its material in each type: one the host gives. The value
    /// of any other names an element of the loaded family's document, so the face keeps the material the file stores for
    /// it.</summary>
    internal long? FinishOf(int form, FamilyFaceKey key) =>
        Shape.FinishOf(form, key) is long parameter && Given.Contains(parameter) ? parameter : null;
}

/// <summary>One placed instance of a loaded family that is not computed, as the file stores it: its faces at the saved type,
/// the number that type gives it through each parameter it takes (null for none), and why the loaded family is not
/// computed. <c>Cut</c> is false for faces as fine as they are (an imported drawing), which showing the family smooth leaves
/// uncut. <c>Drawing</c> is true for an imported drawing or a model text, which no instance of a loaded family is taken along as;
/// it is not the refinement, which a free form has without its being a drawing.</summary>
internal sealed record CarriedInstance(IReadOnlyList<GeoFace> Faces, IReadOnlyDictionary<long, double?> Inputs, RvtFamilyRefusal Why,
    bool Cut = true, bool Drawing = false)
{
    /// <summary>The parameter that gives the instance its material, where the types give it different ones; null where its
    /// faces keep the materials the file stores.</summary>
    public long? Material { get; init; }

    /// <summary>Whether a type gives the instance what the saved one does: its shape is then the stored one, moved to where
    /// the instance stands.</summary>
    public bool TakesTheSame(IReadOnlyDictionary<long, double> values) =>
        Inputs.All(input => (values.TryGetValue(input.Key, out double given) ? given : (double?)null) == input.Value);
}

/// <summary>A model of a family whose saved state it reproduces, with the stored face each of its faces is and the elements
/// of the saved type in document order; or why no type of the family is computed.</summary>
internal sealed record FamilyPreparation(FamilyModel? Model,
    IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, IReadOnlyList<int> Elements,
    RvtFamilyRefusal? Refusal)
{
    /// <summary>The placed instances of loaded families that are computed, by element of the instance.</summary>
    public IReadOnlyDictionary<int, NestedPlacementState>? Nested { get; init; }

    /// <summary>The placed instances of loaded families that are taken as the file stores them, by element.</summary>
    public IReadOnlyDictionary<int, CarriedInstance>? Carried { get; init; }

    /// <summary>The values of the saved type, which a type gives the instances whose planes, and the sweeps whose profiles, the
    /// model holds as saved (<see cref="FamilyModel.HeldPlanes"/>) or is refused; null for a model that holds none.</summary>
    public IReadOnlyDictionary<long, double>? SavedValues { get; init; }

    /// <summary>The saved type's inputs and its solved positions, used to distinguish witness motion from reconstruction roundoff.</summary>
    public (IReadOnlyDictionary<long, double> Values, Lazy<double[]?> Positions)? MeasurementBaseline { get; init; }

    /// <summary>For each type of the family, by its index, the refusal of a type that gives another text than the saved type to an
    /// input of a plane held as saved (<see cref="FamilyHeldPlane"/>), assigns a combination face material, has refused profile formulas
    /// (<see cref="FamilyProfileValues"/>) or for which a loaded family does not place a plane it places for others
    /// (<see cref="FamilyHeldPlaces"/>); null for a type that is none of these. Empty for a model without them. The numbers of the
    /// inputs are compared by <see cref="MovedPlane"/>. For a family taken as saved while some of its types differ in what it
    /// reads, the refusal of the model for each of those (<c>ElementMeshes.ShapedAsSaved</c>); for the shape the file stores,
    /// a refusal for each row of a catalogue that it is not the shape of.</summary>
    public IReadOnlyList<RvtFamilyRefusal?> MovedTexts { get; init; } = [];

    /// <summary>For each type of the family, by its index, what is calculated for it: the number of each parameter of the model
    /// that stands for a length the formulas of a loaded profile family give (<see cref="FamilyProfileFormulas"/>) or for where a
    /// loaded family places a held plane (<see cref="FamilyHeldPlaces"/>). Empty for a model with none. A type is given them in
    /// addition to its own numbers (<c>ElementMeshes.ValuesIn</c>).</summary>
    public IReadOnlyList<IReadOnlyDictionary<long, double>> ComputedValues { get; init; } = [];

    /// <summary>For a model that computes the types: the family as the file stores it, for the types shaped as saved
    /// (<c>ElementMeshes.ShapedAsSaved</c>) that the model does not compute; made at first use, and null where the file does not
    /// hold the shape whole or what is shown or takes a material is not known to do so. Null for a family that is only taken as
    /// saved.</summary>
    public Lazy<FamilyPreparation?>? StoredShape { get; init; }

    /// <summary>The holds whose offsets are calculated (<see cref="FamilyHeldPlaces"/>), with what calculates them.</summary>
    public IReadOnlyList<FamilyHeldPlaces.HeldCalc> HeldCalcs { get; init; } = [];

    /// <summary>The plane held as saved (<see cref="FamilyHeldPlane"/>) that the values of a type move, as the refusal of the
    /// type; null when they move none.</summary>
    public RvtFamilyRefusal? MovedPlane(IReadOnlyDictionary<long, double> values)
    {
        static double? Of(IReadOnlyDictionary<long, double> numbers, long id) => numbers.TryGetValue(id, out double value) ? value : null;
        return Model?.HeldPlanes.FirstOrDefault(plane => plane.Inputs.Any(input => Of(values, input) != Of(SavedValues!, input)))
            is { } moved ? new("unsupported-construct", moved.Detail) : null;
    }

    /// <summary>The refusal of a type that gives an array a count the file does not store the members for
    /// (<see cref="FamilyArrayPlace"/>); null when it gives none such. Where the type hides every member of an array, any count
    /// Revit has an array of is taken: it shows none of them. Not where another count would move a member that a relation reads
    /// (<see cref="FamilyArrayPlace.BetweenRead"/>), which would move what is tied to it.</summary>
    public RvtFamilyRefusal? UnstoredCount(IReadOnlyDictionary<long, double> values)
    {
        if (Model is not { } model) return null;
        // Most types need no hidden-array exception. Look up members only on the first eligible mismatch.
        ILookup<int, FamilyPlacement>? members = null;
        HashSet<int>? hidden = null;
        bool Unseen(int arrayId)
        {
            hidden ??= [];
            if (hidden.Contains(arrayId)) return true;
            members ??= model.Placements.Where(member => member.Array != null).ToLookup(member => member.Array!.ArrayId);
            // A visible array ends validation immediately, so only hidden arrays need caching.
            return members[arrayId].All(member => !Meshes.ElementMeshes.IsShown(member.VisibilityParameterId, values))
                && hidden.Add(arrayId);
        }
        Func<int, bool> unseen = Unseen;
        foreach (var placement in model.Placements)
            if (placement.Array?.Refusal(values, unseen) is { } refusal) return refusal;
        return null;
    }

    /// <summary>The refusal of a type that gives a revolution no turn (<see cref="FamilyRevolution.TurnedBy"/>), whether it
    /// shows it or not; null when it gives each one.</summary>
    public RvtFamilyRefusal? UnmadeTurn(IReadOnlyDictionary<long, double> values) =>
        Model?.Revolutions.Select(revolution => revolution.TurnedBy(values).Refusal).FirstOrDefault(refusal => refusal != null);
}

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
/// <param name="DrawsNothing">An instance without geometry of a loaded family that draws nothing in any type, or the form that
/// stands for the face a loaded family is placed on, when that family cuts it with voids of its own.</param>
/// <param name="CutBy">The instances that cut the form out (its cut-out steps, one for each), for an extrusion or a blend that
/// records no other cut and is no member of a combination; its faces are stored cut and it is then no <paramref name="CutByOwnStep"/>.
/// Null for any other element.</param>
/// <param name="OnlyCuts">An instance of a loaded family that has voids and the stand-in of the face it is placed on, and nothing
/// else: it draws nothing, it only cuts what it is placed on.</param>
/// <param name="Spared">The solids of a combination with a void of it that does not cut them, by element key.</param>
internal readonly record struct FamilyElementFacts(int ElementId, string ClassName, bool IsForm, bool HasGeometry,
    bool Cutting, bool? ShownInFine, bool? HiddenBySavedType, bool CombinationMember = false, bool MemberShownAlways = false,
    bool CutByOwnStep = false, bool DrawnInViewsOnly = false, bool PlacesOwnFormsOnly = false,
    IReadOnlyList<int>? Members = null, bool DrawsNothing = false, IReadOnlyList<int>? CutBy = null, bool OnlyCuts = false,
    IReadOnlyList<(int Solid, int Void)>? Spared = null);
