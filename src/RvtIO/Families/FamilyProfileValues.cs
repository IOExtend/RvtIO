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
        var (values, refusal) = formula.Formulas.Evaluate(Number, Given);
        // A length that the formulas do not give is no length of this type.
        return values != null && formula.Synthetic.Keys.Any(own => !values.ContainsKey(own))
            ? (null, new("underdetermined", string.Join(", ", formula.Synthetic.Keys.Where(own => !values.ContainsKey(own)))))
            : (values, refusal);
    }

    /// <summary>Whether the formulas give the saved type what the host holds for it: each length that stands for one, and each
    /// number the family calculates that the host holds a value for.</summary>
    private static bool Reproduces(FamilyProfileFormulas formula, IReadOnlyDictionary<long, double> saved) =>
        formula.Synthetic.Keys.All(saved.ContainsKey)
        && formula.Values.All(held => !saved.TryGetValue(held.Key, out double calculated) || Close(calculated, held.Value));

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * (Math.Abs(a) + Math.Abs(b));
}