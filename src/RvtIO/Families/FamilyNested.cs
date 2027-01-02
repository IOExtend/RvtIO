using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Geometry;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The model of a family loaded into another, once it reproduces what its document stores: the model, the formulas and
/// size tables that give its parameters, and the numbers its types store.</summary>
internal sealed class NestedShape
{
    internal required LoadedFamily Link { get; set; }

    /// <summary>The same loaded family with the ids of the host paired with its ids as <paramref name="link"/> says.</summary>
    internal NestedShape Relinked(LoadedFamily link)
    {
        var copy = (NestedShape)MemberwiseClone();
        copy.Link = link;
        return copy;
    }

    internal required FamilyModel Model { get; init; }

    internal required FamilyFormulas Formulas { get; init; }

    internal required IReadOnlyDictionary<long, double> TypeValues { get; init; }

    // Smoothed free forms retain their original face indices for the placement's materials. Drawings stay as imported.
    internal Lazy<IReadOnlyDictionary<int, (int Index, GeoFace Face)[]>>? RefinedImports { get; init; }

    internal IEnumerable<(int Form, int Index, GeoFace Face)> ImportFaces(bool smooth)
    {
        foreach (int form in Imports)
        {
            var faces = smooth && RefinedImports?.Value.TryGetValue(form, out var refined) == true
                ? refined : Stored[form].Select((face, index) => (Index: index, Face: face));
            foreach (var (index, face) in faces) yield return (form, index, face);
        }
    }

    /// <summary>The numbers of each type of the loaded family; none stands for its one type, that of <see cref="TypeValues"/>.
    /// </summary>
    internal IReadOnlyList<IReadOnlyDictionary<long, double>> Types { get; init; } = [];

    /// <summary>The name of each type of <see cref="Types"/>, which the symbol of an instance of that type is named by.</summary>
    internal IReadOnlyList<string> TypeNames { get; init; } = [];

    /// <summary>The parameter that turns the profile of a loaded family that is one straight sweep through its origin; null for
    /// any other loaded family.</summary>
    internal long? TurnedBy { get; init; }

    /// <summary>The loaded family draws nothing: it holds the form that stands for the face it is placed on and voids that cut it,
    /// and cuts what it is placed on by those voids. <see cref="Voids"/> are the voids, without that form.</summary>
    internal bool IsCutter { get; init; }

    /// <summary>The form that stands for the face the loaded family is placed on: an instance does not draw it (it holds the faces of
    /// the other forms only, as the file stores them); null where there is none.</summary>
    internal int? StandIn { get; init; }

    /// <summary>The voids of a cutter, to be cut out of what it is placed on.</summary>
    internal IReadOnlyList<FamilyExtrusion> Voids { get; init; } = [];

    /// <summary>The model is the relations of the document alone (<see cref="FamilyNested.PrepareRelations"/>): nothing says it
    /// reproduces what the document stores, and no face or solution is taken from it.</summary>
    internal bool RelationsOnly { get; init; }

    /// <summary>The model holds the reference planes of the document and the relations among them alone
    /// (<see cref="FamilyNested.PreparePlanes"/>): it places those planes and draws nothing.</summary>
    internal bool PlanesOnly { get; init; }

    /// <summary>What a loaded family that has instances of its own holds besides its forms; null for any other.</summary>
    internal NestedInner? Inner { get; init; }

    /// <summary>The instances inside the loaded family that are taken as its document stores them, each with where it stands;
    /// <c>Finish</c> is the parameter of the loaded family that gives its faces their material.</summary>
    internal IEnumerable<(FamilyPlacement Placement, CarriedInstance Instance, long? Finish)> Kept => Inner is not { Prepared.Carried: { } carried }
        ? [] : carried.Select(pair => (Inner.Prepared.Model!.Placements.Single(item => item.ElementId == pair.Key), pair.Value, pair.Value.Material));

    /// <summary>The text parameters that a formula reads and the types of the loaded family give differently: an instance is
    /// computed only where its host or its symbol gives each of them.</summary>
    internal IReadOnlyList<long> TypedTexts { get; set; } = [];

    /// <summary>The imported drawings or free forms a loaded family that holds nothing else draws: each is the faces its document stores
    /// (<see cref="Stored"/>), the same in every type, placed where the instance stands.</summary>
    internal IReadOnlyList<int> Imports { get; init; } = [];

    /// <summary>The faces the document of the loaded family stores for each of its forms.</summary>
    internal IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> Stored { get; init; } = new Dictionary<int, IReadOnlyList<GeoFace>>();

    /// <summary>All stored patches of each model face (see <see cref="FamilySavedState.Match"/>).</summary>
    internal IReadOnlyList<(int ElementId, FamilyFaceKey Key, GeoFace Face)> Matched { get; init; } = [];

    /// <summary>The parameter that gives a face of a form its material; null for a painted face and for a form that takes no
    /// material from a parameter.</summary>
    internal long? FinishOf(int form, FamilyFaceKey key) =>
        Model.Extrusions.FirstOrDefault(extrusion => extrusion.ElementId == form) is { } extruded
            ? extruded.Paint?.ContainsKey(key) == true ? null : extruded.MaterialParameterId
            : Model.Revolutions.FirstOrDefault(revolution => revolution.ElementId == form)?.MaterialParameterId
                ?? Model.Sweeps.FirstOrDefault(sweep => sweep.ElementId == form)?.MaterialParameterId;
}

/// <summary>The instances of a loaded family, which is prepared as a family document is: <c>Prepared</c> holds the instances computed
/// from their loaded families and the holds whose offsets are calculated, <c>Records</c> the records they are placed by.</summary>
internal sealed record NestedInner(FamilyPreparation Prepared, FamilyRecords Records);

/// <summary>A placed instance of a loaded family solved for the values of a type of the host: the variables of the loaded family
/// and the point of the host the instance stands at.</summary>
internal sealed record NestedSolution(NestedShape Shape, double[] Positions, double[] Origin)
{
    /// <summary>The forms the loaded family shows at these positions, each revolution turned to its angles.</summary>
    internal FamilyModel Shown { get; init; } = Shape.Model;

    /// <summary>The values of the parameters of the loaded family that the positions are solved for.</summary>
    internal IReadOnlyDictionary<long, double> Values { get; init; } = new Dictionary<long, double>();

    /// <summary>The instances of the loaded family that the values show, solved (<see cref="NestedShape.Inner"/>), with the place
    /// of each among the placements of the model.</summary>
    internal IReadOnlyList<(int Part, FamilyPlacement Placement, NestedSolution Solution)> Inner { get; init; } = [];
}

/// <summary>Computes the shape of an instance of a family loaded into the family: the loaded family is solved for the parameters
/// that the host's type gives it through the associations of the instance, and its faces are placed where the instance stands.
/// Anything the code does not know how to do is refused, never approximated.</summary>
internal static class FamilyNested
{
    private const double Tolerance = 1e-9;
    internal const double SavedTolerance = 1e-6; // feet, and radians, as the saved state is compared

    /// <summary>The records without the associations that give a loaded family a text it does nothing with (see
    /// <see cref="Uses"/>), so no shape follows it.</summary>
    internal static FamilyRecords WithoutIdleTexts(FamilyRecords records, IReadOnlyList<NestedFamilyData>? nested,
        RvtFamilyTypes types, IReadOnlyList<NestedFamilyData>? unshown = null)
    {
        var documents = (nested ?? []).Concat(unshown ?? []).ToList();
        var symbols = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        var instances = records.Instances ?? [];
        var placed = instances.ToDictionary(instance => instance.Id);
        NestedFamilyData? Loaded(long family) => documents.SingleOrDefault(candidate => candidate.Link.HostFamilyId == family);
        var swappedPairs = new Dictionary<(long Saved, long Chosen), Dictionary<long, long>>();
        Dictionary<long, long> Pairs(NestedFamilyData saved, NestedFamilyData chosen)
        {
            var key = (saved.Link.HostFamilyId, chosen.Link.HostFamilyId);
            if (!swappedPairs.TryGetValue(key, out var pairs)) swappedPairs.Add(key, pairs = SwappedPairs(saved, chosen));
            return pairs;
        }
        // The symbols a type of the host gives an instance: the saved and master ones and those choosing its symbol pick.
        var choosing = records.Associations.Where(association => association.ElementPropertyId == -1).ToLookup(association => association.ElementId);
        HashSet<int>? Wanted(FamilyInstanceRecord instance)
        {
            var wanted = new HashSet<int> { instance.SymbolId, instance.MasterSymbolId };
            var choices = TypeSelectors(choosing[instance.Id], symbols.GetValueOrDefault(instance.SymbolId),
                symbols.GetValueOrDefault(instance.MasterSymbolId));
            foreach (var chooser in choices)
                foreach (var type in types.Types)
                    if (type.Parameters.FirstOrDefault(parameter => parameter.Id == chooser.FamilyParameterId)?.Value is int chosen)
                        wanted.Add(chosen);
                    else return null;
            return wanted;
        }
        var wantedByInstance = instances.ToDictionary(instance => instance.Id, Wanted);
        var usedBy = instances.SelectMany(instance => new[] { instance.SymbolId, instance.MasterSymbolId }.Distinct()
                .Select(symbol => (Symbol: symbol, Instance: instance)))
            .ToLookup(item => item.Symbol, item => item.Instance);
        bool Idle(FamilyAssociation association, int symbol, HashSet<int>? wanted)
        {
            if (wanted == null || !GivesText(types, association.FamilyParameterId)
                || !symbols.TryGetValue(symbol, out var original) || Loaded(original.FamilyId) is not { } saved) return false;
            foreach (int active in wanted)
            {
                if (!symbols.TryGetValue(active, out var selected) || Loaded(selected.FamilyId) is not { } loaded) return false;
                var pairs = ReferenceEquals(loaded, saved) ? saved.Link.HostToNested : Pairs(saved, loaded);
                if (!pairs.TryGetValue(association.ElementPropertyId, out long text) || !loaded.Formulas.IsText(text)
                    || Uses(loaded, text)) return false;
            }
            return true;
        }
        // A symbol association is kept where a selectable shape of an instance using the symbol reads the same text.
        HashSet<int>? WantedForSymbol(FamilySymbolRecord symbol)
        {
            var wanted = new HashSet<int> { symbol.Id };
            foreach (var instance in usedBy[symbol.Id])
                if (wantedByInstance[instance.Id] is not { } active) return null;
                else wanted.UnionWith(active);
            return wanted;
        }
        var associations = records.Associations.Where(association =>
            !(placed.TryGetValue(association.ElementId, out var instance) && wantedByInstance[instance.Id] is { } wanted
                && Idle(association, instance.SymbolId, wanted))).ToList();
        var cleanedSymbols = records.Symbols?.Select(symbol =>
        {
            var wanted = WantedForSymbol(symbol);
            var used = symbol.Associations.Where(a => !Idle(a, symbol.Id, wanted)).ToList();
            return used.Count == symbol.Associations.Count ? symbol : symbol with
            {
                Associations = used,
                OriginalAssociations = symbol.OriginalAssociations ?? symbol.Associations,
            };
        }).ToList();
        // A text a loaded family uses is given to it by the text of each type of the host.
        var texts = associations.Concat(cleanedSymbols?.SelectMany(s => s.Associations) ?? []).Select(a => a.FamilyParameterId).Distinct()
            .Where(id => GivesText(types, id))
            .ToDictionary(id => id, id => (IReadOnlyList<string>)[.. types.Types.Select(type => TextOf(type, id)).Distinct()]);
        return records with { Associations = associations, Symbols = cleanedSymbols, HostTexts = texts };
    }

    /// <summary>The bindings of the instances no type shows that move no plane of their loaded family, by element and property.
    /// Of the parameter bound and those calculated from it, the records of the family may name one only to show or hide elements:
    /// a yes/no labels no dimension and counts no array, so what moves the planes is left as saved.</summary>
    internal static HashSet<(int ElementId, long ElementPropertyId)> ShapelessBindings(FamilyRecords records,
        IReadOnlyList<NestedFamilyData> documents)
    {
        var families = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id, symbol => symbol.FamilyId);
        bool Shapeless(int symbol, long property) => families.TryGetValue(symbol, out long family)
            && documents.SingleOrDefault(candidate => candidate.Link.HostFamilyId == family) is { } loaded
            && loaded.Link.HostToNested.TryGetValue(property, out long own) && loaded.Formulas.Defines(own)
            && loaded.Data.Records is { UsedParameters: { } used } inside && loaded.Formulas.CalculatedFrom(own) is { } calculated
            // The records name a parameter with an id wider than 32 bits by another key, which this does not look for.
            && !calculated.Append(own).Any(id => id > int.MaxValue || used.Contains(id) && !OnlyShows(inside, id)
                || (inside.Symbols ?? []).Any(item => item.Associations.Any(passed => passed.FamilyParameterId == id)));
        static bool OnlyShows(FamilyRecords inside, long id)
        {
            var bound = inside.Associations.Where(a => a.FamilyParameterId == id).ToList();
            return bound.Count > 0 && bound.All(a => a.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM);
        }
        var hidden = (records.Instances ?? []).Where(instance => !instance.Shown).ToDictionary(instance => instance.Id);
        return [.. records.Associations.Where(a => hidden.TryGetValue(a.ElementId, out var instance)
                && Shapeless(instance.SymbolId, a.ElementPropertyId) && Shapeless(instance.MasterSymbolId, a.ElementPropertyId))
            .Select(a => (a.ElementId, a.ElementPropertyId))];
    }

    // Whether a loaded family does anything with a text: a formula of it names it, or it passes it on to what it holds.
    private static bool Uses(NestedFamilyData nested, long sourceId) => nested.Formulas.Reads(sourceId)
        || nested.Data.Records is not { } records
        || PassedTextKeys(records).Any(key => SourceParameterId(nested.Data.Types, key) == sourceId);

    private static IEnumerable<long> PassedTextKeys(FamilyRecords records) => records.Associations
        .Concat((records.Symbols ?? []).SelectMany(symbol => symbol.Associations)).Select(passed => passed.FamilyParameterId);

    private static long SourceParameterId(RvtFamilyTypes? types, long key) => types?.SourceParameterIds.GetValueOrDefault(key, key) ?? key;

    /// <summary>The sweeps and extrusions of the loaded family that its saved type does not draw have no stored face to take a style
    /// from. All the faces of a form are of one style, which the file gives by the category of the form and its material (its own, or
    /// a parameter that gives it): a form of the category, the material and the material parameter of a stored form of its kind takes
    /// its style, if every stored form that has them has the one. An extrusion with no such sibling, of a built-in category and with
    /// a material that the host gives, takes the face the loaded document stores for it, when the host has that graphics style for
    /// the same category.</summary>
    internal static NestedPlacementState WithStyleOfCategory(NestedPlacementState state, FamilyRecords records,
        IReadOnlyDictionary<int, (int Material, int Category)>? styles)
    {
        (long Category, long? Material)? Style(int form)
        {
            var stored = records.Sweeps?.FirstOrDefault(sweep => sweep.Id == form);
            // Compare source IDs, including explicit -1 (none). Unresolved references share a key, not an identity.
            var extrusion = records.Extrusions.FirstOrDefault(item => item.Id == form);
            long? category = stored?.CategoryId ?? extrusion?.CategoryId
                ?? records.Referrers.FirstOrDefault(r => r.RecordId == form && r.Field == "GenSweep.m_categoryId")?.TargetId;
            long? material = stored?.MaterialId ?? extrusion?.MaterialId
                ?? records.Referrers.FirstOrDefault(r => r.RecordId == form && r.Field == "GenSweep.m_materialId")?.TargetId;
            return category is long id && id != int.MinValue && material != int.MinValue ? (id, material) : null;
        }
        var sweeps = state.Shape.Model.Sweeps.Select(sweep => (Sweep: sweep, Style: Style(sweep.ElementId)))
            .Where(item => item.Style != null).ToList();
        var added = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(state.Stored);
        foreach (var (sweep, style) in sweeps.Where(item => !state.Stored.ContainsKey((item.Sweep.ElementId, FamilySweepBuilder.SideKey))))
        {
            var like = sweeps.Where(item => item.Style == style && item.Sweep.MaterialParameterId == sweep.MaterialParameterId
                    && state.Stored.ContainsKey((item.Sweep.ElementId, FamilySweepBuilder.SideKey)))
                .Select(item => state.Stored[(item.Sweep.ElementId, FamilySweepBuilder.SideKey)]).ToList();
            if (like.Count > 0 && like.All(face => face.RenderStyleId == like[0].RenderStyleId && face.GeometryStyle == like[0].GeometryStyle
                    && face.NestedRenderStyleId == like[0].NestedRenderStyleId))
                added[(sweep.ElementId, FamilySweepBuilder.SideKey)] = like[0];
        }
        // Paint gives faces of one form a material of their own: a painted form neither gives its style nor takes one.
        var painted = records.Extrusions.Where(item => item.PaintedFaces is { Count: > 0 }).Select(item => item.Id).ToHashSet();
        var extrusions = state.Shape.Model.Extrusions.Where(form => !painted.Contains(form.ElementId))
            .Select(form => (Form: form, Style: Style(form.ElementId))).Where(item => item.Style != null).ToList();
        foreach (var (form, style) in extrusions.Where(item => !state.Stored.Keys.Any(key => key.ElementId == item.Form.ElementId)))
        {
            var like = extrusions.Where(item => item.Style == style && item.Form.MaterialParameterId == form.MaterialParameterId)
                .SelectMany(item => state.Stored.Where(pair => pair.Key.ElementId == item.Form.ElementId).Select(pair => pair.Value)).ToList();
            var own = state.Shape.Matched.Where(item => item.ElementId == form.ElementId).ToList();
            if (like.Count > 0 && like.All(face => face.RenderStyleId == like[0].RenderStyleId && face.GeometryStyle == like[0].GeometryStyle
                    && face.NestedRenderStyleId == like[0].NestedRenderStyleId))
                foreach (var (_, key, _) in own) added[(form.ElementId, key)] = like[0];
            // No stored form of the instance is alike. The style of a built-in category (an id below -1, which is none) is one element
            // in every document, and the material is the one the host gives, so the face of the loaded document serves.
            else if (like.Count == 0 && style!.Value.Category < -1 && form.MaterialParameterId is long given && state.Given.Contains(given))
                foreach (var (_, key, face) in own.Where(item => styles?.TryGetValue(item.Face.GeometryStyle, out var held) == true
                             && held.Category == style.Value.Category))
                    added[(form.ElementId, key)] = face;
        }
        return state with { Stored = added };
    }

    /// <summary>The loaded family as a model, or why it is not computed. The loaded family must have no instances of
    /// its own and only such combinations as <see cref="JoinedOnly"/> takes, and what it stores of its forms and its parameters in its current type must be reproduced by the
    /// model and by its formulas; a loaded family with more than that is refused until it is read.</summary>
    internal static (NestedShape? Shape, RvtFamilyRefusal? Refusal) Prepare(NestedFamilyData nested, RevitFileInfo info,
        Func<GeoFace, int>? materialOf = null)
    {
        string family = nested.Link.OwnerId.ToString(CultureInfo.InvariantCulture);
        (NestedShape?, RvtFamilyRefusal?) No(string code, string detail) => (null, new(code, $"nested family {family}: {detail}"));
        var data = nested.Data;
        if (data.Types is not { Types.Count: > 0 } types)
            return No("unsupported-construct", data.Types == null ? data.TypesError ?? "no types read" : $"{data.Types.Types.Count} types");
        if (data.Records is not { } records) return No("unrecognized-reference", "its records are not read");
        // A text that differs between its types and that a formula reads must be given to each instance (see Values). One
        // that it passes on to what it holds is refused: that is prepared with the text of the current type.
        var differing = DifferingTextKeys(types).ToList();
        if (PassedTextKeys(records).Intersect(differing).Any()) return No("unsupported-construct", "a text it passes on differs between its types");
        (NestedShape?, RvtFamilyRefusal?) WithTexts((NestedShape? Shape, RvtFamilyRefusal? Refusal) result)
        {
            if (result.Shape != null) result.Shape.TypedTexts = [.. differing.Select(key => SourceParameterId(types, key)).Where(nested.Formulas.Reads)];
            return result;
        }
        var (listed, hidden, gaps) = ElementMeshes.FamilyElements(info, data);
        if (gaps.Length > 0) return No("unsupported-construct", "incomplete: " + string.Join(", ", gaps));
        var (model, refusal) = FamilyModelBuilder.Build(records, loaded: true);
        if (model == null) return No(refusal!.Code, refusal.Detail);
        if (ImportsOnly(model, records)) return WithTexts(PrepareImports(nested, info, model, listed, hidden, types));
        if (model.Placements.Count > 0 || model.HeldPlanes.Any(held => held.Offsets.Count > 0))
            return WithTexts(PrepareInstances(nested, info, materialOf, model, records, types));
        if (JoinedOnly(model, records) is { } joinedWhy) return No("unsupported-construct", joinedWhy);

        // The forms of the model are those the saved type lists, and its values show and hide them as the file does. The members of
        // a combination are not listed: the combination is, and what hides it is what hides its solids (a void shows nothing).
        var saved = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]);
        var forms = model.Extrusions.Select(form => (form.ElementId, form.VisibilityParameterId))
            .Concat(model.Revolutions.Select(form => (form.ElementId, form.VisibilityParameterId)))
            .Concat(model.Sweeps.Select(form => (form.ElementId, form.VisibilityParameterId))).ToList();
        var joined = ElementMeshes.CombinationOf(model);
        var cutters = model.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        if (!listed.Select(item => item.Element.Id).Order().SequenceEqual(forms.Select(form => form.ElementId).Where(id => !joined.ContainsKey(id))
                .Concat(model.Combinations.Select(combination => combination.ElementId)).Order())
            || forms.Any(form => !cutters.Contains(form.ElementId)
                && ElementMeshes.IsShown(form.VisibilityParameterId, saved) == hidden.Contains(joined.GetValueOrDefault(form.ElementId, form.ElementId))))
            return No("saved-state-mismatch", "the forms of its type");

        // A loaded family that holds the form standing for its face, cut by voids of its own, and nothing that is drawn, cuts what it
        // is placed on. The stored form is that face already cut and is never drawn: only the voids are compared with their faces.
        // What they do to the host is proven there (FamilyCutForms).
        IReadOnlyList<FamilyExtrusion> voids = [];
        bool cutter = data.HostStandIn is int standIn && data.Elements.Any(fact => fact.ElementId == standIn && fact.DrawsNothing);
        if (cutter)
        {
            int standing = data.HostStandIn!.Value;
            var named = data.Elements.First(fact => fact.ElementId == standing).CutBy ?? [];
            voids = [.. model.UnseenExtrusions.Where(form => form.ElementId != standing)];
            if (model.Extrusions.Count + model.Revolutions.Count + model.Sweeps.Count > 0) return No("unsupported-construct", "a cutter that draws");
            if (model.UnseenExtrusions.All(form => form.ElementId != standing)) return No("unsupported-construct", "the form that stands for its face is not read");
            if (model.UnseenRevolutions.Count + model.UnseenSweeps.Count > 0 || model.VoidCutParameters.Count > 0
                || voids.Count == 0 || voids.Any(form => form.VisibilityParameterId != null || form.MaterialParameterId != null)
                || !voids.Select(form => form.ElementId).Order().SequenceEqual(named.Order()))
                return No("unsupported-construct", "its voids");
            model = model with { UnseenExtrusions = voids };
        }

        if (!cutter && data.HostStandIn is int stands && !CanLeaveOut(model, stands))
            return No("unsupported-construct", "the form that stands for its face is not a plain extrusion");

        var stored = ElementMeshes.StoredFaces(info, listed, model);
        var matched = new List<(int, FamilyFaceKey, GeoFace)>();
        var (read, _, mismatch) = FamilySavedState.Reproduce(model, saved, ElementMeshes.MaterialIn(saved), stored, patches: matched,
            loaded: true);
        if (read == null) return No(mismatch!.Code, mismatch.Detail);
        if (nested.Formulas.CheckStored() is { } wrong) return No("unsupported-construct", "formulas: " + wrong);
        return WithTexts((new NestedShape
        {
            Link = nested.Link, Model = read, Formulas = nested.Formulas, TypeValues = saved, Stored = stored, Matched = matched,
            Types = [.. types.Types.Select(ElementMeshes.ValuesOf)], TypeNames = [.. types.Types.Select(type => type.Name)],
            TurnedBy = TurnedProfile(read, records), IsCutter = cutter, Voids = voids, StandIn = cutter ? null : data.HostStandIn,
        }, null));
    }

    /// <summary>Whether the form that stands for the face a family is placed on can be left out of the faces an instance draws
    /// (<see cref="NestedShape.StandIn"/>): only a plain extrusion is, another kind of form or one joined to a solid would be drawn
    /// all the same.</summary>
    internal static bool CanLeaveOut(FamilyModel model, int standIn) =>
        !model.Revolutions.Any(form => form.ElementId == standIn) && !model.Sweeps.Any(form => form.ElementId == standIn)
        && !model.Combinations.Any(joint => joint.Members.Contains(standIn));

    /// <summary>Whether an instance inside a loaded family that is taken as its document stores it can be drawn with that family: it
    /// is given no number, which would be lost, and it is no imported drawing or model text.</summary>
    internal static bool IsTakenAlong(CarriedInstance instance) => instance.Inputs.Count == 0 && !instance.Drawing;

    /// <summary>Whether an instance inside a loaded family draws plain forms: it cuts nothing and holds no instances of its own (the
    /// instances are read down to one level inside). A face of it that takes its material from a parameter the family holding it gives
    /// it is drawn in that material, and the saved type proves the one it has (see <c>ElementMeshes.ComputedInner</c>).</summary>
    internal static bool DrawsPlainForms(NestedPlacementState state) => !(state.Shape.IsCutter || state.Shape.Inner != null);

    /// <summary>Whether a loaded family holds imported drawings or free forms and nothing else: every instance is an import that no parameter
    /// shows, hides or moves, and no form, join or hold is in it.</summary>
    internal static bool ImportsOnly(FamilyModel model, FamilyRecords records) =>
        model.Placements.Count > 0 && model.Placements.All(placement => records.Imports?.Contains(placement.ElementId) == true
            && placement is { VisibilityParameterId: null, Array: null, Turn: null, Spin: null, Leg: null, Flex: null })
        && model.Extrusions.Count + model.Revolutions.Count + model.Sweeps.Count + model.Combinations.Count + model.HeldPlanes.Count
            + model.UnseenExtrusions.Count + model.UnseenRevolutions.Count + model.UnseenSweeps.Count + model.ProfileFormulas.Count
            + model.CutForms.Count + model.FaceMaterialParameters.Count == 0;

    /// <summary>A loaded family of imported drawings or free forms: they are what its document stores and no type changes them, so an
    /// instance draws those faces where it stands. The document must hold nothing else and the relations of the family must put every
    /// place where the file has it; what the instance does to the planes of the host is then calculated as for any loaded family.</summary>
    private static (NestedShape? Shape, RvtFamilyRefusal? Refusal) PrepareImports(NestedFamilyData nested, RevitFileInfo info,
        FamilyModel model, IReadOnlyList<(Element Element, GeometryData? Body)> listed, IReadOnlySet<int> hidden, RvtFamilyTypes types)
    {
        (NestedShape?, RvtFamilyRefusal?) No(string code, string detail) =>
            (null, new(code, $"nested family {nested.Link.OwnerId.ToString(CultureInfo.InvariantCulture)}: {detail}"));
        var imports = model.Placements.Select(placement => placement.ElementId).Order().ToList();
        if (hidden.Count > 0 || !listed.Select(item => item.Element.Id).Order().SequenceEqual(imports))
            return No("unsupported-construct", "the drawings of the imports");
        var saved = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]);
        var (shown, refusal) = ElementMeshes.ShownModel(model, saved);
        if (shown == null) return No(refusal!.Code, refusal.Detail);
        var solution = FamilySolver.Solve(shown, saved);
        if (solution.Positions is not { } positions) return No(solution.Refusal!.Code, solution.Refusal.Detail);
        if (!positions.Zip(model.Variables).All(pair => Math.Abs(pair.First - pair.Second.Stored) <= SavedTolerance))
            return No("saved-state-mismatch", "the places of the imports");
        var stored = ElementMeshes.StoredFaces(info, listed, model);
        if (imports.Any(import => stored.GetValueOrDefault(import) is not { Count: > 0 }))
            return No("unsupported-construct", "the faces of the imports");
        if (nested.Formulas.CheckStored() is { } wrong) return No("unsupported-construct", "formulas: " + wrong);
        return (new NestedShape
        {
            Link = nested.Link, Model = model, Formulas = nested.Formulas, TypeValues = saved, Stored = stored,
            Types = [.. types.Types.Select(ElementMeshes.ValuesOf)], TypeNames = [.. types.Types.Select(type => type.Name)], Imports = imports,
            RefinedImports = info.FineCircularEdges && nested.Data.Records is { } records && imports.Any(records.FreeForms.Contains)
                ? new(() => imports.Where(records.FreeForms.Contains).ToDictionary(import => import, import => Refine(stored[import]))) : null,
        }, null);

        static (int, GeoFace)[] Refine(IReadOnlyList<GeoFace> faces)
        {
            var indices = new List<int>();
            return SurfaceRefinement.Refine(faces, out _, sourceIndices: indices).Zip(indices, (face, index) => (index, face)).ToArray();
        }
    }

    /// <summary>A loaded family that has instances of its own: it is prepared as a family document is, with the families loaded
    /// into it (<see cref="FamilyData.Nested"/>). Each shown instance must be computed from its loaded family, which draws plain
    /// forms and takes nothing of its material from what this family gives it, and every number a hold of the family calculates
    /// must be one the loaded family places (<see cref="FamilyHeldPlaces"/>). Anything else is refused as it was: the family has
    /// instances of its own.</summary>
    internal static (NestedShape? Shape, RvtFamilyRefusal? Refusal) PrepareInstances(NestedFamilyData nested, RevitFileInfo info,
        Func<GeoFace, int>? materialOf, FamilyModel model, FamilyRecords records, RvtFamilyTypes types)
    {
        (NestedShape?, RvtFamilyRefusal?) No(string detail, string code = "unsupported-construct") =>
            (null, new(code, $"nested family {nested.Link.OwnerId.ToString(CultureInfo.InvariantCulture)}: {detail}"));
        const string Own = "instances of its own";
        // The families loaded into it are read down to a depth; a cutter, an array and an instance that turns have no part here.
        // An array is no part here, but for one of the instances that cut a sweep of the family; no other form is cut here.
        var cutting = model.CutForms.Values.SelectMany(ids => ids).ToHashSet();
        if (materialOf == null || nested.Data.Nested == null || nested.Data.HostStandIn != null
            || model.CutForms.Keys.Any(form => model.Sweeps.All(sweep => sweep.ElementId != form))
            || model.Placements.Any(placement => placement.Array != null && !(cutting.Contains(placement.ElementId) && placement.Array.Cutter)
                || placement.Turn != null || placement.Spin != null || placement.Leg != null) || model.ProfileFormulas.Count > 0
            || JoinedOnly(model, records) != null)
            return No(Own);
        var prepared = ElementMeshes.Modelled(info, materialOf, nested.Data, nested.Data.Types!, loaded: true);
        if (prepared.Model == null) return No(prepared.Refusal!.Detail, prepared.Refusal.Code);
        // A text that moves a held plane is not known here. An instance taken from the file is taken along only where this family
        // gives it nothing but a material; a text or an imported drawing is not.
        if (prepared.Carried?.Values.All(IsTakenAlong) == false || prepared.MovedTexts.Any(text => text != null)) return No(Own);
        // The instances that cut a form of the family are no forms it draws: the cut form is drawn cut (ElementMeshes.DrawnInstance).
        if ((prepared.Nested?.AsEnumerable() ?? []).Any(pair => !DrawsPlainForms(pair.Value) && !(cutting.Contains(pair.Key) && pair.Value.Shape.IsCutter)))
            return No(Own);
        if (nested.Formulas.CheckStored() is { } wrong) return No("formulas: " + wrong);
        return (new NestedShape
        {
            Link = nested.Link, Model = prepared.Model, Formulas = nested.Formulas,
            TypeValues = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]),
            Types = [.. types.Types.Select(ElementMeshes.ValuesOf)], TypeNames = [.. types.Types.Select(type => type.Name)],
            Inner = new(prepared, records),
        }, null);
    }

    /// <summary>Why a loaded family with combinations is not computed, or null: each combination cuts voids out of solids, and
    /// what the instance draws is the cut of each combination (<see cref="Joined"/>) and the other forms as they are. The voids of
    /// a combination are shown always and give no material; its solids are shown and given a material by one parameter each, so
    /// that they are shown together. What decides whether a void cuts is the file's (<see cref="FamilyCombination.Spared"/>);
    /// which faces of a combination take a material, and what a type paints, is not read.</summary>
    internal static string? JoinedOnly(FamilyModel model, FamilyRecords records)
    {
        if (model.Combinations.Count == 0) return null;
        var forms = model.Extrusions.Select(form => (form.ElementId, form.VisibilityParameterId, form.MaterialParameterId))
            .Concat(model.Revolutions.Select(form => (form.ElementId, form.VisibilityParameterId, form.MaterialParameterId)))
            .Concat(model.Sweeps.Select(form => (form.ElementId, form.VisibilityParameterId, form.MaterialParameterId)))
            .ToDictionary(form => form.ElementId);
        bool Alike(IEnumerable<int> solids) => solids.Select(id => (forms[id].VisibilityParameterId, forms[id].MaterialParameterId)).Distinct().Count() == 1;
        if (model.Combinations.Any(combination => combination.Members.Except(combination.Voids).Count() == 0
                || combination.Members.Any(id => !forms.ContainsKey(id))
                || combination.Voids.Any(id => forms[id].VisibilityParameterId != null || forms[id].MaterialParameterId != null)
                || !Alike(combination.Members.Except(combination.Voids)))
            || model.UnseenExtrusions.Count + model.UnseenRevolutions.Count + model.UnseenSweeps.Count > 0
            || model.FaceMaterialParameters.Count > 0 || records.HasPaint)
            return "its combinations";
        return null;
    }

    /// <summary>The loaded family as its relations alone, for a proof that needs none of its geometry (a plane that no relation
    /// names stays at its origin). It is the model of a loaded family that <see cref="Prepare"/> refuses, whatever the reason:
    /// gaps in its geometry, instances of its own, a saved state that is not reproduced. Null when its types, records or
    /// relations are not read.</summary>
    internal static NestedShape? PrepareRelations(NestedFamilyData nested)
    {
        if (nested.Data.Types is not { Types.Count: > 0 } types || nested.Data.Records is not { } records
            || FamilyModelBuilder.Build(records, loaded: true).Model is not { } model)
            return null;
        return new NestedShape
        {
            Link = nested.Link, Model = model, Formulas = nested.Formulas,
            TypeValues = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]),
            Types = [.. types.Types.Select(ElementMeshes.ValuesOf)], TypeNames = [.. types.Types.Select(type => type.Name)],
            TurnedBy = TurnedProfile(model, records),
            RelationsOnly = true,
        };
    }

    // The types and onward associations use local keys; the formula reader and the instance's supplied texts use source ids.
    private static IEnumerable<long> DifferingTextKeys(RvtFamilyTypes types) =>
        types.Types.SelectMany(type => type.Parameters).Where(item => item.StorageType == StorageType.String)
            .Select(item => (long)item.Id).Distinct()
            .Where(key => types.Types.Select(type => TextOf(type, key)).Distinct().Count() > 1);

    /// <summary>The reference planes of a loaded family that is not computed, for an instance that no type shows and of which
    /// only planes are asked: the relations that name planes and levels alone, without forms, lines and instances. Taking relations
    /// away adds no other place for what the rest determines, so a plane they determine is where the whole family has it. That
    /// holds for locked and labelled relations only: an unlocked dimension yields to what was taken away, so it is left out. Without
    /// forms the builder anchors pinned planes and levels alone; a model with a stay, or with a plane left open, is not taken. Null
    /// when it is not such a model.</summary>
    internal static NestedShape? PreparePlanes(NestedFamilyData nested)
    {
        if (nested.Data.Types is not { Types.Count: > 0 } types || nested.Data.Records is not { } records || nested.Formulas.CheckStored() != null
            || DifferingTextKeys(types).Any(key => Uses(nested, SourceParameterId(types, key))))
            return null;
        var planes = records.Planes.ToDictionary(plane => plane.ElementId);
        var dimensions = records.Dimensions.Where(dimension => dimension.References.All(item => planes.ContainsKey(item.ElementId))).ToList();
        static bool UnlockedAlignment(FamilyDimensionRecord dimension) => dimension.IsAlignment
            && dimension.SegmentFlags is [FamilyRules.UnlockedSegmentFlag] && dimension.ParameterIds.All(id => id == -1);
        // Start with plane data, not the full model's metadata: stripped forms cannot have cuts, hosts or sketch relations.
        var alone = new FamilyRecords([.. dimensions.Where(dimension => !UnlockedAlignment(dimension))],
            [], [], [], records.Planes, [], [], [], records.FormulaParameterIds, [])
        {
            SourceIds = records.SourceIds,
        };
        if (FamilyModelBuilder.Build(alone, loaded: true).Model is not { Stays.Count: 0 } built) return null;
        // Dropping a weak alignment must not turn its free planes into unmentioned planes that appear to stay by default.
        var placed = built.Places.Keys.Select(key => key.Item1).ToHashSet();
        if (dimensions.Where(UnlockedAlignment).SelectMany(dimension => dimension.References)
            .Any(item => !placed.Contains(item.ElementId) && planes[item.ElementId] is not ({ Pinned: true } or { ClassName: "Level" })))
            return null;
        var model = built with { Equations = [.. built.Equations.Where(equation => !equation.IsWeak)] };
        var saved = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]);
        if (FamilySolver.Solve(model, saved, asked: [.. model.Places.Values]).Positions is not { } positions
            || !positions.Zip(model.Variables).All(pair => Math.Abs(pair.First - pair.Second.Stored) <= SavedTolerance))
            return null;
        // A built-in parameter is one in every document, so no family record pairs it; the planes may be driven by one.
        var builtIn = types.Types[types.CurrentIndex].Parameters.Select(item => (long)item.Id).Where(id => id < 0);
        return new NestedShape
        {
            Link = nested.Link with { HostToNested = NestedFamilies.WithShared(nested.Link.HostToNested.ToDictionary(), builtIn) },
            Model = model, Formulas = nested.Formulas, TypeValues = saved,
            Types = [.. types.Types.Select(ElementMeshes.ValuesOf)], TypeNames = [.. types.Types.Select(type => type.Name)],
            PlanesOnly = true,
        };
    }

    /// <summary>The parameter that turns the profile of a loaded family that is one straight sweep through its origin, or null.
    /// Which way the angle turns the profile is verified with Revit for a path that runs back along x only.</summary>
    internal static long? TurnedProfile(FamilyModel model, FamilyRecords records) =>
        model is { Extrusions.Count: 0, Revolutions.Count: 0, Sweeps: [{ Closed: false, Turn: null, Path.Count: 2 } sweep] }
        && sweep.Steps is [{ Axis: 0, Way: -1 }]
        && ThroughOrigin(sweep, [.. model.Variables.Select(variable => variable.Stored)])
            ? records.Associations.FirstOrDefault(association => association.ElementId == sweep.ElementId
                && association.ElementPropertyId == (long)BuiltInParameter.PROFILE_ANGLE)?.FamilyParameterId
            : null;

    // Whether the straight path of a sweep runs along an axis through the origin.
    private static bool ThroughOrigin(FamilySweep sweep, IReadOnlyList<double> positions) =>
        sweep.Path.All(point => Enumerable.Range(1, 2).Select(step => (sweep.Steps[0].Axis + step) % 3)
            .All(axis => Math.Abs(positions[axis == 0 ? point.X : axis == 1 ? point.Y : point.Z]) <= SavedTolerance));

    /// <summary>The shape of another loaded family that a parameter choosing the type of an instance gives it, with the parameters
    /// the host gives the instance paired by name, as Revit hands them on from the saved family to the chosen one; null where
    /// what the instance has then is not known. A face of the shape takes the material the document stores for it, so a material
    /// parameter of it must be one the host gives, and the shape is of plain forms only.</summary>
    internal static NestedShape? Swapped(NestedShape shape, NestedShape was, NestedFamilyData saved, NestedFamilyData chosen,
        FamilySymbolRecord symbol, FamilyPlacement placement, FamilyRecords host,
        IReadOnlyDictionary<int, (int Material, int Category)>? styles)
    {
        if (shape is not { Imports.Count: 0, Inner: null, IsCutter: false, TurnedBy: null, Matched.Count: > 0 }
            || shape.Model.Combinations.Count > 0
            || was is not { Imports.Count: 0, Inner: null, IsCutter: false, TurnedBy: null }
            || placement is not { Array: null, Turn: null, Spin: null, Leg: null }
            || saved.Data.Types is not { Types.Count: > 0 } || chosen.Data.Types is not { Types.Count: > 0 })
            return null;
        var pairs = SwappedPairs(saved, chosen);
        var swapped = shape.Relinked(chosen.Link with { HostToNested = pairs });
        // The selector belongs to the original placement, not to the bindings forwarded into the chosen family.
        var own = host.Symbols!.Single(item => item.Id == placement.SymbolId);
        IEnumerable<(long, long)> Bound(IEnumerable<FamilyAssociation> associations) => Paired(associations
            .Where(a => a.ElementPropertyId != -1).Select(a => a with
            { ElementPropertyId = pairs.GetValueOrDefault(a.ElementPropertyId, a.ElementPropertyId) }));
        // An identical binding can be idle on only one side. Check the original bindings too, but only forward the live ones.
        if (!Bound(symbol.Associations).SequenceEqual(Bound(SymbolAssociations(placement, host)))
            && !Bound(symbol.OriginalAssociations ?? symbol.Associations)
                .SequenceEqual(Bound(SymbolAssociations(placement, host, beforePruning: true)))) return null;
        // An instance keeps its own numbers when its type changes, and which those are is not read: each number of the instance
        // that nothing gives must be one the chosen symbol holds, and the same where the saved family had it.
        var given = GivenByHost(swapped, placement with { SymbolId = symbol.Id, MasterSymbolId = symbol.Id }, host);
        var holds = Typed(swapped, symbol);
        var had = Typed(was, own);
        var former = saved.Link.HostToNested.Where(pair => pairs.ContainsKey(pair.Key) && saved.Formulas.Defines(pair.Value))
            .ToLookup(pair => pairs[pair.Key], pair => pair.Value);
        var savedByName = saved.Formulas.Declarations.Values.Where(row => !string.IsNullOrEmpty(row.Name)).ToLookup(row => row.Name);
        foreach (var parameter in chosen.Formulas.Declarations.Values)
        {
            long id = parameter.Id;
            if (!parameter.Instance || given.Contains(id) || parameter.Formula != null || parameter.Reporting)
                continue;
            if (parameter.Storage is not (StorageType.Double or StorageType.Integer))
            {
                // A formula reading an unbound text or element ID would take it from the document, not the instance.
                if (chosen.Formulas.Reads(id)) return null;
                continue;
            }
            // The saved family has it too where one of its parameters is paired with it, by name or by being the same shared one.
            if (!holds.TryGetValue(id, out double value) || !double.IsFinite(value)
                || former[id].Concat(savedByName[parameter.Name].Where(row => SameDeclaration(row, parameter)).Select(row => row.Id))
                    .Any(old => !had.TryGetValue(old, out double before) || before != value))
                return null;
        }
        // The material of a face that a parameter gives is that of the type of the document, unless the host gives it. One the face
        // or its graphics style has is named by an id of the document of the chosen family, which means another element in the host.
        // A graphics style is an element, and the documents of one file do not share ids: the styles of the file hold every one of
        // any document that is read once. One they hold without a material gives none; another is refused.
        if (swapped.Matched.Any(face => (swapped.FinishOf(face.ElementId, face.Key) is long finish ? !given.Contains(finish)
                    : face.Face.RenderStyleId is > 0 || face.Face.NestedRenderStyleId is > 0)
                || face.Face.GeometryStyle > 0 && !(styles != null && styles.TryGetValue(face.Face.GeometryStyle, out var style)
                    && style.Material is -1 or 0)))
            return null;
        return swapped;
    }

    // The parameters of the chosen family paired with the host's: its own pairs, with shared self-pairs it does not define left
    // out, and the saved family's paired by name where the chosen family does not name the host id.
    private static Dictionary<long, long> SwappedPairs(NestedFamilyData saved, NestedFamilyData chosen)
    {
        var pairs = chosen.Link.HostToNested.Where(pair => pair.Key != pair.Value || chosen.Formulas.Defines(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var named = chosen.Formulas.Declarations.Values.Where(row => !string.IsNullOrEmpty(row.Name)).ToLookup(row => row.Name);
        var former = saved.Formulas.Declarations;
        foreach (var (id, inner) in saved.Link.HostToNested)
            if (!pairs.ContainsKey(id) && former.TryGetValue(inner, out var parameter) && named[parameter.Name].ToArray() is [var same]
                && SameDeclaration(parameter, same)
                // One the chosen family calculates or measures takes nothing from the host.
                && same.Formula == null && !same.Reporting)
                pairs.Add(id, same.Id);
        return pairs;
    }

    private static bool SameDeclaration(FamilyFormulas.Row first, FamilyFormulas.Row second) =>
        first.Storage != StorageType.None && first.Storage == second.Storage && first.SpecType == second.SpecType
        && first.Instance == second.Instance;

    private static IEnumerable<(long, long)> Paired(IEnumerable<FamilyAssociation> associations) =>
        associations.Select(association => (association.ElementPropertyId, association.FamilyParameterId)).Distinct().Order();

    // The real numbers a symbol of the loaded family holds, by the parameters of that family.
    private static Dictionary<long, double> Typed(NestedShape shape, FamilySymbolRecord symbol)
    {
        var typed = new Dictionary<long, double>();
        foreach (var (id, value) in symbol.Values)
            if (shape.Link.HostToNested.TryGetValue(id, out long own) && shape.Formulas.IsReal(own)) typed[own] = value;
        // A whole number (a yes/no) is held beside the real one of the same parameter, which is then zero.
        foreach (var (id, value) in symbol.Wholes)
            if (shape.Link.HostToNested.TryGetValue(id, out long own) && shape.Formulas.IsWhole(own)) typed[own] = value;
        return typed;
    }

    /// <summary>The numbers of the types of the loaded family for what a symbol of it does not hold: the types whose numbers are
    /// those of the symbol must agree on the rest. When none is, all of them must, and only the symbol the instance is saved
    /// with (<paramref name="saved"/>), the saved state showing what it is, or a symbol that holds every number of a type, but for
    /// those the host gives, those a formula gives and the default elevation, is taken so. Where they do not agree, the one type
    /// of them that the symbol is named by (<paramref name="name"/>) is the one it stands for. Null otherwise. What the host gives
    /// (<paramref name="given"/>) is no number of the symbol and tells no type apart.</summary>
    internal static IReadOnlyDictionary<long, double>? Untyped(NestedShape shape, IReadOnlyDictionary<long, double> typed,
        IReadOnlyDictionary<long, double> given, bool saved, string? name = null)
    {
        if (shape.Types.Count == 0) return saved ? shape.TypeValues : null;
        var like = shape.Types.Where(type => typed.All(pair => given.ContainsKey(pair.Key)
            || !type.TryGetValue(pair.Key, out double other) || Math.Abs(other - pair.Value) <= Tolerance)).ToList();
        // A symbol is a type itself: the document need not list it, as long as the symbol holds what a type of the family holds.
        var pool = like.Count > 0 ? like : saved || shape.Types.SelectMany(type => type.Keys).All(id => typed.ContainsKey(id)
            || given.ContainsKey(id) || shape.Formulas.Driven.Contains(id) || OnlyPlaces(shape, id)) ? [.. shape.Types] : [];
        if (pool.Count == 0) return null;
        var first = pool[0];
        // What a formula gives is calculated from the rest, whatever a type stores for it.
        var driven = shape.Formulas.Driven;
        if (!pool.Skip(1).Any(type => type.Keys.Union(first.Keys).Any(id => !typed.ContainsKey(id) && !given.ContainsKey(id)
                && !driven.Contains(id) && !OnlyPlaces(shape, id) && (!type.TryGetValue(id, out double one) || !first.TryGetValue(id, out double other) || one != other))))
            return first;
        // A symbol is named as the type it stands for, when one type of the family has that name and holds the numbers of the symbol.
        return name != null && shape.TypeNames.Count == shape.Types.Count
            && Enumerable.Range(0, shape.Types.Count).Where(index => shape.TypeNames[index] == name).ToList() is [var named]
            && like.Contains(shape.Types[named]) ? shape.Types[named] : null;
    }

    /// <summary>Whether a parameter only says where a new instance is put: the default elevation above its work plane, which no
    /// shape follows unless a formula, a dimension or an instance inside the loaded family is given it.</summary>
    internal static bool OnlyPlaces(NestedShape shape, long id) =>
        id == (long)BuiltInParameter.FAMILY_WPB_DEFAULT_ELEVATION && !shape.Formulas.Reads(id)
        && shape.Model.Equations.All(equation => equation.ParameterId != id)
        && (shape.Inner is not { Records: var inside }
            || inside.Associations.Concat((inside.Symbols ?? []).SelectMany(symbol => symbol.Associations))
                .All(association => association.FamilyParameterId != id));

    /// <summary>The loaded family solved for the instance <paramref name="placement"/> at the values of a type of the host
    /// (<paramref name="hostValues"/>) and the positions of the host (<paramref name="hostPositions"/>). A parameter of the loaded
    /// family that the instance or its symbols associate with a host parameter takes the value of that parameter; every other one
    /// is what the type of the loaded family stores, or what its formulas give from those.</summary>
    internal static (NestedSolution? Solution, RvtFamilyRefusal? Refusal) Solve(NestedShape shape, FamilyPlacement placement,
        FamilyRecords host, IReadOnlyDictionary<long, double> hostValues, IReadOnlyList<double> hostPositions,
        IReadOnlyList<int>? asked = null)
    {
        var (values, refusal) = Values(shape, placement, host, hostValues);
        if (values == null) return (null, refusal);
        // What the planes of the host hold stretches it: the number it is given changes by what the relations of the host need.
        if (placement.Flex is { } flex)
            values = new Dictionary<long, double>(values) { [flex.ParameterId] = values[flex.ParameterId] + hostPositions[flex.Variable] };
        return SolveValues(shape, placement, values, hostPositions, asked);
    }

    /// <summary>The loaded family solved for the numbers <paramref name="values"/> of its parameters, as <see cref="Solve"/> does
    /// once it has them.</summary>
    internal static (NestedSolution? Solution, RvtFamilyRefusal? Refusal) SolveValues(NestedShape shape, FamilyPlacement placement,
        IReadOnlyDictionary<long, double> values, IReadOnlyList<double> hostPositions, IReadOnlyList<int>? asked = null)
    {
        var shown = ElementMeshes.ShownModel(shape.Model, values).Shown!;
        // The variables asked for must be determined too, like those the forms stand on.
        var solution = FamilySolver.Solve(shown, values, asked: asked);
        if (solution.Positions is not { } positions) return (null, solution.Refusal);
        // A host may read any place of the loaded family: one that depends on a choice nothing shows is no place it can read.
        if (shape.Model.Places.Values.Any(solution.Unsettled.Contains)) return (null, new("underdetermined", "a place of the loaded family"));
        if (FamilyContourChecks.Check(shown, positions, values) is { } degenerate) return (null, degenerate);
        // The instances of the loaded family that these values show, each solved for what the loaded family gives it.
        var inner = new List<(int, FamilyPlacement, NestedSolution)>();
        if (shape.Inner is { } inside)
            for (int part = 0; part < shape.Model.Placements.Count; part++)
            {
                var own = shape.Model.Placements[part];
                if (!ElementMeshes.IsShown(own, values)) continue;
                // One taken from the file takes no number of the family; it is drawn with it (ElementMeshes.DrawnInstance).
                if (inside.Prepared.Carried?.ContainsKey(own.ElementId) == true) continue;
                if (inside.Prepared.Nested?.GetValueOrDefault(own.ElementId) is not { } state)
                    return (null, new("unsupported-construct", $"instance {own.ElementId} of nested family {shape.Link.OwnerId}"));
                // A parameter of the loaded family may choose a symbol of another family for the instance.
                var (chosen, standing) = state.For(own, inside.Records, values);
                var (placed, why) = Solve(chosen.Shape, standing, inside.Records, values, positions);
                if (placed == null) return (null, why);
                inner.Add((part, standing, placed));
            }
        // An instance that stands at no point of the host (one no type shows) is solved in its own frame, at its origin.
        return (new NestedSolution(shape, positions, placement.Origin.Count == 0 ? [0, 0, 0] : [.. placement.Origin.Select(variable => hostPositions[variable])])
        {
            Shown = shown, Values = values, Inner = inner,
        }, null);
    }

    /// <summary>The values of the parameters of the loaded family for the instance <paramref name="placement"/> at the values of a
    /// type of the host, as <see cref="Solve"/> takes them; they depend on no position of the host. With <paramref name="stretch"/>
    /// the number of that parameter is changed before the formulas are calculated, as if a type had given it that much more.</summary>
    internal static (IReadOnlyDictionary<long, double>? Values, RvtFamilyRefusal? Refusal) Values(NestedShape shape,
        FamilyPlacement placement, FamilyRecords host, IReadOnlyDictionary<long, double> hostValues, (long Parameter, double Change)? stretch = null)
    {
        (IReadOnlyDictionary<long, double>?, RvtFamilyRefusal?) No(string code, string detail) => (null, new(code, detail));
        string instance = placement.ElementId.ToString(CultureInfo.InvariantCulture);
        if (!IsRotation(placement.Basis)) return No("unsupported-construct", $"instance {instance} is not placed by a rotation or a mirror");

        var input = new Dictionary<long, double>();
        var texts = new Dictionary<long, string>();
        int chosen = placement.SymbolId;
        long chooser = 0;
        foreach (var association in AssociationsOf(placement, host))
        {
            if (placement.SelectionResolved && association.ElementPropertyId == -1) continue;
            // How high the instance stands is a relation of the host's model, not a number of the loaded family.
            if (association.ElementPropertyId == (long)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM
                && host.Instances?.FirstOrDefault(item => item.Id == placement.ElementId) is { } raised
                && host.OffsetFromLevel(raised, out _, out _))
                continue;
            string parameter = association.FamilyParameterId.ToString(CultureInfo.InvariantCulture);
            if (!hostValues.TryGetValue(association.FamilyParameterId, out double value)) return No("underdetermined", parameter);
            // A text of the host is the place of that text among those of the types (see FamilyRecords.HostTexts).
            if (host.HostTexts.TryGetValue(association.FamilyParameterId, out var hostTexts))
            {
                if (!shape.Link.HostToNested.TryGetValue(association.ElementPropertyId, out long textual) || !shape.Formulas.IsText(textual)
                    || (int)value < 0 || (int)value >= hostTexts.Count)
                    return No("unrecognized-reference", $"association {association.ElementPropertyId} of instance {instance}");
                string given = hostTexts[(int)value];
                if (texts.TryGetValue(textual, out string? other) && other != given)
                    return No("unsupported-construct", $"two parameters of the host give parameter {textual} of the loaded family");
                texts[textual] = given;
                continue;
            }
            // A parameter of the host that chooses the type of the loaded family gives the element the instance is of.
            if (association.ElementPropertyId == -1)
            {
                if (value != placement.SymbolId && value != placement.MasterSymbolId)
                {
                    // Two parameters that choose different symbols for one instance give it no one type: refused in either order.
                    if (chooser != 0 && chosen != (int)value)
                        return No("unsupported-construct", $"parameters {chooser} and {association.FamilyParameterId} choose different types for instance {instance}");
                    (chosen, chooser) = ((int)value, association.FamilyParameterId);
                }
                continue;
            }
            // A shared parameter is paired with itself whether or not the loaded family has it.
            if (!Binds(shape.Link, shape.Formulas, association.ElementPropertyId, out long target))
                return No("unrecognized-reference", $"association {association.ElementPropertyId} of instance {instance}");
            if (input.TryGetValue(target, out double known) && known != value)
                return No("unsupported-construct", $"two parameters of the host give parameter {target} of the loaded family");
            input[target] = value;
        }

        var symbols = host.Symbols!.Where(symbol => symbol.Id == chosen && symbol.FamilyId == shape.Link.HostFamilyId).ToList();
        if (symbols is not [var taken])
            return No("unsupported-construct", $"parameter {chooser} chooses another type for instance {instance}");
        var reporting = shape.Formulas.Reporting;
        // Keep the symbol's original texts for stale formulas, even where the host supplies the effective text.
        var fromSymbol = new Dictionary<long, string>();
        HashSet<long>? ambiguous = null;
        foreach (var (id, text) in taken.Texts)
            if (shape.Link.HostToNested.TryGetValue(id, out long own) && shape.Formulas.IsText(own) && ambiguous?.Contains(own) != true)
            {
                if (fromSymbol.TryGetValue(own, out var other) && other != text)
                {
                    if (!texts.ContainsKey(own))
                        return No("unsupported-construct", $"two parameters of the symbol give parameter {own} of the loaded family");
                    // The host resolves the effective text, but neither stored value is a reliable baseline.
                    fromSymbol.Remove(own);
                    (ambiguous ??= []).Add(own);
                    continue;
                }
                fromSymbol[own] = text;
            }
        foreach (var (id, text) in fromSymbol) texts.TryAdd(id, text);
        if (shape.TypedTexts.Any(id => !texts.ContainsKey(id)))
            return No("unsupported-construct", $"a text of instance {instance} differs between the types of its family");
        var typed = Typed(shape, taken);
        // Resolving a replacement selector does not prove the replacement symbol's stored values. Imported drawings
        // still use their document's checked placement and fixed geometry, not recomputed forms.
        bool savedSymbol = chosen == placement.SymbolId && (!placement.SelectionResolved || shape.Imports.Count > 0);
        if (Untyped(shape, typed, input, savedSymbol, taken.Name) is not { } untyped)
            return No("unsupported-construct", $"{shape.Types.Count} types of the family of instance {instance}");
        if (chosen != placement.SymbolId)
        {
            // Both saved symbols contributed to input. Instance bindings survive the switch independently.
            var own = host.Symbols!.Single(symbol => symbol.Id == placement.SymbolId);
            // An identical binding can be idle for one of the two symbols only, so the bindings the file has count too. Every
            // one the chosen family reads is kept on the saved symbol, whose bindings are the ones forwarded.
            if (!Paired(taken.Associations).SequenceEqual(Paired(SymbolAssociations(placement, host)))
                && !Paired(taken.OriginalAssociations ?? taken.Associations)
                    .SequenceEqual(Paired(SymbolAssociations(placement, host, beforePruning: true))))
                return No("unsupported-construct", $"the type chosen for instance {instance} has other parameters associated");
            // An instance keeps its own numbers when its type changes, and which those are is not read: what the chosen symbol
            // does not hold must be what the saved one gives.
            // So must a text a formula reads: without it the formula would take the one of the document, which is of another type.
            if (own.Texts.Keys.Any(id => shape.Link.HostToNested.TryGetValue(id, out long text) && shape.Formulas.IsText(text)
                    && !texts.ContainsKey(text) && shape.Formulas.Reads(text)))
                return No("unsupported-construct", $"the type chosen for instance {instance} may not change what the instance has");
            var held = Typed(shape, own);
            var driven = shape.Formulas.Driven;
            if (Untyped(shape, held, input, true, own.Name) is not { } kept
                || kept.Keys.Union(held.Keys).Union(untyped.Keys).Any(id => !typed.ContainsKey(id) && shape.Formulas.IsInstance(id)
                    && !input.ContainsKey(id) && !reporting.Contains(id) && !driven.Contains(id)
                    && !(untyped.TryGetValue(id, out double after)
                        && (held.TryGetValue(id, out double before) || kept.TryGetValue(id, out before)) && before == after)))
                return No("unsupported-construct", $"the type chosen for instance {instance} may not change what the instance has");
        }
        double? Given(long id)
        {
            double? number = input.TryGetValue(id, out double value) ? value
                : reporting.Contains(id) ? null
                : typed.TryGetValue(id, out double stored) || untyped.TryGetValue(id, out stored) ? stored : null;
            return number is double base_ && stretch is { } change && change.Parameter == id ? base_ + change.Change : number;
        }
        var (values, refusal) = shape.Formulas.Evaluate(Given, text: id => texts.GetValueOrDefault(id), skipMeasured: true);
        if (values == null) return (null, refusal);
        if (chosen == placement.SymbolId)
        {
            var (keeping, stale) = Stale(shape, typed, untyped, input, values, texts, fromSymbol);
            if (stale != null) return (null, stale);
            if (keeping.Count > 0)
            {
                (values, refusal) = shape.Formulas.Evaluate(Given, text: id => texts.GetValueOrDefault(id), skipMeasured: true,
                    kept: id => keeping.TryGetValue(id, out double number) ? number : null);
                if (values == null) return (null, refusal);
            }
        }
        // Where the loaded family places what its instances hold is calculated for these numbers, as a family document does.
        if (shape.Inner is { } inside && inside.Prepared.HeldCalcs.Count > 0)
        {
            var calculated = new Dictionary<long, double>(values);
            var stored = shape.Model.Variables.Select(variable => variable.Stored).ToArray();
            foreach (var calc in inside.Prepared.HeldCalcs)
            {
                if (FamilyHeldPlaces.OffsetsAt(calc, inside.Records, calculated, shape.TypeValues, stored) is not { } found)
                    return No("unsupported-construct", calc.Held.Detail);
                for (int i = 0; i < found.Length; i++) calculated[calc.Ids[i]] = found[i];
            }
            values = calculated;
        }
        // As in a family document: which faces a material given this way goes on is not read.
        if (shape.Model.FaceMaterialParameters.Any(parameter => !values.TryGetValue(parameter, out double material) || material != -1))
            return No("unsupported-construct", "material of the faces of a form");
        // An array of the loaded family takes only the counts its document stores the members for, as one of the host does.
        if (shape.Inner?.Prepared.UnstoredCount(values) is { } uncounted) return (null, uncounted);
        // The angle a symbol gives the profile turns the instance (see Turned); the one a host parameter gives does not.
        long? turnedBy = shape.TurnedBy is long turning && !input.ContainsKey(turning) ? turning : null;
        // What the loaded family holds as saved is where it stands only while it is given what its saved type gives.
        if (shape.Model.HeldPlanes.FirstOrDefault(plane => plane.Inputs.Any(id =>
                id != turnedBy && values.GetValueOrDefault(id) != shape.TypeValues.GetValueOrDefault(id))) is { } moved)
            return No("unsupported-construct", moved.Detail);
        var shown = ElementMeshes.ShownModel(shape.Model, values);
        if (shown.Refusal is { } untaken) return (null, untaken);
        if (turnedBy is long angle)
        {
            // The instance is turned once, as the symbol it is saved with has the profile: every type must turn it as far.
            var saved = host.Symbols!.Single(symbol => symbol.Id == placement.SymbolId);
            double turned = Typed(shape, saved).GetValueOrDefault(angle, shape.TypeValues.GetValueOrDefault(angle));
            if (values.GetValueOrDefault(angle) != turned)
                return No("unsupported-construct", $"the type chosen for instance {instance} turns its profile");
            // Turning the instance turns the profile only about a path through the origin.
            if (FamilySolver.Solve(shown.Shown!, values) is { Positions: { } positions }
                && !ThroughOrigin(shape.Model.Sweeps[0], positions))
                return No("unsupported-construct", $"instance {instance} turns its profile about a path beside its origin");
        }
        return (values, null);
    }

    /// <summary>The numbers a symbol holds for parameters that have a formula and that the host gives too, where the formula no
    /// longer gives that number for the numbers of the symbol, while nothing the formula reads differs from them: Revit was seen to
    /// keep such a number and to calculate the formula again once something it reads changes. What the host gives such a parameter
    /// never was seen to count; where it is another number than the one kept, which of the two holds is not known.</summary>
    private static (Dictionary<long, double> Kept, RvtFamilyRefusal? Refusal) Stale(NestedShape shape,
        IReadOnlyDictionary<long, double> typed, IReadOnlyDictionary<long, double> untyped, IReadOnlyDictionary<long, double> given,
        IReadOnlyDictionary<long, double> values, IReadOnlyDictionary<long, string> texts, IReadOnlyDictionary<long, string> held)
    {
        var kept = new Dictionary<long, double>();
        var driven = shape.Formulas.Driven;
        var candidates = given.Keys.Where(id => driven.Contains(id) && typed.ContainsKey(id)).ToList();
        if (candidates.Count == 0) return (kept, null);
        var (saved, _) = shape.Formulas.Evaluate(
            id => typed.TryGetValue(id, out double number) || untyped.TryGetValue(id, out number) ? number : null,
            text: id => held.GetValueOrDefault(id), skipMeasured: true);
        if (saved == null) return (kept, null);
        foreach (long id in candidates)
        {
            if (!saved.TryGetValue(id, out double calculated) || Math.Abs(calculated - typed[id]) <= Tolerance) continue;
            if (shape.Formulas.ReadsOf(id).Any(read => shape.Formulas.IsText(read)
                    ? texts.GetValueOrDefault(read) != held.GetValueOrDefault(read)
                    : values.TryGetValue(read, out double now) != saved.TryGetValue(read, out double before)
                        || Math.Abs(now - before) > Tolerance)) continue;
            if (Math.Abs(given[id] - typed[id]) > Tolerance)
                return (kept, new("unsupported-construct", $"parameter {id} differs from its formula in the type of an instance"));
            kept[id] = typed[id];
        }
        // A formula read on the way that the symbol itself departs from, and that is not kept, leaves unknown what was read.
        bool Departs(long read) => driven.Contains(read) && !kept.ContainsKey(read) && typed.TryGetValue(read, out double own)
            && saved.TryGetValue(read, out double calculated) && Math.Abs(calculated - own) > Tolerance;
        foreach (long id in kept.Keys)
            if (shape.Formulas.ReadsOf(id).Any(Departs))
                return (kept, new("unsupported-construct", $"parameter {id} reads a formula that differs in the type of an instance"));
        return (kept, null);
    }

    /// <summary>The instance <paramref name="placement"/> stood as its symbol has the profile. A loaded family that is one
    /// straight sweep through its origin takes the angle of its profile from the symbol, which is the whole family turned about
    /// the path; the same placement when nothing turns it.</summary>
    internal static FamilyPlacement Turned(NestedShape shape, FamilyPlacement placement, FamilyRecords host)
    {
        if (shape.TurnedBy is not long turnedBy || GivenByHost(shape, placement, host).Contains(turnedBy)
            || !Typed(shape, host.Symbols!.Single(item => item.Id == placement.SymbolId)).TryGetValue(turnedBy, out double angle))
            return placement;
        // The angle of the profile turns it the other way round the path than the angle of a basis turns.
        double turn = shape.TypeValues.GetValueOrDefault(turnedBy) - angle;
        if (Math.Abs(turn) <= Tolerance) return placement;
        int axis = shape.Model.Sweeps[0].Steps[0].Axis, u = (axis + 1) % 3, v = (axis + 2) % 3;
        double cos = Math.Cos(turn), sin = Math.Sin(turn);
        // A quarter turn lays the axes on axes exactly.
        if (Math.Abs(sin) <= Tolerance) sin = 0;
        if (Math.Abs(cos) <= Tolerance) cos = 0;
        var basis = placement.Basis.Select(image => image.ToArray()).ToArray();
        for (int i = 0; i < 3; i++)
        {
            basis[u][i] = cos * placement.Basis[u][i] + sin * placement.Basis[v][i];
            basis[v][i] = -sin * placement.Basis[u][i] + cos * placement.Basis[v][i];
        }
        return placement with { Basis = basis };
    }

    /// <summary>The parameters of the loaded family that a symbol of it holds a number for: those of its types, which no instance
    /// changes by itself.</summary>
    internal static HashSet<long> HeldBySymbols(NestedShape shape, FamilyRecords host) =>
        [.. host.Symbols!.Where(symbol => symbol.FamilyId == shape.Link.HostFamilyId).SelectMany(symbol => Typed(shape, symbol).Keys)];

    /// <summary>The symbol an instance is of for the numbers of a type of its host: the one a parameter that chooses its type gives it,
    /// or the one it is saved with.</summary>
    /// <remarks>Null when two selectors choose different symbols: no one type is chosen then, and <see cref="Values"/> refuses it.</remarks>
    internal static int? Chosen(FamilyPlacement placement, FamilyRecords host, IReadOnlyDictionary<long, double> values)
    {
        int chosen = placement.SymbolId;
        bool picked = false;
        foreach (var association in TypeSelectors(placement, host))
        {
            // Leave an unresolved choice on the original placement, where Values reports the missing input.
            if (!values.TryGetValue(association.FamilyParameterId, out double value)) return placement.SymbolId;
            if (value == placement.SymbolId || value == placement.MasterSymbolId) continue;
            // Which selector comes last must not decide the type.
            if (picked && chosen != (int)value) return null;
            (chosen, picked) = ((int)value, true);
        }
        return chosen;
    }

    internal static IEnumerable<FamilyAssociation> TypeSelectors(FamilyPlacement placement, FamilyRecords host) =>
        TypeSelectors(host.Associations.Where(a => a.ElementId == placement.ElementId),
            host.Symbols?.FirstOrDefault(symbol => symbol.Id == placement.SymbolId),
            host.Symbols?.FirstOrDefault(symbol => symbol.Id == placement.MasterSymbolId));

    /// <summary>Selectors in evaluation order: the instance, its saved symbol and its master symbol.</summary>
    internal static IEnumerable<FamilyAssociation> TypeSelectors(IEnumerable<FamilyAssociation> instance,
        FamilySymbolRecord? saved, FamilySymbolRecord? master) => instance.Concat(saved?.Associations ?? [])
        .Concat(saved?.Id == master?.Id ? [] : master?.Associations ?? []).Where(a => a.ElementPropertyId == -1).Distinct();

    /// <summary>The parameters of the loaded family that parameters of the host give the instance.</summary>
    internal static HashSet<long> GivenByHost(NestedShape shape, FamilyPlacement placement, FamilyRecords host) =>
        [.. AssociationsOf(placement, host).Where(association => association.ElementPropertyId != -1
                && shape.Link.HostToNested.ContainsKey(association.ElementPropertyId))
            .Select(association => shape.Link.HostToNested[association.ElementPropertyId])];

    /// <summary>The instance <paramref name="placement"/> as the file stores it, for a loaded family that is not computed
    /// (<paramref name="why"/>): its stored faces <paramref name="held"/>, which stay as they are for every type of the host that
    /// gives the instance the numbers the saved type does, moved with the instance; or null. What the file stores for the saved
    /// type is the shape of the instance whatever its loaded family says, so the family is not compared with it. What would still
    /// change the shape is refused: a number no type tells apart (<see cref="TellsApart"/>), a stand that is neither a rotation nor
    /// a mirror, faces that are no faces, and a cut or a join (<paramref name="cutOrJoined"/>), which may be by forms of the host
    /// that move relative to the instance.</summary>
    internal static CarriedInstance? Carry(FamilyPlacement placement, FamilyRecords host, RvtFamilyTypes types,
        IReadOnlyList<GeoFace> held, RvtFamilyRefusal why, bool cutOrJoined, CarriedMaterials materials, Func<GeoFace, int> materialOf)
    {
        if (cutOrJoined || held.Count == 0 || !IsRotation(placement.Basis) || !held.All(Sound)) return null;
        // A painted region of a stored face is drawn as a face of its own.
        if (FamilyCombine.InRegions(held, materialOf) is not { } parted) return null;
        held = parted;
        var saved = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]);
        var numbers = types.Types.Select(ElementMeshes.ValuesOf).ToList();
        // The faces keep what the saved type gives them, and a type that gives the parameter another number gives the faces another
        // material only: the material of the saved type is what the stored faces show.
        if (materials.Parameter is long chosen && (!saved.TryGetValue(chosen, out double chosenSaved)
                || held.Any(face => materialOf(face) != materialOf(ElementMeshes.Finished(face, (int)chosenSaved)))
                || held.Select(face => materialOf(ElementMeshes.Finished(face, null))).Distinct().Count() > 1))
            return null;
        var inputs = new Dictionary<long, double?>();
        foreach (var association in AssociationsOf(placement, host))
        {
            long parameter = association.FamilyParameterId;
            if (materials.OnlyMaterial.Contains(parameter)) continue;
            if (!TellsApart(types, numbers, parameter)) return null;
            inputs[parameter] = saved.TryGetValue(parameter, out double value) ? value : null;
        }
        return new CarriedInstance(held, inputs, why) { Material = materials.Parameter };
    }

    /// <summary>The parameters of the host that an instance of a loaded family is given and the loaded family reads for the material of
    /// its forms at most (<c>OnlyMaterial</c>): no shape depends on them, and what a type gives one changes the material of
    /// the faces of those forms only. <c>Parameter</c> is the one of them that gives the material of every form the instance draws,
    /// so that every face of it takes that material; null where no form drawn takes one the host gives.</summary>
    internal sealed record CarriedMaterials(IReadOnlySet<long> OnlyMaterial, long? Parameter)
    {
        internal static readonly CarriedMaterials None = new(new HashSet<long>(), null);
    }

    /// <summary>The model with the planes it holds as saved for <paramref name="element"/> no longer moved by <paramref name="inputs"/>.</summary>
    internal static FamilyModel WithoutInputs(FamilyModel model, int element, IReadOnlySet<long> inputs) => inputs.Count == 0 ? model
        : model with { HeldPlanes = [.. model.HeldPlanes.Select(plane => plane.ElementId != element ? plane
            : plane with { Inputs = [.. plane.Inputs.Where(input => !inputs.Contains(input))] })] };

    /// <summary>The <see cref="CarriedMaterials"/> of the instance <paramref name="placement"/> of the loaded family
    /// <paramref name="data"/>: the listed forms, including ones hidden in the document whose visibility may differ in the instance.
    /// None where the records of the loaded family are not all read, as one that is not may read any parameter.</summary>
    internal static CarriedMaterials MaterialsOf(NestedFamilyData data, RevitFileInfo info, FamilyPlacement placement, FamilyRecords host)
    {
        var (listed, hidden, gaps) = ElementMeshes.FamilyElements(info, data.Data);
        if (!data.Data.ElementRecordsRead || gaps.Length > 0 || data.Data.Records is not { } inside) return CarriedMaterials.None;
        var drawn = listed.Select(item => item.Element.Id).Where(id => !hidden.Contains(id) && id != data.Data.HostStandIn).ToHashSet();
        if (data.Data.HostStandIn is int standIn) hidden.Remove(standIn);
        var types = data.Data.Types;
        var saved = types is { Types.Count: > 0 } ? ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]) : null;
        var driven = data.Formulas.Driven;
        var reporting = data.Formulas.Reporting;
        var bound = data.Link.HostToNested.Keys.Where(property => Binds(data.Link, data.Formulas, property, out _))
            .ToDictionary(property => property, property => data.Link.HostToNested[property]);
        return MaterialsOf(inside, data.Formulas.CalculatedFrom, bound, drawn, placement, host, hidden,
            types is { Types.Count: 1 }, saved, id => !data.Formulas.IsWhole(id) || data.Formulas.IsInstance(id) || driven.Contains(id) || reporting.Contains(id));
    }

    // The parameter of the loaded family that a property of its instance gives. A shared parameter is paired with itself whether
    // or not the loaded family has it, and gives nothing where it has not.
    private static bool Binds(LoadedFamily link, FamilyFormulas formulas, long property, out long target) =>
        link.HostToNested.TryGetValue(property, out target) && (target != property || formulas.Defines(target));

    /// <summary>A parameter is only a material where every use of it in the loaded family (<paramref name="inside"/>), if any, is the
    /// material of an element: the family reads it nowhere else (no dimension, label, visibility or lookup names it, no loaded family
    /// inside it follows it, and nothing reads what formulas calculate from it) and holds no paint. Repaint only where every form
    /// that could be drawn takes that one material parameter. A form hidden in the loaded document is still possible unless the
    /// instance keeps it hidden.</summary>
    internal static CarriedMaterials MaterialsOf(FamilyRecords inside, Func<long, IReadOnlySet<long>?> calculatedFrom, IReadOnlyDictionary<long, long> hostToNested,
        IReadOnlyCollection<int> drawn, FamilyPlacement placement, FamilyRecords host, IReadOnlySet<int>? hidden = null,
        bool singleType = false, IReadOnlyDictionary<long, double>? saved = null, Func<long, bool>? variableVisibility = null)
    {
        const long material = (long)BuiltInParameter.MATERIAL_ID_PARAM;
        if (inside.UsedParameters is not { } used || inside.HasPaint || host.HasPaint || ElementMeshes.Followed(inside) is not { } followed
            || drawn.Count == 0)
            return CarriedMaterials.None;
        var associations = AssociationsOf(placement, host).ToList();
        var symbols = host.Symbols!.Where(symbol => symbol.Id == placement.SymbolId || symbol.Id == placement.MasterSymbolId).ToList();
        var visibility = inside.Associations.Where(association => association.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM
                && hidden?.Contains(association.ElementId) == true)
            .ToLookup(association => association.ElementId, association => association.FamilyParameterId);
        bool StaysHidden(int element)
        {
            if (visibility[element].Distinct().ToList() is not [var parameter] || variableVisibility?.Invoke(parameter) == true)
                return false;
            bool GivesVisibility(long property) => hostToNested.TryGetValue(property, out long nested) && nested == parameter;
            if (associations.Any(association => GivesVisibility(association.ElementPropertyId))) return false;
            var properties = hostToNested.Keys.Where(GivesVisibility).ToList();
            if (symbols.Any(symbol => properties.Any(property => symbol.Values.ContainsKey(property) && !symbol.Wholes.ContainsKey(property))))
                return false;
            var wholes = symbols.SelectMany(symbol => properties.Where(symbol.Wholes.ContainsKey)
                .Select(property => (symbol.Id, Value: symbol.Wholes[property]))).ToList();
            double? stored = saved != null && saved.TryGetValue(parameter, out double number) ? number : null;
            if (stored is not (null or 0)) return false;
            // With no symbol value to override the document, an ordinary type parameter of a single type keeps its saved state.
            if (wholes.Count == 0) return singleType;
            return stored == 0 && wholes.Any(value => value.Id == placement.SymbolId) && wholes.All(value => value.Value == stored);
        }
        // A wide id has another number in the records than in the formulas, so what reads it is not found.
        bool Unread(long parameter) => parameter <= int.MaxValue && !used.Contains(parameter) && !followed.Contains(parameter);
        bool Unused(long parameter) => Unread(parameter) && inside.Associations.All(association => association.FamilyParameterId != parameter);
        // What formulas calculate from it is read by nothing either, not even as a material.
        bool Only(long parameter) => Unread(parameter) && calculatedFrom(parameter)?.All(Unused) == true
            && inside.Associations.Where(association => association.FamilyParameterId == parameter)
                .All(association => association.ElementPropertyId == material);
        // What each parameter of the host is given to in the loaded family.
        var given = associations.GroupBy(association => association.FamilyParameterId).ToDictionary(group => group.Key,
            group => group.Select(association => association.ElementPropertyId != -1
                && hostToNested.TryGetValue(association.ElementPropertyId, out long nested) ? nested : (long?)null).ToList());
        var only = given.Where(pair => pair.Value.All(nested => nested is long own && Only(own))).Select(pair => pair.Key).ToHashSet();
        // What nothing at all reads stays no input where the materials of the faces are not told.
        var untold = new CarriedMaterials(only.Where(parameter => given[parameter].All(nested => Unused(nested!.Value))).ToHashSet(), null);
        // Include any listed form that might be drawn, even if the saved document hides it.
        var possible = hidden == null ? drawn : drawn.Concat(hidden.Where(id => !StaysHidden(id)));
        var taken = possible.Select(id => inside.Associations.Where(association => association.ElementId == id && association.ElementPropertyId == material)
            .Select(association => association.FamilyParameterId).Distinct().ToList()).ToList();
        // Some drawn elements with a material parameter and some without, or two of them, leave a face of the instance unplaced.
        if (taken.Any(own => own.Count > 1) || taken.Any(own => own.Count == 0) && taken.Any(own => own.Count == 1)
            || taken.Where(own => own.Count == 1).Select(own => own[0]).Distinct().Count() > 1)
            return untold;
        if (taken.All(own => own.Count == 0)) return new(only, null);
        long one = taken[0][0];
        // Parameters of the host that give the loaded family that material: one, or the instance stays as it was.
        var givers = given.Where(pair => pair.Value.Contains(one)).Select(pair => pair.Key).ToList();
        if (givers.Count == 0) return new(only, null);
        return givers.Count == 1 && only.Contains(givers[0]) ? new(only, givers[0]) : untold;
    }

    // A face with a normal and corners of three finite numbers each, and no empty ring.
    private static bool Sound(GeoFace face) =>
        face.Normal.Length == 3 && face.Normal.All(double.IsFinite)
        && face.OuterVertices is { Count: >= 3 } outer
        && (face.InnerVertices ?? []).Prepend(outer).All(ring => ring.Count > 0 && ring.All(point => point.Length == 3 && point.All(double.IsFinite)));

    /// <summary>The rotation that takes a stand <paramref name="saved"/> to the stand <paramref name="stood"/> of the same instance
    /// (row by row, nine numbers), empty when they are one; null when either is no rotation or the motion between them is a mirror,
    /// which no rigid motion carries.</summary>
    internal static double[]? RotationBetween(double[][] saved, double[][] stood)
    {
        if (!IsRotation(saved) || !IsRotation(stood)) return null;
        if (saved.SelectMany(image => image).SequenceEqual(stood.SelectMany(image => image))) return [];
        double[][] motion = [.. Enumerable.Range(0, 3).Select(row => (double[])[.. Enumerable.Range(0, 3)
            .Select(column => Enumerable.Range(0, 3).Sum(k => stood[k][row] * saved[k][column]))])];
        return Determinant(motion) > 0 ? [.. motion.SelectMany(row => row)] : null;
    }

    /// <summary>The face of <paramref name="held"/> that each face of the forms of a loaded family is, placed where an instance
    /// stands at <paramref name="origin"/>; null when a form has no faces, a face is none of those held, or one of those is left.</summary>
    private static Dictionary<GeoFace, GeoFace>? Correspond(double[][] basis, double[] origin,
        IEnumerable<IReadOnlyList<GeoFace>?> forms, IReadOnlyList<GeoFace> held)
    {
        var left = held.ToList();
        var earlier = new List<GeoFace>();
        var correspond = new Dictionary<GeoFace, GeoFace>();
        foreach (var faces in forms)
        {
            if (faces == null) return null;
            var matched = new List<GeoFace>();
            foreach (var face in faces)
            {
                if (face.OuterVertices is not { Count: >= 3 } || face.Normal.Length != 3
                    || (face.InnerVertices ?? []).Prepend(face.OuterVertices).Any(ring => ring.Any(point => point.Length != 3)))
                    return null;
                var placed = Place(basis, origin, face.Normal, face.OuterVertices, face.InnerVertices);
                // The file does not wind every face of the two copies the same way; the instance is drawn as the host stores it.
                var turned = TurnedOver(placed);
                bool Same(GeoFace candidate) => FamilySavedState.SameShape(placed, candidate) || FamilySavedState.SameShape(turned, candidate);
                int found = left.FindIndex(Same);
                if (found >= 0)
                {
                    correspond[face] = left[found];
                    matched.Add(left[found]);
                    left.RemoveAt(found);
                }
                // Where two forms touch, the instance holds the face they have in the same place once.
                else if (earlier.Find(Same) is { } shared) correspond[face] = shared;
                else return null;
            }
            earlier.AddRange(matched);
        }
        return left.Count > 0 ? null : correspond;
    }

    /// <summary>The faces of the host for those of a loaded family solved as it is saved: each face its document stores for a
    /// form it shows, placed, is one of the faces the host stores for the instance (<paramref name="held"/>), and none of those
    /// is left. A face of the model is the host face that its stored face is. Null when the loaded family is not solved as it is
    /// saved, or the faces are not those.</summary>
    internal static Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? SavedFaces(NestedSolution solution,
        FamilyPlacement placement, IReadOnlyList<GeoFace> held, Func<int, FamilyFaceKey, GeoFace, GeoFace, bool> sameFinish,
        Func<int, FamilyFaceKey, GeoFace, bool> matchesSurface)
    {
        var shape = solution.Shape;
        if (solution.Inner.Count > 0) return null;
        static bool Same(double value, double saved) => Math.Abs(value - saved) <= SavedTolerance;
        if (!solution.Positions.Zip(shape.Model.Variables).All(pair => Same(pair.First, pair.Second.Stored))
            || !solution.Shown.Revolutions.All(turned => shape.Model.Revolutions.Single(form => form.ElementId == turned.ElementId)
                    is var saved && Same(turned.StartAngle, saved.StartAngle) && Same(turned.EndAngle, saved.EndAngle)))
            return null;
        // The host stores no faces for the stand-in form.
        var forms = solution.Shown.Extrusions.Select(form => form.ElementId).Where(form => form != shape.StandIn)
            .Concat(solution.Shown.Revolutions.Select(form => form.ElementId))
            .Concat(solution.Shown.Sweeps.Select(form => form.ElementId));
        if (Correspond(placement.Basis, solution.Origin, forms.Select(form => shape.Stored.GetValueOrDefault(form)), held)
                is not { } correspond)
            return null;
        var result = new Dictionary<(int, FamilyFaceKey), GeoFace>();
        var turns = solution.Shown.Revolutions.ToDictionary(turn => turn.ElementId);
        var ellipses = new Dictionary<(int, FamilyFaceKey), List<GeoFace>>();
        foreach (var (element, key, patch) in shape.Matched)
        {
            if (!correspond.TryGetValue(patch, out var host)) continue;
            if (!matchesSurface(element, key, host)) return null;
            // Identical loops in the two copies still do not distinguish an ellipse from a cone between its rims.
            if (host.Surface == null && turns.TryGetValue(element, out var turn) && IsEllipse(turn, key)
                && !ellipses.TryAdd((element, key), [host])) ellipses[(element, key)].Add(host);
            if (!result.TryAdd((element, key), host) && !sameFinish(element, key, result[(element, key)], host)) return null;
        }
        foreach (var ((element, key), faces) in ellipses)
            if (!FamilyRevolutionBuilder.LeavesRims(turns[element], solution.Positions, key, InLoadedFrame(solution, placement, faces)))
                return null;
        return result;
    }

    private static IEnumerable<GeoFace> InLoadedFrame(NestedSolution solution, FamilyPlacement placement, IEnumerable<GeoFace> faces)
    {
        // A rotation or a mirror is undone by its transpose.
        double[] Local(double[] point) =>
            [.. placement.Basis.Select(image => Enumerable.Range(0, 3).Sum(i => (point[i] - solution.Origin[i]) * image[i]))];
        return faces.Select(face => new GeoFace(Local(face.OuterVertices![0]), face.Normal)
        {
            OuterVertices = [.. face.OuterVertices.Select(Local)],
            InnerVertices = face.InnerVertices?.Select(hole => hole.Select(Local).ToList()).ToList(),
            RenderStyleId = face.RenderStyleId,
        });
    }

    /// <summary>The faces of the host for those of a loaded family that draws revolutions and nothing else, at the values the
    /// host gives it: the file cuts a round face as it likes, so the faces held for the instance (<paramref name="held"/>), taken
    /// back into the frame of the loaded family, are compared with the surfaces of each revolution (see
    /// <see cref="FamilyRevolutionBuilder.Match"/>) and not one for one with the faces built. With several revolutions each held face
    /// must lie on the surfaces of one of them alone, which then matches it. Null when the loaded family draws anything else, or the
    /// faces are not those of these surfaces.</summary>
    internal static Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? RevolvedFaces(NestedSolution solution,
        FamilyPlacement placement, IReadOnlyList<GeoFace> held, Func<int, FamilyFaceKey, GeoFace, GeoFace, bool> sameFinish,
        Func<int, FamilyFaceKey, GeoFace, bool> matchesSurface)
    {
        if (solution.Inner.Count > 0 || solution.Shown is not { Revolutions.Count: > 0, Sweeps.Count: 0 }
            || solution.Shown.Extrusions.Any(form => form.ElementId != solution.Shape.StandIn)
            || held.Any(face => face.OuterVertices is not { Count: > 0 } outer
                || outer.Concat(face.InnerVertices?.SelectMany(hole => hole) ?? []).Any(point => point.Length != 3)))
            return null;
        var back = InLoadedFrame(solution, placement, held).ToList();
        var revolutions = solution.Shown.Revolutions;
        // The held faces of each revolution: where there are several, the faces on the surfaces of one of them alone.
        var owned = new List<List<int>>();
        if (revolutions.Count == 1) owned.Add([.. Enumerable.Range(0, back.Count)]);
        else
        {
            var belongs = revolutions.Select(revolution => FamilyRevolutionBuilder.Belongs(revolution, solution.Positions, back)).ToList();
            if (belongs.Any(own => own == null)) return null;
            owned = [.. revolutions.Select(_ => new List<int>())];
            for (int face = 0; face < back.Count; face++)
            {
                var owners = Enumerable.Range(0, revolutions.Count).Where(i => belongs[i]![face]).ToList();
                if (owners.Count == 0) return null;
                foreach (int owner in owners) owned[owner].Add(face);
            }
        }
        var result = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>();
        for (int turn = 0; turn < revolutions.Count; turn++)
        {
            var revolution = revolutions[turn];
            var mine = owned[turn];
            var faces = mine.Select(i => back[i]).ToList();
            var representatives = new Dictionary<FamilyFaceKey, GeoFace>();
            // The patches of each ellipse.
            var turned = new Dictionary<FamilyFaceKey, List<GeoFace>>();
            bool Patch(FamilyFaceKey key, GeoFace face, bool flat)
            {
                var original = held[mine[faces.IndexOf(face)]];
                if (!representatives.TryAdd(key, original)
                    && !sameFinish(revolution.ElementId, key, representatives[key], original)) return false;
                // Without matching loops a curved patch needs an exact surface, not just corners on the rims. The file has no exact
                // surface for a turned ellipse: its patches are held to the profile alone, every corner on the ellipse (Match), and
                // together they must have a corner between the rims, as on the rims alone they are as much a cone.
                if (IsEllipse(revolution, key) && !turned.TryAdd(key, [face])) turned[key].Add(face);
                return (flat || original.Surface != null || IsEllipse(revolution, key)) && matchesSurface(revolution.ElementId, key, original);
            }
            if (FamilyRevolutionBuilder.Match(revolution, solution.Positions, faces, patch: Patch) == null) return null;
            if (!turned.All(side => FamilyRevolutionBuilder.LeavesRims(revolution, solution.Positions, side.Key, side.Value))) return null;
            foreach (var (key, face) in representatives) result.Add((revolution.ElementId, key), face);
        }
        // Even one strip can reach both rims. Every edge, including split edges, must have a second incident patch.
        // Revit closes a tiny round shape with patches that repeat a corner, which is no edge of them. A repeat is a corner with the
        // same lattice key as the next one, the vertex identity the shell checker uses; a short edge with distinct keys stays.
        static List<double[]> Corners(List<double[]> ring) => [.. ring.Where((point, i) =>
            FacetedShell.IfcPrecisionKeyFeet(point) != FacetedShell.IfcPrecisionKeyFeet(ring[(i + 1) % ring.Count]))];
        try
        {
            var indexed = Enumerable.Range(0, back.Count).ToDictionary(i => i, i => new GeoFace(back[i].Origin, back[i].Normal)
            {
                OuterVertices = Corners(back[i].OuterVertices!),
                InnerVertices = back[i].InnerVertices?.Select(Corners).ToList(),
            });
            if (!FacetedShell.TryGetFacetedAtomicEdgeUses(indexed, indexed.Keys, out _)) return null;
        }
        catch (OverflowException) // Outside the coordinate lattice.
        {
            return null;
        }
        return result;
    }

    private static bool IsEllipse(FamilyRevolution revolution, FamilyFaceKey key) =>
        key.Kind == FamilyFaceKind.Side && revolution.Arcs?[key.Loop][key.Segment] is { RadiusV: not null };

    // Matching loops suffice for faceted copies, but must not override surface evidence on any patch.
    internal static Func<int, FamilyFaceKey, GeoFace, bool> SurfaceCheck(NestedSolution solution, FamilyPlacement placement,
        IReadOnlyList<(int ElementId, FamilyFaceKey Key, GeoFace Face)> built)
    {
        if (solution.Shown.Revolutions.Count == 0) return (_, _, _) => true;
        var turns = solution.Shown.Revolutions.ToDictionary(turn => turn.ElementId);
        var curved = turns.Values.SelectMany(turn => FamilyRevolutionBuilder.CurvedKeys(turn, solution.Positions)
            .Select(key => (turn.ElementId, key))).ToHashSet();
        var samples = built.Where(face => curved.Contains((face.ElementId, face.Key)))
            .SelectMany(face => Samples(turns[face.ElementId], face.Key, face.Face), (face, point) => (face.ElementId, face.Key, point))
            .ToLookup(sample => (sample.ElementId, sample.Key), sample => sample.point);
        return Matches;

        bool Matches(int element, FamilyFaceKey key, GeoFace face)
        {
            if (!turns.TryGetValue(element, out var turn)) return true;
            // The file has no exact surface for a turned ellipse: whoever matches its patches holds their corners to the profile.
            if (face.Surface == null && (!face.CurvedSurface || IsEllipse(turn, key))) return true;
            // A dome can share the entire rim of a disc without lying in its plane.
            return face.Surface is { } surface && samples.Contains((element, key)) && samples[(element, key)].All(point =>
                surface.TryLocate(point, out var nearest, out _, out _, out _)
                && Enumerable.Range(0, 3).All(i => Math.Abs(nearest[i] - point[i]) <= SavedTolerance));
        }

        IEnumerable<double[]> Samples(FamilyRevolution revolution, FamilyFaceKey key, GeoFace facet)
        {
            var ring = facet.OuterVertices!;
            foreach (var point in ring) yield return point;
            // Arcs already have interior samples. On a straight profile sample the generators, not the chords of the rims.
            if (key.Kind != FamilyFaceKind.Side || revolution.Arcs?[key.Loop][key.Segment] != null) yield break;
            // A leaning revolution turns about a line that runs off its axis by the lean.
            int across = 3 - revolution.Axis - revolution.Normal;
            double[] axis = [.. Enumerable.Range(0, 3).Select(j => placement.Basis[revolution.Axis][j] * Math.Cos(revolution.Lean)
                + placement.Basis[across][j] * Math.Sin(revolution.Lean))];
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                if (Math.Abs(Enumerable.Range(0, 3).Sum(j => (b[j] - a[j]) * axis[j])) > SavedTolerance)
                    yield return [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];
            }
        }
    }

    /// <summary>Whether the numbers of the types (<paramref name="numbers"/>, as <see cref="ElementMeshes.ValuesOf"/> gives them)
    /// tell which of them give <paramref name="parameter"/> the same value. A text that is the same in all of them, or any value
    /// they store alike, gives each the same; any other parameter without a number in some type could differ between them
    /// unseen.</summary>
    internal static bool TellsApart(RvtFamilyTypes types, IReadOnlyList<IReadOnlyDictionary<long, double>> numbers, long parameter)
    {
        var texts = types.Types.Select(type => type.Parameters.FirstOrDefault(item => item.Id == parameter)
            is { StorageType: StorageType.String } text ? text.Value as string ?? "" : null).Distinct().ToList();
        return texts is [not null] || types.StoredAlike.Contains(parameter) || numbers.All(values => values.ContainsKey(parameter));
    }

    /// <summary>Whether every type gives <paramref name="parameter"/> a text (a missing one is the empty text, as
    /// <see cref="TellsApart"/> reads it): the types are told apart by comparing those texts.</summary>
    internal static bool GivesText(RvtFamilyTypes types, long parameter) =>
        types.Types.All(type => type.Parameters.Any(item => item.Id == parameter && item.StorageType == StorageType.String));

    /// <summary>The text of the type <paramref name="type"/> for <paramref name="parameter"/>; empty when it has none.</summary>
    internal static string TextOf(RvtFamilyType type, long parameter) =>
        type.Parameters.FirstOrDefault(item => item.Id == parameter && item.StorageType == StorageType.String)?.Value as string ?? "";

    /// <summary>What gives an instance its parameters: its own associations and those of its symbols. What shows or hides the
    /// instance is not one of them (it is <see cref="FamilyPlacement.VisibilityParameterId"/>).</summary>
    internal static IEnumerable<FamilyAssociation> AssociationsOf(FamilyPlacement placement, FamilyRecords host) =>
        host.Associations.Where(association => association.ElementId == placement.ElementId
                && association.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM)
            .Concat(SymbolAssociations(placement, host))
            .Distinct();

    private static IEnumerable<FamilyAssociation> SymbolAssociations(FamilyPlacement placement, FamilyRecords host,
        bool beforePruning = false) =>
        new[] { placement.SymbolId, placement.MasterSymbolId }.Distinct()
            .Select(id => host.Symbols!.Single(symbol => symbol.Id == id))
            .SelectMany(symbol => beforePruning ? symbol.OriginalAssociations ?? symbol.Associations : symbol.Associations);

    /// <summary>The faces of the loaded family in the frame of the host, for each form and face of its model: the point of
    /// the loaded family <c>p</c> stands at <c>origin + Σ p[c]·basis[c]</c>. A mirror turns the corners of a face the other
    /// way round. <paramref name="facetsPerTurn"/> is as in <see cref="FamilyExtrusionBuilder.Faces"/>. <paramref name="identities"/>
    /// gets, for each face in order, what names it in another type: its key, and for a face of a sweep where it comes from
    /// (<see cref="FamilySweepBuilder.KeyedFaces"/>).</summary>
    internal static List<(int ElementId, FamilyFaceKey Key, GeoFace Face)> Faces(NestedSolution solution, FamilyPlacement placement,
        int facetsPerTurn = 0, List<FamilyFaceKey>? identities = null)
    {
        var faces = new List<(int, FamilyFaceKey, GeoFace)>();
        void Add(int form, FamilyFaceKey key, GeoFace face, FamilyFaceKey? identity = null)
        {
            faces.Add((form, key, Place(placement.Basis, solution.Origin, face.Normal, face.OuterVertices!, face.InnerVertices)));
            identities?.Add(identity ?? key);
        }
        // The builders ask for the material of a face as they make it, in the order of the faces.
        void Keyed(int form, Func<Func<FamilyFaceKey, int>, List<GeoFace>> build)
        {
            var keys = new List<FamilyFaceKey>();
            var built = build(key =>
            {
                keys.Add(key);
                return 0;
            });
            foreach (var (face, key) in built.Zip(keys)) Add(form, key, face);
        }
        // The forms of a combination are joined, which takes every face looking out (see JoinedOnly).
        bool joined = Joining(solution).Any();
        foreach (var extrusion in solution.Shown.Extrusions.Where(form => form.ElementId != solution.Shape.StandIn))
            Keyed(extrusion.ElementId, material => FamilyExtrusionBuilder.Faces(extrusion, solution.Positions, material, facetsPerTurn, joined));
        foreach (var revolution in solution.Shown.Revolutions)
            Keyed(revolution.ElementId, material => FamilyRevolutionBuilder.Faces(revolution, solution.Positions, material, facetsPerTurn));
        foreach (var sweep in solution.Shown.Sweeps)
        {
            var (made, keys) = FamilySweepBuilder.KeyedFaces(sweep, solution.Positions, facetsPerTurn);
            foreach (var (face, identity) in made.Zip(keys)) Add(sweep.ElementId, FamilySweepBuilder.SideKey, face, identity);
        }
        foreach (var (import, index, face) in solution.Shape.ImportFaces(facetsPerTurn > 0))
            Add(import, ImportKey(index), face);
        return faces;
    }

    /// <summary>The name of the face of an imported drawing that is the <paramref name="index"/>-th of those it stores.</summary>
    internal static FamilyFaceKey ImportKey(int index) => new(FamilyFaceKind.Side, index);

    /// <summary>The combinations of a loaded family that the values of a type show whole: one of whose forms is hidden is hidden.</summary>
    internal static IEnumerable<FamilyCombination> Joining(NestedSolution solution)
    {
        var shown = solution.Shown.Extrusions.Select(form => form.ElementId).Concat(solution.Shown.Revolutions.Select(form => form.ElementId))
            .Concat(solution.Shown.Sweeps.Select(form => form.ElementId)).ToHashSet();
        return solution.Shown.Combinations.Where(combination => combination.Members.All(shown.Contains));
    }

    /// <summary>The faces an instance draws, from those of its forms (<see cref="Faces"/>): the faces of a combination are the solids
    /// of it less its voids (<see cref="FamilyCombine.Join"/>), each solid face with its style. Null where the join gives no
    /// closed shape.</summary>
    internal static List<GeoFace>? Joined(NestedSolution solution, IReadOnlyList<(int ElementId, GeoFace Face)> faces,
        Func<GeoFace, int> materialOf)
    {
        var drawn = new List<GeoFace>();
        foreach (var combination in Joining(solution))
        {
            List<GeoFace> Of(int form) => [.. faces.Where(face => face.ElementId == form).Select(face => face.Face)];
            List<int> solids = [.. combination.Members.Except(combination.Voids)], voids = [.. combination.Voids];
            if (FamilyCombine.Join(solids.ConvertAll(Of), voids.ConvertAll(Of), materialOf, combination.SparedIn(solids, voids)) is not { } cut)
                return null;
            drawn.AddRange(cut);
        }
        return drawn;
    }

    /// <summary>The face seen from its other side.</summary>
    private static GeoFace TurnedOver(GeoFace face)
    {
        static List<double[]> Back(List<double[]> ring) => [.. ring.AsEnumerable().Reverse()];
        var outer = Back(face.OuterVertices!);
        return new GeoFace(outer[0], [.. face.Normal.Select(value => -value)])
        {
            OuterVertices = outer,
            InnerVertices = face.InnerVertices?.Select(Back).ToList(),
        };
    }

    /// <summary>A face of a loaded family in the frame of the host, where the instance stands at <paramref name="origin"/>.</summary>
    internal static GeoFace Place(double[][] basis, double[] origin, double[] normal, List<double[]> outer, List<List<double[]>>? inner)
    {
        bool mirrored = Determinant(basis) < 0;
        double[] Direction(double[] local) => [.. Enumerable.Range(0, 3).Select(axis => Enumerable.Range(0, 3).Sum(c => local[c] * basis[c][axis]))];
        double[] Point(double[] local) => [.. Direction(local).Select((value, axis) => origin[axis] + value)];
        List<double[]> Ring(IEnumerable<double[]> corners)
        {
            var ring = corners.Select(Point).ToList();
            if (mirrored) ring.Reverse();
            return ring;
        }

        var placed = Ring(outer);
        return new GeoFace(placed[0], Direction(normal))
        {
            OuterVertices = placed,
            InnerVertices = inner?.Select(hole => Ring(hole)).ToList(),
        };
    }

    private static double Determinant(double[][] b) =>
        b[0][0] * (b[1][1] * b[2][2] - b[1][2] * b[2][1]) - b[0][1] * (b[1][0] * b[2][2] - b[1][2] * b[2][0])
        + b[0][2] * (b[1][0] * b[2][1] - b[1][1] * b[2][0]);

    /// <summary>Whether the three vectors are unit vectors at right angles: a placement by a rotation or a mirror.</summary>
    private static bool IsRotation(double[][] b) => b.Length == 3 && b.All(vector => vector.Length == 3)
        && Enumerable.Range(0, 3).All(i => Enumerable.Range(0, 3).All(j =>
            Math.Abs(Enumerable.Range(0, 3).Sum(axis => b[i][axis] * b[j][axis]) - (i == j ? 1 : 0)) <= Tolerance));
}
