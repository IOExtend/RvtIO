using RvtIO.Meshes;

namespace RvtIO.Families;

/// <summary>Where the loaded family places what a model holds as saved (<see cref="FamilyHeldPlane"/>), the offsets of the
/// hold are calculated for each type: each becomes a number of its own that a type is given, as a calculated profile length is
/// (<see cref="FamilyProfileFormulas"/>). It is done only for an instance that is computed from its loaded family, which shows
/// that the family is what the instance is. An offset is taken from a loaded family only when the number the history of the symbol
/// gives its tag names the reference plane (for a plane of the symbol) or the straight line (for a line of it) of that family,
/// across the axis, which the relations of the loaded
/// family place (or that cannot move along it: a plane that stays, or a line of a sketch whose plane is across the axis and
/// follows nothing, or a plane that stays and that its relations do not move), and which the loaded family solved for the saved
/// type puts where the host holds it.
/// A type for which the loaded family is not computed is refused as one that moves the plane.</summary>
internal static class FamilyHeldPlaces
{
    private const double Tolerance = 1e-9;

    /// <param name="prepared">A preparation whose model reproduces the saved state, with its instances placed.</param>
    /// <param name="family">The family it is of.</param>
    /// <param name="types">Its types.</param>
    internal static FamilyPreparation Calculate(FamilyPreparation prepared, FamilyData family, RvtFamilyTypes types)
    {
        var model = prepared.Model!;
        var records = family.Records!;
        if (model.HeldPlanes.All(held => held.Offsets.Count == 0)) return prepared;
        var values = Enumerable.Range(0, types.Types.Count).Select(index => ElementMeshes.ValuesIn(prepared, types, index)).ToList();
        var computed = Enumerable.Range(0, types.Types.Count).Select(index => new Dictionary<long, double>(
            prepared.ComputedValues.ElementAtOrDefault(index) ?? new Dictionary<long, double>())).ToList();
        var refusals = new RvtFamilyRefusal?[types.Types.Count];
        var equations = model.Equations.ToList();
        var kept = new List<FamilyHeldPlane>();
        var stored = model.Variables.Select(variable => variable.Stored).ToArray();
        long next = model.ProfileFormulas.SelectMany(formula => formula.Synthetic.Values)
            .Append(FamilyProfileFormulas.FirstSyntheticId - 1).Max() + 1;

        foreach (var held in model.HeldPlanes)
        {
            var placement = model.Placements.SingleOrDefault(item => item.ElementId == held.ElementId);
            var shape = prepared.Nested?.GetValueOrDefault(held.ElementId)?.Shape;
            if (placement == null || shape == null || held.Offsets.Count == 0
                || held.Inputs.Any(input => FamilyNested.GivesText(types, input))
                || Sources(records, placement, held, shape, family.Nested!
                    .Single(candidate => candidate.Link.HostFamilyId == shape.Link.HostFamilyId).Data.Records!) is not { } sources)
            {
                kept.Add(held);
                continue;
            }
            var asked = sources.Select(source => source.Variable).OfType<int>().ToList();
            var (atSaved, _) = FamilyNested.Solve(shape, placement, records, prepared.SavedValues!, stored, asked);
            if (atSaved == null || Enumerable.Range(0, sources.Count)
                    .Any(i => !(Math.Abs(Placed(atSaved, sources[i]) - held.Offsets[i].Offset) <= Tolerance)))
            {
                kept.Add(held);
                continue;
            }
            var ids = held.Offsets.Select(_ => next++).ToList();
            for (int i = 0; i < ids.Count; i++)
                equations[held.Offsets[i].Equation] = equations[held.Offsets[i].Equation] with { ParameterId = ids[i], Sign = 1, IsOffset = true };
            for (int index = 0; index < types.Types.Count; index++)
            {
                for (int i = 0; i < ids.Count; i++) computed[index][ids[i]] = held.Offsets[i].Offset;
                // A type that gives the instance what the saved one does has it as saved.
                if (held.Inputs.All(input => Of(values[index], input) == Of(prepared.SavedValues!, input))) continue;
                var (solution, _) = FamilyNested.Solve(shape, placement, records, values[index], stored, asked);
                if (solution == null)
                {
                    refusals[index] ??= new("unsupported-construct", held.Detail);
                    continue;
                }
                for (int i = 0; i < ids.Count; i++) computed[index][ids[i]] = Placed(solution, sources[i]);
            }
        }
        if (kept.Count == model.HeldPlanes.Count) return prepared;
        return prepared with
        {
            Model = model with { Equations = equations, HeldPlanes = kept },
            ComputedValues = computed,
            MovedTexts = [.. refusals.Select((refusal, index) => prepared.MovedTexts.ElementAtOrDefault(index) ?? refusal)],
        };

        static double? Of(IReadOnlyDictionary<long, double> numbers, long id) => numbers.TryGetValue(id, out double value) ? value : null;
        static double Placed(NestedSolution solution, (int? Variable, double Stored, double Sign) source) =>
            source.Sign * (source.Variable is int variable ? solution.Positions[variable] : source.Stored);
    }

    /// <summary>Where each offset of a hold comes from in the loaded family of the instance: the variable that places it, or the
    /// stored coordinate of a plane that stays, and the way the stand turns it; null when one of them has no such source.</summary>
    private static List<(int? Variable, double Stored, double Sign)>? Sources(FamilyRecords records, FamilyPlacement placement,
        FamilyHeldPlane held, NestedShape shape, FamilyRecords nested)
    {
        var symbol = records.Symbols!.Single(item => item.Id == placement.SymbolId);
        var sources = new List<(int?, double, double)>();
        foreach (var offset in held.Offsets)
        {
            // The axis of the loaded family that the stand of the instance lays along the axis of the hold.
            int[] columns = [.. Enumerable.Range(0, 3).Where(column => Math.Abs(Math.Abs(placement.Basis[column][offset.Axis]) - 1) <= Tolerance)];
            // What the builder measures is a plane of the symbol before a line with the same tag; a face of its stored shape is
            // of no element that the symbol numbers.
            bool isPlane = symbol.Planes.ContainsKey(offset.Tag);
            var numbers = isPlane ? symbol.PlaneNumbers : symbol.Lines.ContainsKey(offset.Tag) ? symbol.LineNumbers : null;
            if (columns is not [int along] || numbers == null || !numbers.TryGetValue(offset.Tag, out long number)
                || !nested.Numbered.TryGetValue(number, out int element)) return null;
            var plane = isPlane ? nested.Planes.FirstOrDefault(item => item.ElementId == element) : null;
            var line = isPlane ? null : nested.Lines.FirstOrDefault(item => item.Id == element);
            double? coordinate = plane is { Origin.Length: 3 } && FamilyModelBuilder.AxisOf(plane.Normal) == along ? plane.Origin[along]
                : line is { IsStraight: true } && Math.Abs(line.End[along] - line.Start[along]) <= Tolerance ? line.Start[along] : null;
            if (coordinate is not double saved) return null;
            int? variable = shape.Model.Places.TryGetValue((element, along), out int placed) ? placed : null;
            // Only what the relations of the loaded family name, or what cannot move, is known not to move unseen.
            if (variable == null && !(plane is { Stays: true } || line != null && SketchStays(nested, shape.Model, line.SketchId, along)))
                return null;
            sources.Add((variable, saved, Math.Sign(placement.Basis[along][offset.Axis])));
        }
        return sources;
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
