using System.Globalization;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The lengths that the formulas of loaded profile families give the types of the host (<see cref="FamilyProfileFormulas"/>):
/// for each type, by its index, the number of each parameter of its own that stands for such a length, and the refusal of the type
/// the formulas cannot calculate (its numbers are then none); and the holds of the profile as saved that calculating the formulas
/// replaces. The formulas of a family are calculated only where they give the saved type what the file stores for it: otherwise
/// each type has what the saved type holds, and the profile stays held as saved. <c>Lifted</c> are the formulas that are calculated.</summary>
internal sealed record FamilyProfileValues(IReadOnlyList<IReadOnlyDictionary<long, double>> Values,
    IReadOnlyList<RvtFamilyRefusal?> Refusals, IReadOnlyList<FamilyProfileFormulas> Lifted)
{
    /// <summary>The model whose profiles of the calculated formulas are held as saved by the offsets, the turn and the flip that the
    /// host gives them only: the inputs the formulas made are no longer held, and a hold they alone made is gone.</summary>
    public FamilyModel Release(FamilyModel model) => Lifted.Count == 0 ? model : model with
    {
        HeldPlanes = [.. model.HeldPlanes.Where(held => !Lifted.Any(formula => formula.SweepId == held.ElementId) || Offsets(held).Count > 0)
            .Select(held => Lifted.FirstOrDefault(formula => formula.SweepId == held.ElementId) is { } ? held with { Inputs = Offsets(held) } : held)],
    };

    private IReadOnlyList<long> Offsets(FamilyHeldPlane held) =>
        [.. held.Inputs.Where(Lifted.First(formula => formula.SweepId == held.ElementId).Associated.Contains)];

    public static FamilyProfileValues Of(FamilyModel model, RvtFamilyTypes types)
    {
        var values = Enumerable.Range(0, types.Types.Count).Select(_ => new Dictionary<long, double>()).ToArray();
        var refusals = new RvtFamilyRefusal?[types.Types.Count];
        var lifted = new List<FamilyProfileFormulas>();
        foreach (var formula in model.ProfileFormulas)
        {
            var results = types.Types.Select(type => Calculate(formula, type)).ToList();
            var (saved, _) = results[types.CurrentIndex];
            if (saved == null || !Reproduces(formula, saved))
            {
                // Held as saved: every type has the length the saved type holds, and the types that move what the plane is held
                // by are refused for it.
                foreach (var type in values)
                    foreach (var (own, id) in formula.Synthetic) type[id] = formula.Values[own];
                continue;
            }
            lifted.Add(formula);
            for (int index = 0; index < results.Count; index++)
            {
                var (numbers, refusal) = results[index];
                if (numbers == null) refusals[index] ??= refusal;
                else
                    foreach (var (own, id) in formula.Synthetic) values[index][id] = numbers[own];
            }
        }
        return new(values, refusals, lifted);
    }

    /// <summary>The numbers of the profile family for a type of the host: what the host drives is what the type gives it, a text
    /// that is one; every other parameter is the value the host holds for it, unless the geometry of the profile measures it.</summary>
    private static (IReadOnlyDictionary<long, double>? Numbers, RvtFamilyRefusal? Refusal) Calculate(FamilyProfileFormulas formula,
        RvtFamilyType type)
    {
        var numbers = ElementMeshes.ValuesOf(type);
        Parameter? Text(long host) => type.Parameters.FirstOrDefault(item => item.Id == host && item.StorageType == StorageType.String);
        foreach (long host in formula.Parameters.Values)
            if (!numbers.ContainsKey(host) && Text(host) == null)
                return (null, new("underdetermined", host.ToString(CultureInfo.InvariantCulture)));
        double? Number(long own) => formula.Parameters.TryGetValue(own, out long host) ? numbers.TryGetValue(host, out double driven) ? driven : null
            : !formula.Formulas.Reporting.Contains(own) && formula.Values.TryGetValue(own, out double held) ? held : null;
        string? Given(long own) => formula.Parameters.TryGetValue(own, out long host) && Text(host) is { } text ? text.Value as string ?? "" : null;
        if (formula.Inverse) return Follow(formula, numbers, Number, Given);
        var (values, refusal) = formula.Formulas.Evaluate(Number, Given);
        // A formula of a parameter the host drives has to give what the host does: which of the two Revit drew where they differ
        // was never compared. Only numbers are compared, so a text with a formula is refused, as the formulas take what the formula
        // gives it and not the text of the host.
        if (values != null)
            foreach (var (own, host) in formula.Parameters)
                if (formula.Formulated.Contains(own) && !(values.TryGetValue(own, out double given)
                        && numbers.TryGetValue(host, out double driven) && Close(given, driven)))
                    return (null, new("unsupported-construct", "formula of the profile does not give what the host drives " + own.ToString(CultureInfo.InvariantCulture)));
        // A length that the formulas do not give is no length of this type.
        return values != null && formula.Synthetic.Keys.Any(own => !values.ContainsKey(own))
            ? (null, new("underdetermined", string.Join(", ", formula.Synthetic.Keys.Where(own => !values.ContainsKey(own)))))
            : (values, refusal);
    }

    /// <summary>The numbers of the profile family where the parameter the host drives has a formula of the length the profile is drawn
    /// with: that length is the one that makes the formula give what the host gives. It is found only for a formula that is a
    /// straight line of the length, the one shape a formula was compared with Revit in: one of sums, differences, products and
    /// quotients (<see cref="FamilyLoadedFormulas.Bends"/>) that goes by one step from each whole length to the next. Any other may
    /// give one size by two lengths, and the file does not say which Revit drew.</summary>
    private static (IReadOnlyDictionary<long, double>? Numbers, RvtFamilyRefusal? Refusal) Follow(FamilyProfileFormulas formula,
        IReadOnlyDictionary<long, double> numbers, Func<long, double?> number, Func<long, string?> text)
    {
        var (driven, host) = formula.Parameters.Single();
        long length = formula.Synthetic.Keys.Single();
        var bent = new RvtFamilyRefusal("unsupported-construct",
            "formula of the profile is not a straight line of its length " + length.ToString(CultureInfo.InvariantCulture));
        if (formula.Formulas.Bends) return (null, bent);
        (IReadOnlyDictionary<long, double>? Values, RvtFamilyRefusal? Refusal) At(double size) =>
            formula.Formulas.Evaluate(own => own == length ? size : number(own), text);
        var at = new List<double>();
        for (int size = 0; size <= 8; size++) // more sizes than a formula multiplies lengths
        {
            var (values, refusal) = At(size);
            if (values == null) return (null, refusal);
            if (!values.TryGetValue(driven, out double given)) return (null, new("underdetermined", driven.ToString(CultureInfo.InvariantCulture)));
            at.Add(given);
        }
        if (!(Math.Abs(at[1] - at[0]) > 1e-9) || Enumerable.Range(1, at.Count - 2).Any(i =>
                !(Math.Abs(at[i + 1] - 2 * at[i] + at[i - 1]) <= 1e-9 * (Math.Abs(at[i - 1]) + Math.Abs(at[i]) + Math.Abs(at[i + 1])))))
            return (null, bent);
        if (!numbers.TryGetValue(host, out double wanted)) return (null, new("underdetermined", host.ToString(CultureInfo.InvariantCulture)));
        // The sizes tried do not show a formula that bends elsewhere: the length found has to give back what the host gives.
        var (found, refused) = At((wanted - at[0]) / (at[1] - at[0]));
        return found == null || found.TryGetValue(driven, out double back) && Close(back, wanted) ? (found, refused)
            : (null, new("unsupported-construct", "formula of the profile does not give what the host does by its length " + length.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Whether the formulas give the saved type what the host holds for it: each length that stands for one, and each
    /// number the family calculates that the host holds a value for. What the host drives is what its type gives, so the value the
    /// symbol of the profile holds for it says nothing.</summary>
    private static bool Reproduces(FamilyProfileFormulas formula, IReadOnlyDictionary<long, double> saved) =>
        formula.Synthetic.Keys.All(saved.ContainsKey)
        && formula.Values.All(held => formula.Parameters.ContainsKey(held.Key)
            || !saved.TryGetValue(held.Key, out double calculated) || Close(calculated, held.Value));

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * (Math.Abs(a) + Math.Abs(b));
}