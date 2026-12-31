using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>Where the loaded family places what a model holds as saved (<see cref="FamilyHeldPlane"/>), the offsets of the
/// hold are calculated for each type: each becomes a number of its own that a type is given, as a calculated profile length is
/// (<see cref="FamilyProfileFormulas"/>). It is done only for an instance that is computed from its loaded family, which shows
/// that the family is what the instance is; but a hold of planes that stay at the origin, which needs no such proof, is dropped
/// (<c>StaysAtOrigin</c>). An offset is taken from a loaded family only when what it holds is known there:
/// <list type="bullet">
/// <item>the reference plane (for a plane of the symbol) or the straight line (for a line of it) that the number the history of
/// the symbol gives its tag names; a plane whose tag has no number and is a name of the "Is Reference" setting is the one
/// reference plane of that name. It is across the axis, and the relations of the loaded family place it, or it cannot move along
/// the axis: a plane that stays and that they do not move, or a line of a sketch whose plane is across the axis and follows
/// nothing that moves;</item>
/// <item>for a face of the stored shape of the symbol, the faces the loaded family builds on its plane, read in each type: they
/// must be the same faces and lie in one plane across the axis.</item>
/// </list>
/// Either way the loaded family solved for the saved type puts it where the host holds it. A type for which the loaded family is
/// not computed, or does not have what is held, is refused as one that moves the plane.</summary>
internal static class FamilyHeldPlaces
{
    private const double Tolerance = 1e-9;

    /// <param name="prepared">A preparation whose model reproduces the saved state, with its instances placed.</param>
    /// <param name="family">The family it is of.</param>
    /// <param name="types">Its types.</param>
    /// <param name="carried">The loaded families of the instances taken as the file stores them, where they are read, by element
    /// of the instance. Only a plane that stays at the origin is taken from them (<see cref="StaysAtOrigin"/>).</param>
    /// <param name="materialOf">Resolves the material of a face when checking the computed types.</param>
    internal static FamilyPreparation Calculate(FamilyPreparation prepared, FamilyData family, RvtFamilyTypes types,
        IReadOnlyDictionary<int, NestedShape> carried, Func<GeoFace, int> materialOf)
    {
        var stretched = Compute(prepared, family, types, carried, stretch: true);
        if (!stretched.Model!.Placements.Any(placement => placement.Flex != null)) return stretched;
        var plain = Compute(prepared, family, types, carried, stretch: false);
        return StretchOnlyAdds(plain, stretched, types, family.Records!, materialOf) ? stretched : plain;
    }

    /// <summary>Whether the stretch of the instances builds a type that is refused without it and changes none that is built
    /// without it: the inputs and positions of the model for such a type are the same, the stretches none. Otherwise the model
    /// with calculated offsets but without stretches is kept.</summary>
    private static bool StretchOnlyAdds(FamilyPreparation plain, FamilyPreparation stretched, RvtFamilyTypes types,
        FamilyRecords records, Func<GeoFace, int> materialOf)
    {
        bool gained = false;
        for (int index = 0; index < types.Types.Count; index++)
        {
            var plainValues = ElementMeshes.ValuesIn(plain, types, index);
            var stretchValues = ElementMeshes.ValuesIn(stretched, types, index);
            // Use each preparation's own inputs and refusals. A refused stretch probe leaves saved offsets in its values.
            var before = ElementMeshes.ComputeShapeWithPositions(plain, records, plainValues, materialOf, 0,
                plain.MovedTexts.ElementAtOrDefault(index), out var beforePositions);
            var after = ElementMeshes.ComputeShapeWithPositions(stretched, records, stretchValues, materialOf, 0,
                stretched.MovedTexts.ElementAtOrDefault(index), out var afterPositions);
            if (before.Refusal != null) gained |= after.Refusal == null;
            else if (after.Refusal != null || plainValues.Count != stretchValues.Count
                || plainValues.Any(pair => !stretchValues.TryGetValue(pair.Key, out double value) || value != pair.Value)
                || !SamePositions(beforePositions!, afterPositions!)) return false;
        }
        return gained;

        static bool SamePositions(double[] before, double[] after) =>
            after.Length >= before.Length && Enumerable.Range(0, before.Length).All(i => Math.Abs(after[i] - before[i]) <= Tolerance)
            && after.Skip(before.Length).All(change => Math.Abs(change) <= Tolerance);
    }

    private static FamilyPreparation Compute(FamilyPreparation prepared, FamilyData family, RvtFamilyTypes types,
        IReadOnlyDictionary<int, NestedShape> carried, bool stretch)
    {
        var model = prepared.Model!;
        var records = family.Records!;
        if (model.HeldPlanes.All(held => held.Offsets.Count == 0)) return WithMovedTexts(prepared, types, records);
        var values = Enumerable.Range(0, types.Types.Count).Select(index => ElementMeshes.ValuesIn(prepared, types, index)).ToList();
        var computed = Enumerable.Range(0, types.Types.Count).Select(index => new Dictionary<long, double>(
            prepared.ComputedValues.ElementAtOrDefault(index) ?? new Dictionary<long, double>())).ToList();
        var refusals = new RvtFamilyRefusal?[types.Types.Count];
        var equations = model.Equations.ToList();
        var kept = new List<FamilyHeldPlane>();
        var calculated = new List<HeldCalc>();
        var placements = model.Placements.ToList();
        var variables = model.Variables.ToList();
        var stored = model.Variables.Select(variable => variable.Stored).ToArray();
        long next = model.ProfileFormulas.SelectMany(formula => formula.Synthetic.Values)
            .Append(FamilyProfileFormulas.FirstSyntheticId - 1).Max() + 1;

        foreach (var held in model.HeldPlanes)
        {
            var placement = model.Placements.SingleOrDefault(item => item.ElementId == held.ElementId);
            var computedShape = prepared.Nested?.GetValueOrDefault(held.ElementId)?.Shape;
            var shape = computedShape ?? carried.GetValueOrDefault(held.ElementId);
            // An instance no type shows has no place in the model: it stands in at no point, and only the places of its planes, which
            // its loaded family gives in each type, are asked of it. Its family is the one whose document reproduces its own saved state.
            if (placement == null && computedShape == null && shape is { RelationsOnly: false } && shape.Model.Stays.All(stay => stay.Verified)
                && records.Instances?.FirstOrDefault(item => item.Id == held.ElementId) is { Shown: false } hidden)
            {
                placement = FamilyNested.Turned(shape, new(hidden.Id, hidden.SymbolId, hidden.MasterSymbolId, [], hidden.Basis, null), records);
                computedShape = shape;
            }
            if (placement == null || shape == null || held.Offsets.Count == 0
                || Sources(records, placement, held, shape, LoadedRecords(family, shape)) is not { } sources)
            {
                kept.Add(held);
                continue;
            }
            // A plane that is where the instance stands in every type holds nothing.
            // An instance turned about an axis it stands off has its origin carried away: no plane through it stays.
            if (placement.Turn is not { Frame: not null }
                && StaysAtOrigin(records, placement, held, shape.Link.HostFamilyId, shape, LoadedRecords(family, shape), sources, values)) continue;
            // A text the loaded families are given is a number of each type (see FamilyRecords.HostTexts), which calculates the offsets.
            if (computedShape == null || held.Inputs.Any(input => FamilyNested.GivesText(types, input) && !records.HostTexts.ContainsKey(input)))
            {
                kept.Add(held);
                continue;
            }
            var asked = sources.Select(source => source.Variable).OfType<int>().ToList();
            var (atSaved, _) = FamilyNested.Solve(shape, placement, records, prepared.SavedValues!, stored, asked);
            if (atSaved != null)
                sources = [.. sources.Select(source =>
                    source.Plane is { } plane ? source with { Faces = On(atSaved, placement, plane) } : source)];
            // What a face is as saved, to tell in a type whether it stands as it did across its normal (see AcrossRefusal).
            if (atSaved != null && placement.Turn is { Frame: not null })
                sources = [.. sources.Select(source => source.Faces is { } on ? source with { Saved = SavedOf(atSaved, placement, on) } : source)];
            double Off(int i) => Placed(atSaved!, placement, held.Offsets[i].Axis, sources[i]) - held.Offsets[i].Offset;
            if (atSaved == null || Enumerable.Range(0, sources.Count).Any(i => !(Math.Abs(Off(i)) <= Tolerance)))
            {
                kept.Add(held);
                continue;
            }
            var ids = held.Offsets.Select(_ => next++).ToList();
            for (int i = 0; i < ids.Count; i++)
                equations[held.Offsets[i].Equation] = equations[held.Offsets[i].Equation] with { ParameterId = ids[i], Sign = 1, IsOffset = true };
            var calc = new HeldCalc(held, placement, shape, sources, ids, asked) { Variants = VariantsOf(prepared, held, placement, records, family) };
            calculated.Add(calc);
            // A length of the instance that nothing gives is stretched by the planes the host holds, as far as they need it.
            // An instance no type shows (not among the placements) has no number of the host to take it.
            int shown = placements.FindIndex(item => item.ElementId == held.ElementId);
            double[]? flexSlopes = null;
            if (stretch && shown >= 0 && placement.Turn is not { Frame: not null } && FlexOf(calc, records, prepared.SavedValues!, stored) is { } flex)
            {
                int change = variables.Count;
                variables.Add(new(0, false));
                for (int i = 0; i < ids.Count; i++)
                    if (flex.Slopes[i] != 0)
                        equations[held.Offsets[i].Equation] = equations[held.Offsets[i].Equation] with
                            { Terms = [.. equations[held.Offsets[i].Equation].Terms, new(change, -flex.Slopes[i])] };
                // Weak: where the other relations do not ask for it, the number stays what the type holds.
                equations.Add(new([new(change, 1)], null, 1, 0, held.ElementId, IsWeak: true));
                placement = placement with { Flex = new(flex.Parameter, change) };
                flexSlopes = flex.Slopes;
                placements[shown] = placement;
                calc = calc with { Placement = placement };
                calculated[^1] = calc;
            }
            // An instance on a leg takes the length it stands at along the leg from the far plane, and must keep its other plane on
            // the leg: both are numbers of each type now (FamilyLegTurn).
            FamilyLegTurn? leg = placement.Leg;
            int marker = leg == null ? -1 : held.Offsets.ToList().FindIndex(offset => offset.Equation == leg.OnMarkerEquation);
            int onLeg = leg == null ? -1 : held.Offsets.ToList().FindIndex(offset => offset.Equation == leg.OnLegEquation);
            long runId = 0, offLegId = 0;
            if (leg != null && marker >= 0 && onLeg >= 0)
            {
                (runId, offLegId) = (next++, next++);
                foreach (int along in leg.Along)
                    equations[along] = equations[along] with { ParameterId = runId, Sign = 1, Constant = 0 };
                placements[placements.FindIndex(item => item.ElementId == held.ElementId)] =
                    placement with { Leg = leg with { RunParameterId = runId, OffLegParameterId = offLegId } };
            }
            else leg = null;
            for (int index = 0; index < types.Types.Count; index++)
            {
                for (int i = 0; i < ids.Count; i++) computed[index][ids[i]] = held.Offsets[i].Offset;
                if (OffsetsAt(calc, records, values[index], prepared.SavedValues!, stored) is not { } found)
                {
                    refusals[index] ??= new("unsupported-construct", held.Detail);
                    continue;
                }
                // The equations take the same slopes in every type: a type whose loaded family follows the length otherwise is refused.
                if (flexSlopes != null && (!SameSlopes(SlopesOf(calc, placement.Flex!.ParameterId, records, values[index], stored), flexSlopes)
                    || !FollowsAlone(calc, placement.Flex.ParameterId, records, values[index], stored)))
                {
                    refusals[index] ??= new("unsupported-construct", held.Detail);
                    continue;
                }
                for (int i = 0; i < ids.Count; i++) computed[index][ids[i]] = found[i];
                if (leg != null && values[index].TryGetValue(leg.LengthParameterId, out double length))
                {
                    computed[index][runId] = length - leg.MarkerSign * found[marker];
                    computed[index][offLegId] = found[onLeg];
                }
            }
        }
        // A hold kept as saved on an instance turned about an axis it stands off is where the turn takes it only in the saved turn.
        foreach (var held in kept)
            if (placements.SingleOrDefault(item => item.ElementId == held.ElementId)?.Turn is { Frame: not null } stand)
                for (int index = 0; index < values.Count; index++)
                    if (stand.AngleOf(values[index]) is var (angle, why) && (why != null || angle != 0))
                        refusals[index] ??= new("unsupported-construct", held.Detail);
        IReadOnlyList<RvtFamilyRefusal?> Texts() =>
            [.. refusals.Select((refusal, index) => prepared.MovedTexts.ElementAtOrDefault(index) ?? refusal)];
        if (kept.Count == model.HeldPlanes.Count)
            return WithMovedTexts(refusals.All(refusal => refusal == null) ? prepared : prepared with { MovedTexts = Texts() }, types, records);
        var result = prepared with
        {
            Model = model with { Variables = variables, Equations = equations, HeldPlanes = kept, Placements = placements },
            ComputedValues = computed,
            HeldCalcs = calculated,
        };
        // A face that a type moves across its normal is no place the instances on it are known to follow.
        foreach (var calc in calculated.Where(calc => calc.Placement.Turn is { Frame: not null }))
            for (int index = 0; index < types.Types.Count; index++)
                if (refusals[index] == null && prepared.MovedTexts.ElementAtOrDefault(index) == null
                    && AcrossRefusal(result, calc, records, ElementMeshes.ValuesIn(result, types, index)) is { } moved)
                    refusals[index] = moved;
        return WithMovedTexts(result with { MovedTexts = Texts() }, types, records);
    }

    /// <summary>Why the instances that stand on a face of an instance turned about an axis it stands off may not follow it in the
    /// type whose numbers are given: they stand where they were across the normal of the face (the model holds those places), so
    /// the face must be the same there: the same boundary across its normal, as the loaded family builds it where the type turns
    /// the instance. Null where it is, and where the type is refused anyway.</summary>
    private static RvtFamilyRefusal? AcrossRefusal(FamilyPreparation prepared, HeldCalc calc, FamilyRecords records,
        IReadOnlyDictionary<long, double> values)
    {
        var model = prepared.Model!;
        var stand = calc.Placement.Turn!;
        var faces = Enumerable.Range(0, calc.Ids.Count).Where(i => calc.Held.Offsets[i].Tag != stand.ImageTag
            && calc.Sources[i].Faces != null && calc.Sources[i].Saved != null).ToList();
        if (faces.Count == 0) return null;
        var (shown, _) = ElementMeshes.ShownModel(model, values);
        if (shown == null || FamilySolver.Solve(shown, values, keepStored: true, holdsOf: model).Positions is not { } positions) return null;
        var (basis, origin, _) = stand.Turned(calc.Placement.Basis, calc.Placement.Origin, values, positions, model.Variables);
        if (basis == null) return null;
        double[] at = [.. positions];
        for (int axis = 0; axis < 3; axis++) at[calc.Placement.Origin[axis]] = origin![axis];
        var turned = calc.Placement with { Basis = basis };
        var (placed, _) = FamilyNested.Solve(calc.Shape, turned, records, values, at);
        if (placed == null) return null;
        RvtFamilyRefusal moved = new("unsupported-construct", calc.Held.Detail);
        foreach (int i in faces)
        {
            if (MatchedFaces(placed, turned, calc.Sources[i]) is not { } found) return moved;
            for (int face = 0; face < found.Count; face++)
            {
                var saved = calc.Sources[i].Saved![face];
                if (!SameOutline(found[face], saved, centred: false)) return moved;
            }
        }
        return null;
    }

    /// <summary>The faces that a hold is on as the loaded family builds them for a solution, as they were found (<see cref="On"/>);
    /// null where the loaded family builds another number of them.</summary>
    private static List<GeoFace>? HeldFaces(NestedSolution solution, FamilyPlacement placement, BuiltOn held)
    {
        List<FamilyFaceKey> identities = [];
        var built = FamilyNested.Faces(solution, placement, 0, identities);
        var faces = new List<GeoFace>();
        foreach (var (element, identity, ordinal, count) in held.Faces)
        {
            // The same faces of the same form: as many as saved, so that the one held is the one that is meant.
            var same = Enumerable.Range(0, built.Count).Where(i => built[i].ElementId == element && identities[i].Equals(identity)).ToList();
            if (same.Count != count) return null;
            faces.Add(built[same[ordinal]].Face);
        }
        return faces;
    }

    private static List<SavedFace> SavedOf(NestedSolution solution, FamilyPlacement placement, BuiltOn on) =>
        [.. (HeldFaces(solution, placement, on) ?? []).Select(face => new SavedFace([.. face.Normal], face.OuterVertices ?? [], face.InnerVertices ?? []))];

    /// <summary>The normal and boundary loops of a face as the loaded family builds it for the saved type.</summary>
    internal sealed record SavedFace(double[] Normal, IReadOnlyList<double[]> Outer, IReadOnlyList<IReadOnlyList<double[]>> Inner);

    /// <summary>The refusals of the types that give a text, which a loaded family is given, to a plane still held as saved
    /// another text than the saved type does: only the planes not calculated are held, and each of those is the same in every type
    /// that gives it the saved text (see <see cref="ElementMeshes.MovedTexts"/>).</summary>
    private static FamilyPreparation WithMovedTexts(FamilyPreparation prepared, RvtFamilyTypes types, FamilyRecords records)
    {
        var moved = ElementMeshes.MovedTexts(prepared.Model!, types, records, hostTexts: true);
        return moved.All(refusal => refusal == null) ? prepared
            : prepared with { MovedTexts = [.. moved.Select((refusal, index) => prepared.MovedTexts.ElementAtOrDefault(index) ?? refusal)] };
    }

    /// <summary>A hold whose offsets are calculated: the instance and its loaded family, where each offset comes from, and the
    /// numbers (<c>Ids</c>) that the equations of the model take them as.</summary>
    internal sealed record HeldCalc(FamilyHeldPlane Held, FamilyPlacement Placement, NestedShape Shape, IReadOnlyList<Source> Sources,
        IReadOnlyList<long> Ids, IReadOnlyList<int> Asked)
    {
        /// <summary>What calculates the offsets where a parameter gives the instance a symbol of another loaded family
        /// (<see cref="NestedPlacementState.Variants"/>), by that symbol. A symbol whose family has no source for every offset has none.</summary>
        internal IReadOnlyDictionary<int, HeldCalc> Variants { get; init; } = new Dictionary<int, HeldCalc>();
    }

    // The offsets as another loaded family places them, for each symbol of one the instance is given in some type.
    private static Dictionary<int, HeldCalc> VariantsOf(FamilyPreparation prepared, FamilyHeldPlane held, FamilyPlacement placement,
        FamilyRecords records, FamilyData family)
    {
        var variants = new Dictionary<int, HeldCalc>();
        foreach (var (symbol, state) in prepared.Nested?.GetValueOrDefault(held.ElementId)?.Variants ?? new Dictionary<int, NestedPlacementState>())
        {
            var standing = placement.WithSelectedSymbol(symbol);
            if (SameReferences(records, held, placement.SymbolId, symbol)
                && Sources(records, standing, held, state.Shape, LoadedRecords(family, state.Shape)) is { } sources)
                variants[symbol] = new HeldCalc(held, standing, state.Shape, sources, [], [.. sources.Select(source => source.Variable).OfType<int>()]);
        }
        return variants;
    }

    /// <summary>Whether what a hold measures is the same in the symbols of two families: only the named references (Left to Top,
    /// tags 0 to 8) mean one plane in both, any other tag is a number of its own symbol.</summary>
    internal static bool SameReferences(FamilyRecords records, FamilyHeldPlane held, int saved, int chosen) =>
        held.Offsets.All(offset => offset.Tag is >= 0 and <= 8
            && new[] { saved, chosen }.All(id => records.Symbols!.Single(symbol => symbol.Id == id).Planes.ContainsKey(offset.Tag)));

    /// <summary>The offsets of a calculated hold for the numbers of a type (<paramref name="values"/>), in the order of the hold;
    /// the offsets as saved for one that gives the instance what the saved type does; null where the loaded family does not place
    /// them. <paramref name="stored"/> are the positions of the model of the host as saved: the offsets do not depend on them.</summary>
    internal static double[]? OffsetsAt(HeldCalc calc, FamilyRecords records, IReadOnlyDictionary<long, double> values,
        IReadOnlyDictionary<long, double> saved, IReadOnlyList<double> stored)
    {
        var held = calc.Held;
        // An instance turned about an axis it stands off: the planes held in the frame it has once turned (all but the one its image
        // is aligned to) are where the turn takes them, from the turned origin, which the host solves unturned.
        var stand = calc.Placement.Turn is { Frame: not null } turn ? turn : null;
        double angle = 0;
        if (stand != null)
        {
            var (turned, why) = stand.AngleOf(values);
            if (why != null) return null;
            angle = turned;
        }
        // A type that gives the instance what the saved one does has it as saved, if it turns it as the saved one does.
        if (angle == 0 && held.Inputs.All(input => Of(values, input) == Of(saved, input))) return [.. held.Offsets.Select(offset => offset.Offset)];
        // Another loaded family chosen for the instance places them itself.
        if (FamilyNested.Chosen(calc.Placement, records, values) is int chosen && chosen != calc.Placement.SymbolId
            && records.Symbols!.Any(symbol => symbol.Id == chosen && symbol.FamilyId != calc.Shape.Link.HostFamilyId))
        {
            if (stand != null || calc.Placement.Flex != null || !calc.Variants.TryGetValue(chosen, out var variant)) return null;
            calc = variant with { Ids = calc.Ids };
        }
        // An already prepared host has the stretch variables in its stored positions.
        if (calc.Placement.Flex is { } flex && flex.Variable >= stored.Count)
            stored = [.. stored, .. new double[flex.Variable + 1 - stored.Count]];
        var (solution, _) = FamilyNested.Solve(calc.Shape, calc.Placement, records, values, stored, calc.Asked);
        if (solution == null) return null;
        var turnedPlacement = stand == null || angle == 0 ? calc.Placement
            : calc.Placement with { Basis = FamilyBasisTurn.About(calc.Placement.Basis, stand.Across, stand.Normal, angle, snap: false) };
        double[] moved = stand == null || angle == 0 ? [0, 0, 0] : stand.OriginMoved(calc.Placement.Origin, stored, angle);
        double[] found = new double[calc.Ids.Count];
        for (int i = 0; i < found.Length; i++)
        {
            bool carried = stand != null && held.Offsets[i].Tag != stand.ImageTag;
            // Only a face is known to follow the turn: what it is across its normal is checked for each type (AcrossRefusal). One
            // across the axis of the turn turns in its own plane, which its corners need not show, and what stands on it would turn too.
            if (carried && (calc.Sources[i].Plane == null || angle != 0 && held.Offsets[i].Axis != stand!.Across && held.Offsets[i].Axis != stand.Normal))
                return null;
            found[i] = carried ? PlacedFace(solution, turnedPlacement, held.Offsets[i].Axis, calc.Sources[i]) + moved[held.Offsets[i].Axis]
                : Placed(solution, calc.Placement, held.Offsets[i].Axis, calc.Sources[i]);
        }
        return found.All(double.IsFinite) ? found : null;
    }

    /// <summary>The one number of the loaded family of an instance that the planes held in it depend on and that nothing gives: not
    /// the host (no association), not a formula. How far each offset moves with it must be the same for every change, which the
    /// loaded family is solved for to show; null when there is none or more than one, or where the offsets do not follow it so.
    /// A number whose stretch the page cannot add to that number alone is never stretched (<see cref="FollowsAlone"/>).</summary>
    internal static (long Parameter, double[] Slopes)? FlexOf(HeldCalc calc, FamilyRecords records, IReadOnlyDictionary<long, double> saved,
        IReadOnlyList<double> stored)
    {
        var (values, _) = FamilyNested.Values(calc.Shape, calc.Placement, records, saved);
        if (values == null) return null;
        var given = FamilyNested.GivenByHost(calc.Shape, calc.Placement, records);
        var moving = new List<(long Parameter, double[] Slopes)>();
        foreach (long parameter in values.Keys.Where(id => !given.Contains(id) && calc.Shape.Formulas.IsReal(id)
                     && !calc.Shape.Formulas.Driven.Contains(id)).Order())
        {
            var (slopes, linear) = SlopesOf(calc, parameter, records, saved, stored);
            if (!linear) return null;
            // A number that moves them by no fixed amount, or not at all, is none that they follow.
            if (slopes != null) moving.Add((parameter, slopes));
        }
        return moving is [var only] && FollowsAlone(calc, only.Parameter, records, saved, stored) ? only : null;
    }

    /// <summary>Whether the stretch of a number may be added to that number alone, as the page does. A number a type of the loaded
    /// family holds is a number of the type: Revit was seen to leave what follows it (formulas of it) as the type has it, the shape
    /// the stretch alone gives. Any other number is given again to the loaded family (<see cref="StretchLeavesTheRest"/>).</summary>
    private static bool FollowsAlone(HeldCalc calc, long parameter, FamilyRecords records, IReadOnlyDictionary<long, double> values,
        IReadOnlyList<double> stored) =>
        FamilyNested.HeldBySymbols(calc.Shape, records).Contains(parameter) || StretchLeavesTheRest(calc, parameter, records, values, stored);

    /// <summary>Whether the loaded family drawn for a stretched number is the same as when only that number is changed, which is all
    /// the page does: what follows the number (a formula that reads it, a plane or an instance the loaded family holds by it, a turn)
    /// would draw another shape where the loaded family is given the number again. Compared at the stretches probed for the offsets.</summary>
    private static bool StretchLeavesTheRest(HeldCalc calc, long parameter, FamilyRecords records, IReadOnlyDictionary<long, double> values,
        IReadOnlyList<double> stored)
    {
        var (plain, _) = FamilyNested.Values(calc.Shape, calc.Placement, records, values);
        if (plain == null) return false;
        foreach (double change in new[] { 0.25, -0.25 })
        {
            var (again, _) = FamilyNested.Values(calc.Shape, calc.Placement, records, values, (parameter, change));
            if (again == null) return false;
            var moved = new Dictionary<long, double>(plain) { [parameter] = plain[parameter] + change };
            var (fresh, _) = FamilyNested.SolveValues(calc.Shape, calc.Placement, again, stored, calc.Asked);
            var (stale, _) = FamilyNested.SolveValues(calc.Shape, calc.Placement, moved, stored, calc.Asked);
            if (fresh == null || stale == null || !SameDrawing(fresh, stale, calc.Placement)) return false;
        }
        return true;
    }

    private static bool SameDrawing(NestedSolution one, NestedSolution other, FamilyPlacement placement)
    {
        static bool Same(IReadOnlyList<double>? a, IReadOnlyList<double>? b) =>
            a == null || b == null ? a == b : a.Count == b.Count && a.Zip(b, (x, y) => Math.Abs(x - y) <= Tolerance).All(same => same);
        static bool SameRing(IReadOnlyList<double[]>? a, IReadOnlyList<double[]>? b) =>
            a == null || b == null ? a == b : a.Count == b.Count && a.Zip(b, (x, y) => Same(x, y)).All(same => same);
        if (!Same(one.Positions, other.Positions)) return false;
        var faces = FamilyNested.Faces(one, placement);
        var others = FamilyNested.Faces(other, placement);
        if (faces.Count != others.Count || one.Inner.Count != other.Inner.Count) return false;
        for (int i = 0; i < faces.Count; i++)
        {
            var (a, b) = (faces[i], others[i]);
            if (a.ElementId != b.ElementId || a.Key != b.Key || !SameRing(a.Face.OuterVertices, b.Face.OuterVertices)
                || (a.Face.InnerVertices?.Count ?? 0) != (b.Face.InnerVertices?.Count ?? 0)
                || a.Face.InnerVertices != null && !a.Face.InnerVertices.Zip(b.Face.InnerVertices!, SameRing).All(same => same))
                return false;
        }
        return one.Inner.Zip(other.Inner).All(pair => pair.First.Part == pair.Second.Part
            && SameDrawing(pair.First.Solution, pair.Second.Solution, pair.First.Placement));
    }

    private static bool SameSlopes((double[]? Slopes, bool Linear) found, double[] slopes) =>
        found is ({ } own, true) && own.Zip(slopes, (one, other) => Math.Abs(one - other) <= Tolerance).All(same => same);

    /// <summary>How far each offset of the hold moves per unit of the number <paramref name="parameter"/> of the loaded family, for
    /// the numbers of a type: null where it moves none or the loaded family does not place them; not linear where the move is not the
    /// same at the stretches probed, small and large, either way (a kink between them is none the probes can tell from a line).</summary>
    private static (double[]? Slopes, bool Linear) SlopesOf(HeldCalc calc, long parameter, FamilyRecords records,
        IReadOnlyDictionary<long, double> values, IReadOnlyList<double> stored)
    {
        double[]? Offsets(double change)
        {
            var (solution, _) = FamilyNested.Solve(calc.Shape, calc.Placement with { Flex = new(parameter, stored.Count) }, records, values,
                [.. stored, change], calc.Asked);
            if (solution == null) return null;
            double[] found = [.. Enumerable.Range(0, calc.Ids.Count).Select(i => Placed(solution, calc.Placement, calc.Held.Offsets[i].Axis, calc.Sources[i]))];
            return found.All(double.IsFinite) ? found : null;
        }
        const double Step = 1.0 / 1024, Far = 0.25;
        if (Offsets(0) is not { } start || Offsets(Step) is not { } one) return (null, true);
        var slopes = one.Zip(start, (after, before) => (after - before) / Step).ToArray();
        if (slopes.All(slope => Math.Abs(slope) <= Tolerance)) return (null, true);
        foreach (double change in new[] { 2 * Step, Far, -Far })
        {
            if (Offsets(change) is not { } at) return (null, false);
            if (!at.Zip(start, (after, before) => (after - before) / change).Zip(slopes, (rate, once) => Math.Abs(rate - once) <= Tolerance).All(same => same))
                return (null, false);
        }
        return (slopes, true);
    }

    private static double? Of(IReadOnlyDictionary<long, double> numbers, long id) => numbers.TryGetValue(id, out double value) ? value : null;

    // Not a number where the faces are gone, or no longer lie in one plane across the axis.
    private static double Placed(NestedSolution solution, FamilyPlacement placement, int axis, Source source)
    {
        if (source.Plane == null) return source.Sign * (source.Variable is int variable ? solution.Positions[variable] : source.Stored);
        if (source.Faces is not { Faces.Count: > 0 } held || HeldFaces(solution, placement, held) is not { } faces) return double.NaN;
        return AlongAxis(solution, faces, axis);
    }

    // Where the faces lie along the axis from the origin of the solution; not a number where they are not in one plane across it.
    private static double AlongAxis(NestedSolution solution, IEnumerable<GeoFace> faces, int axis)
    {
        double? at = null;
        foreach (var face in faces)
            foreach (var point in face.OuterVertices!)
            {
                double value = point[axis] - solution.Origin[axis];
                if (at is double first && !(Math.Abs(value - first) <= Tolerance)) return double.NaN;
                at ??= value;
            }
        return at ?? double.NaN;
    }

    // The place of a face of a stand that turns, in the type the solution is for (see MatchedFaces).
    private static double PlacedFace(NestedSolution solution, FamilyPlacement placement, int axis, Source source) =>
        MatchedFaces(solution, placement, source) is { } faces ? AlongAxis(solution, faces, axis) : double.NaN;

    /// <summary>The faces a loaded family builds for a type that are the faces held, as saved, when the turn of the instance leaves
    /// them no identity (another form of the loaded family builds the end face of a bend than the one that builds it straight): each
    /// held face is the one face built with the same normal as saved and the same outline, which may stand elsewhere across that
    /// normal (<see cref="AcrossRefusal"/> says whether it does). Null where there is not exactly one such face for each.</summary>
    private static List<GeoFace>? MatchedFaces(NestedSolution solution, FamilyPlacement placement, Source source)
    {
        if (source.Saved is not { Count: > 0 } saved) return null;
        var built = FamilyNested.Faces(solution, placement).Select(face => face.Face).ToList();
        var found = new List<GeoFace>();
        foreach (var face in saved)
        {
            var same = built.Where(item => Enumerable.Range(0, 3).All(c => Math.Abs(item.Normal[c] - face.Normal[c]) <= Tolerance)
                && SameOutline(item, face, centred: true)).ToList();
            if (same.Count != 1) return null;
            found.Add(same[0]);
        }
        return found;
    }

    private static bool SameOutline(GeoFace now, SavedFace saved, bool centred) =>
        SameCorners(now.OuterVertices ?? [], saved.Outer, saved.Normal, centred, now.InnerVertices, saved.Inner);

    // Compare segments in boundary order, allowing a different start or winding. The outer loop sets a common frame for its holes.
    internal static bool SameCorners(IReadOnlyList<double[]> now, IReadOnlyList<double[]> saved, double[] normal, bool centred,
        IReadOnlyList<IReadOnlyList<double[]>>? nowHoles = null, IReadOnlyList<IReadOnlyList<double[]>>? savedHoles = null)
    {
        if (now.Count == 0 || now.Count != saved.Count) return false;
        int[] across = [.. Enumerable.Range(0, 3).Where(c => c != Enumerable.Range(0, 3).MaxBy(k => Math.Abs(normal[k])))];
        double[] Centre(IReadOnlyList<double[]> corners) => [.. across.Select(c => centred ? corners.Average(corner => corner[c]) : 0)];
        double[] a = Centre(now), b = Centre(saved);
        bool Point(double[] one, double[] other) =>
            Math.Abs((one[across[0]] - a[0]) - (other[across[0]] - b[0])) <= Tolerance
            && Math.Abs((one[across[1]] - a[1]) - (other[across[1]] - b[1])) <= Tolerance;

        bool Loop(IReadOnlyList<double[]> one, IReadOnlyList<double[]> other)
        {
            int count = one.Count;
            if (count == 0 || count != other.Count) return false;
            bool Follows(int start, int step)
            {
                for (int i = 1; i < count; i++)
                    if (!Point(one[i], other[(start + count + step * i) % count])) return false;
                return true;
            }
            for (int start = 0; start < count; start++)
                if (Point(one[0], other[start]) && (Follows(start, 1) || Follows(start, -1))) return true;
            return false;
        }

        if ((nowHoles?.Count ?? 0) != (savedHoles?.Count ?? 0) || !Loop(now, saved)) return false;
        if (nowHoles is not { Count: > 0 }) return true;
        var remaining = savedHoles!.ToList();
        foreach (var hole in nowHoles)
        {
            int match = remaining.FindIndex(other => Loop(hole, other));
            if (match < 0) return false;
            remaining.RemoveAt(match);
        }
        return true;
    }

    // The faces the loaded family builds that lie on a plane of the host.
    private static BuiltOn On(NestedSolution solution, FamilyPlacement placement, FamilyLocalPlane plane)
    {
        List<FamilyFaceKey> identities = [];
        var built = FamilyNested.Faces(solution, placement, 0, identities);
        return new([.. Enumerable.Range(0, built.Count)
            .Where(index => built[index].Face.OuterVertices!.All(point => Math.Abs(Enumerable.Range(0, 3)
                .Sum(i => plane.Normal[i] * (point[i] - plane.Origin[i]))) <= FamilyNested.SavedTolerance))
            .Select(index =>
            {
                var same = Enumerable.Range(0, built.Count)
                    .Where(i => built[i].ElementId == built[index].ElementId && identities[i].Equals(identities[index])).ToList();
                return (built[index].ElementId, identities[index], same.IndexOf(index), same.Count);
            })]);
    }

    // The document of the loaded family the shape was read from.
    private static FamilyRecords LoadedRecords(FamilyData family, NestedShape shape) =>
        (family.Nested ?? []).Concat(family.Unshown ?? []).First(candidate => candidate.Link.HostFamilyId == shape.Link.HostFamilyId).Data.Records!;

    // The faces that lie on a held plane: each is the Ordinal-th of the Count faces of its form that have its identity (see
    // FamilyNested.Faces), so that it is found again among the faces of another type, whatever else they are.
    internal sealed record BuiltOn(List<(int ElementId, FamilyFaceKey Identity, int Ordinal, int Count)> Faces);

    // What gives an offset: a variable of the loaded family (or its stored coordinate) the way the stand turns it, or the faces
    // on a plane of the host.
    // Through are the variables of the planes that the place is held by, where no variable of its own says where it is.
    internal sealed record Source(int? Variable, double Stored, double Sign, FamilyLocalPlane? Plane = null, BuiltOn? Faces = null,
        FamilyPlaneRecord? Datum = null)
    {
        /// <summary>The faces of <c>Faces</c> as the loaded family builds them for the saved type, kept for an instance off the axis
        /// of the revolution that turns it.</summary>
        internal IReadOnlyList<SavedFace>? Saved { get; init; }

        internal IReadOnlyList<int> Through { get; init; } = [];
    }

    /// <summary>Release fixed origin planes before checking inputs when an instance is never placed or a type omits an
    /// input. Other placements are checked by <see cref="Calculate"/> with their already prepared shapes.</summary>
    /// <param name="model">The model of the family.</param>
    /// <param name="family">The family it is of.</param>
    /// <param name="types">Its types.</param>
    /// <param name="prepare">The loaded family of a document, or null when it cannot be computed.</param>
    internal static FamilyModel WithoutFixedOrigins(FamilyModel model, FamilyData family, RvtFamilyTypes types,
        Func<NestedFamilyData, NestedShape?> prepare)
    {
        var records = family.Records!;
        var documents = (family.Nested ?? []).Concat(family.Unshown ?? []).ToList();
        var shapes = new Dictionary<NestedFamilyData, NestedShape?>(ReferenceEqualityComparer.Instance);
        List<Dictionary<long, double>>? values = null;
        var kept = model.HeldPlanes.Where(held => !Stays(held)).ToList();
        return kept.Count == model.HeldPlanes.Count ? model : model with { HeldPlanes = kept };

        bool Stays(FamilyHeldPlane held)
        {
            if (held.Offsets.Count == 0 || held.Offsets.Any(offset => Math.Abs(offset.Offset) > Tolerance)
                || records.Instances?.FirstOrDefault(item => item.Id == held.ElementId) is not { } instance
                || FamilyOf(records, instance) is not long familyId
                || documents.Where(document => document.Link.HostFamilyId == familyId).ToList() is not [var data])
                return false;
            var placement = model.Placements.SingleOrDefault(item => item.ElementId == held.ElementId);
            values ??= [.. types.Types.Select(ElementMeshes.ValuesOf)];
            if (!shapes.TryGetValue(data, out var shape)) shapes[data] = shape = prepare(data);
            // A computed loaded family gives the offsets of the inputs the types tell apart (Calculate); one that is not has none.
            if (shape is { RelationsOnly: false } && placement != null && held.Inputs.All(input => FamilyNested.TellsApart(types, values, input))) return false;
            // A loaded family that is not computed has no model to say what its relations hold; its pinned planes are where they are.
            placement = placement == null
                ? new FamilyPlacement(instance.Id, instance.SymbolId, instance.MasterSymbolId, [], instance.Basis, null)
                : shape == null ? placement : FamilyNested.Turned(shape, placement, records);
            // The records of a loaded family that is not read at all say nothing of its planes.
            if (data.Data.Records is not { } nested) return false;
            return Sources(records, placement, held, shape, nested) is { } sources
                && StaysAtOrigin(records, placement, held, data.Link.HostFamilyId, shape, nested, sources, values);
        }
    }

    /// <summary>The document of the one family a hidden instance is of, among those that no type shows; null for none or for two.</summary>
    internal static NestedFamilyData? UnshownDocument(FamilyData family, FamilyRecords records, int instanceId) =>
        records.Instances?.FirstOrDefault(item => item.Id == instanceId) is { Shown: false } instance && FamilyOf(records, instance) is long familyId
            && (family.Unshown ?? []).Where(document => document.Link.HostFamilyId == familyId).ToList() is [var data] ? data : null;

    // The one family that both symbols of an instance are of: the symbol it is of and the master that gives its parameters. Null
    // when one is unknown or they are of two, so that no one document says what the instance is.
    private static long? FamilyOf(FamilyRecords records, FamilyInstanceRecord instance) =>
        new[] { instance.SymbolId, instance.MasterSymbolId }.Distinct()
            .Select(id => records.Symbols?.FirstOrDefault(symbol => symbol.Id == id)?.FamilyId).Distinct().ToList() is [long family]
            ? family : null;

    /// <summary>Whether every offset of a hold is a plane through the origin that nothing in the loaded family moves, which no
    /// type can then move off the point the instance stands at. It needs no solution of the loaded family, so it is so for an
    /// instance that is not computed from it too. A parameter that chooses the type of the loaded family may give the instance a
    /// family of another kind, whose planes are not known: every type has to choose one of this family.</summary>
    private static bool StaysAtOrigin(FamilyRecords records, FamilyPlacement placement, FamilyHeldPlane held, long hostFamilyId,
        NestedShape? shape, FamilyRecords nested, List<Source> sources, IReadOnlyList<IReadOnlyDictionary<long, double>> values)
    {
        if (!FamilyNested.AssociationsOf(placement, records).Where(association => association.ElementPropertyId == -1)
                .All(chooser => values.All(type => type.TryGetValue(chooser.FamilyParameterId, out double chosen)
                    && records.Symbols!.Any(symbol => symbol.Id == chosen && symbol.FamilyId == hostFamilyId))))
            return false;
        Dictionary<int, double>? fixedAt = null;
        // A solver anchor can be provisional. Only a fixed datum can bypass the solve.
        // A model of the relations alone is not checked against what the document stores, so it proves only a plane that no
        // relation names.
        bool FixedAt(int variable, double place) => shape is { RelationsOnly: false }
            && (fixedAt ??= FixedCoordinates(shape.Model, nested)).TryGetValue(variable, out double at) && Math.Abs(at - place) <= Tolerance;
        return held.Offsets.Zip(sources).All(pair => pair.Second.Datum is { Stays: true }
            && Math.Abs(pair.First.Offset) <= Tolerance && Math.Abs(pair.Second.Stored) <= Tolerance
            // A pinned plane is where it is whatever names it, so its variable needs no proof by a checked model.
            && (pair.Second.Variable is not int variable || pair.Second.Datum.Pinned || FixedAt(variable, 0))
            && pair.Second.Through.All(through => FixedAt(through, shape!.Model.Variables[through].Stored)));
    }

    /// <summary>The coordinates of a loaded family that no type moves, by variable, and where each stands. A pinned plane or a
    /// level is one, whatever else is said of it. So is an anchor that no group of an unverified stay lists (<see cref="FamilyStay"/>):
    /// Revit may let go of the anchor of such a group and hold another element, so it proves nothing of its own. And so is
    /// what the locked relations together place from those coordinates without any parameter.</summary>
    private static Dictionary<int, double> FixedCoordinates(FamilyModel model, FamilyRecords nested)
    {
        var known = new Dictionary<int, double>();
        var provisional = model.Stays.Where(stay => !stay.Verified).SelectMany(stay => stay.Variables).ToHashSet();
        for (int variable = 0; variable < model.Variables.Count; variable++)
            if (model.Variables[variable].Anchored && !provisional.Contains(variable)) known[variable] = model.Variables[variable].Stored;
        foreach (var (place, variable) in model.Places)
            if (model.Variables[variable].Anchored && nested.Planes.Any(plane => plane.ElementId == place.ElementId
                    && plane.Origin.Length > 0 && (plane.Pinned || plane.ClassName == "Level")))
                known[variable] = model.Variables[variable].Stored;
        FamilySolver.AddFixedCoordinates(model, known);
        return known;
    }

    /// <summary>Where each offset of a hold comes from in the loaded family of the instance: the variable that places it, or the
    /// stored coordinate of a plane that stays, and the way the stand turns it, or the plane of the host that a held face of the
    /// stored shape lies on; null when one of them has no such source.</summary>
    internal static List<Source>? Sources(FamilyRecords records, FamilyPlacement placement,
        FamilyHeldPlane held, NestedShape? shape, FamilyRecords nested)
    {
        var symbol = records.Symbols!.Single(item => item.Id == placement.SymbolId);
        var instance = records.Instances!.Single(item => item.Id == placement.ElementId);
        var sources = new List<Source>();
        foreach (var offset in held.Offsets)
        {
            // Where the loaded family puts an end of a line away from its origin is not read: it stays held as saved.
            if (offset.End != null) return null;
            // A face of the stored shape, placed: the faces the loaded family builds on its plane are read in each type.
            if (!symbol.Planes.ContainsKey(offset.Tag) && !symbol.Lines.ContainsKey(offset.Tag))
            {
                if (!symbol.Faces.TryGetValue(offset.Tag, out var drawn)) return null;
                double[] Stood(double[] vector) => [.. Enumerable.Range(0, 3)
                    .Select(row => Enumerable.Range(0, 3).Sum(column => vector[column] * instance.Basis[column][row]))];
                // A stand-in has no place in the host: its faces are measured from its own origin, as the offsets are.
                double[] point = [.. Stood(drawn.Origin).Select((value, row) => (placement.Origin.Count == 0 ? 0 : instance.Origin[row]) + value)];
                sources.Add(new(null, double.NaN, 1, new(point, Stood(drawn.Normal))));
                continue;
            }
            // The axis of the loaded family that the stand of the instance lays along the axis of the hold. It is the stand the file
            // gives the instance: the turn that a symbol's angle gives a profile (FamilyNested.Turned) turns what the loaded family
            // draws, not its reference planes and lines, which the dimensions of the host measure where the stand lays them.
            int[] columns = [.. Enumerable.Range(0, 3).Where(column => Math.Abs(Math.Abs(instance.Basis[column][offset.Axis]) - 1) <= Tolerance)];
            // What the builder measures is a plane of the symbol before a line with the same tag; a face of its stored shape is
            // of no element that the symbol numbers.
            bool isPlane = symbol.Planes.ContainsKey(offset.Tag);
            var numbers = isPlane ? symbol.PlaneNumbers : symbol.Lines.ContainsKey(offset.Tag) ? symbol.LineNumbers : null;
            // The start of a line of the symbol that its loaded family holds at its origin, which a turned stand lays across no axis, is
            // that origin: where the instance stands, whatever the numbers of the type.
            // The planes through that origin are not told to stay by a model of the planes alone, which names no line.
            if (shape is { PlanesOnly: false } && columns.Length == 0 && !isPlane && numbers != null && Math.Abs(offset.Offset) <= Tolerance
                && numbers.TryGetValue(offset.Tag, out long originLine) && nested.Numbered.TryGetValue(originLine, out int originElement)
                && StartAtOrigin(nested, shape.Model, originElement) is { } origin)
            {
                sources.Add(new(null, 0, 1, Datum: origin.Plane) { Through = origin.Through });
                continue;
            }
            if (columns is not [int along] || numbers == null) return null;
            // A turn of the profile that flips the axis (a half turn) is not known to flip its planes too: only a quarter turn is.
            if (placement.Basis[along][offset.Axis] * instance.Basis[along][offset.Axis] < 0) return null;
            int element;
            if (numbers.TryGetValue(offset.Tag, out long number))
            {
                if (!nested.Numbered.TryGetValue(number, out element)) return null;
            }
            // The tags 0 to 8 of the planes of a symbol are the names of the "Is Reference" setting (Left to Top): the one
            // reference plane of the loaded family that has that name.
            else if (isPlane && offset.Tag is >= 0 and <= 8
                && nested.Planes.Where(item => item.ClassName == "RefPlane" && item.ReferenceName == offset.Tag).ToList()
                    is [var named])
                element = named.ElementId;
            else return null;
            var plane = isPlane ? nested.Planes.FirstOrDefault(item => item.ElementId == element) : null;
            var line = isPlane ? null : nested.Lines.FirstOrDefault(item => item.Id == element);
            double? coordinate = plane is { Origin.Length: 3 } && FamilyModelBuilder.AxisOf(plane.Normal) == along ? plane.Origin[along]
                : line is { IsStraight: true } && Math.Abs(line.End[along] - line.Start[along]) <= Tolerance ? line.Start[along] : null;
            if (coordinate is not double saved) return null;
            // Without a model of the loaded family only a pinned plane is known not to move, whatever its relations hold.
            if (shape == null && plane is not { Pinned: true }) return null;
            int? variable = shape != null && shape.Model.Places.TryGetValue((element, along), out int placed) ? placed : null;
            // Only what the relations of the loaded family name, or what cannot move, is known not to move unseen.
            // Without all the relations, one of those left out may move a plane that no kept one names. A level stays, pinned or not.
            if (shape is { PlanesOnly: true } && variable == null && plane is not ({ Pinned: true } or { ClassName: "Level" }))
                return null;
            if (shape != null && variable == null && !(plane is { Stays: true } || line != null && SketchStays(nested, shape.Model, line.SketchId, along)))
                return null;
            sources.Add(new(variable, saved, Math.Sign(instance.Basis[along][offset.Axis]), Datum: plane));
        }
        return sources;
    }

    /// <summary>The plane that holds the start of a straight line of <paramref name="nested"/> at its origin, when one does: the
    /// line starts there, its sketch is in a plane that nothing moves, and the line and another line that starts
    /// with it are each locked in a plane through the origin that nothing moves, across the two other axes. <c>Through</c> are the
    /// variables of those planes that relations name: an anchor of the solver may be provisional, which the caller checks.</summary>
    private static (FamilyPlaneRecord Plane, IReadOnlyList<int> Through)? StartAtOrigin(FamilyRecords nested, FamilyModel model, int lineId)
    {
        if (nested.Lines.FirstOrDefault(item => item.Id == lineId) is not { IsStraight: true } line
            || !line.Start.All(c => Math.Abs(c) <= Tolerance) || !nested.SketchPlanes.TryGetValue(line.SketchId, out var sketch)
            || FamilyModelBuilder.AxisOf(sketch.Normal) is not int sketchAxis || !SketchStays(nested, model, line.SketchId, sketchAxis))
            return null;
        var axes = new HashSet<int> { sketchAxis };
        var through = new List<int>();
        if (sketch.Host is { } followed && model.Places.TryGetValue((followed.ElementId, sketchAxis), out int under)) through.Add(under);
        FamilyPlaneRecord? first = null;
        // The line itself is measured: it has to be held in its direction too, or a type may turn it off its stored place.
        bool own = false;
        var together = nested.Lines.Where(item => item.SketchId == line.SketchId && (item.Id == lineId || nested.Joints.Any(joint =>
            joint.End == 0 && joint.OtherEnd == 0 && (joint.LineId == lineId && joint.OtherLineId == item.Id
                || joint.OtherLineId == lineId && joint.LineId == item.Id))));
        foreach (var each in together)
            foreach (var dimension in nested.Dimensions.Where(d => d.IsAlignment && d.HasKnownFlags && d.SegmentFlags is [FamilyRules.LockedSegmentFlag]
                && d.References is [{ SubTag: -1 }, { SubTag: -1 }] && d.References.Any(r => r.ElementId == each.Id)))
            {
                // An alignment that names the line twice has no other reference; the default one is no whole element.
                var held = dimension.References.FirstOrDefault(r => r.ElementId != each.Id);
                if (held.SubTag != -1 || nested.Planes.FirstOrDefault(item => item.ElementId == held.ElementId) is not { Stays: true, Origin.Length: 3 } plane
                    || FamilyModelBuilder.AxisOf(plane.Normal) is not int axis || Math.Abs(plane.Origin[axis]) > Tolerance
                    || model.Places.TryGetValue((plane.ElementId, axis), out int moved) && !model.Variables[moved].Anchored
                    // A straight line is aligned to a plane it runs along: one that crosses it is held at no place of it.
                    || !each.IsStraight || Math.Abs(each.End[axis] - each.Start[axis]) > Tolerance)
                    continue;
                axes.Add(axis);
                if (model.Places.TryGetValue((plane.ElementId, axis), out int place)) through.Add(place);
                first ??= plane;
                own |= each.Id == lineId && axis != sketchAxis;
            }
        return axes.Count == 3 && own && first != null ? (first, through) : null;
    }

    /// <summary>Whether a sketch lies on a plane across <paramref name="axis"/> that nothing moves: one that follows nothing, or
    /// that follows a plane or level that stays and that no relation of <paramref name="model"/> moves (a centre or origin plane
    /// can be moved by a dimension).</summary>
    private static bool SketchStays(FamilyRecords records, FamilyModel model, int sketch, int axis) =>
        records.SketchPlanes.TryGetValue(sketch, out var plane) && FamilyModelBuilder.AxisOf(plane.Normal) == axis
        && (plane.Host is not { } followed || followed.GeometryTag == -1
            && records.Planes.Any(datum => datum.ElementId == followed.ElementId && datum.Stays)
            && (!model.Places.TryGetValue((followed.ElementId, axis), out int moved) || model.Variables[moved].Anchored));
}
