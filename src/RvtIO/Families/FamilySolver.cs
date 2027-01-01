using System.Globalization;
using System.Numerics;

namespace RvtIO.Families;

/// <summary>
/// Solves the relations of a family for the values of one type. Each coefficient is a double, which is a whole number times
/// a power of two, so which variables the relations determine is found exactly: the coefficients are eliminated as
/// fractions, and the right sides go through the same operations in double. A weak relation holds only what the others leave free; weak ones that disagree are a
/// contradiction. A free variable keeps its stored value where that permits positive held radii. The end of an arc that lies on its circle where
/// the relations leave it a coordinate, or a line to move along (<see cref="FamilyArcEnd"/>), takes it from the circle once its
/// centre and radius are known, and the relations go on from there. A line is the last resort: it is used only for the values
/// that are not solved without it, and then only once nothing else places more.
/// </summary>
internal static class FamilySolver
{
    private const double Tolerance = 1e-6; // feet
    private const double Rounding = 1e-9; // feet: what a number may differ from its stored value by and still be the same
    private const double HalfTurn = 1e-9; // the distance from half a turn (radians) within which an angle is one

    /// <summary>The cosine below which an angle is taken for a right angle, where the slope of a line has no tangent.</summary>
    private const double SlopeLimit = 1e-9;

    /// <summary>Whether a label gives a line a slope: an angle between zero and a half turn, on the side of a right angle that the
    /// file saved it on (<paramref name="obtuse"/>: beyond it), and not a right angle, where a line has no tangent. Revit was shown
    /// to lean the line only so; a number that is none (NaN) gives none.</summary>
    internal static bool GivesSlope(double angle, bool obtuse) =>
        angle > 0 && angle < Math.PI && (angle > Math.PI / 2) == obtuse && Math.Abs(Math.Cos(angle)) > SlopeLimit;

    /// <summary>What a label scales the terms after the first two of a relation by in a type (see <see cref="FamilyEquation.SlopeFunction"/>):
    /// null where the label gives none. The sine and the cosine of an arc's turn are taken up to a right angle, which is the
    /// way the file draws it.</summary>
    internal static double? SlopeScale(FamilyEquation equation, double angle) => equation.SlopeFunction switch
    {
        FamilySlopeFunction.Tangent => GivesSlope(angle, equation.SlopeObtuse) ? Math.Abs(Math.Tan(angle)) : null,
        FamilySlopeFunction.Sine => angle > 0 && angle <= Math.PI / 2 + SlopeLimit ? Turned(angle, true) : null,
        _ => angle > 0 && angle <= Math.PI / 2 + SlopeLimit ? Turned(angle, false) : null,
    };

    /// <summary>The sine or the cosine of the label of a turn: a label within <see cref="SlopeLimit"/> of a right angle is one, whose
    /// cosine is 0 and not the 6e-17 that the nearest double to half a pi has.</summary>
    internal static double Turned(double angle, bool sine) =>
        Math.Abs(angle - Math.PI / 2) <= SlopeLimit ? (sine ? 1 : 0) : sine ? Math.Sin(angle) : Math.Cos(angle);

    /// <summary>The coefficient of the term <paramref name="index"/> of a relation in a type. Of a slope that a label gives (see
    /// <see cref="FamilyEquation.SlopeParameterId"/>), the terms after the first two are the tangent the label has, with the
    /// sign the file draws the line leaning.</summary>
    internal static double Coefficient(FamilyTerm term, int index, double? tangent) =>
        tangent is double slope && index >= 2 ? Math.Sign(term.Coefficient) * slope : term.Coefficient;

    /// <param name="structureOnly">Whether only what the relations determine is asked: an end of an arc is then placed whatever
    /// the values give it, not refused for a line that misses its circle or a side it has none of.</param>
    /// <param name="asked">Variables the relations have to determine besides those the forms use.</param>
    /// <param name="keepStored">Whether a variable the relations do not place stays where it is stored when every relation holds with
    /// it there. Only the family of a document asks it: what a loaded family places for the host is placed by its relations.</param>
    /// <param name="holdsOf">The model whose forms the places to hold are found for: the whole model of the family where
    /// <paramref name="model"/> is what a type shows of it, as the page holds the places found once for every form.</param>
    public static FamilySolution Solve(FamilyModel model, IReadOnlyDictionary<long, double> values, bool structureOnly = false,
        IReadOnlyList<int>? asked = null, bool keepStored = false, FamilyModel? holdsOf = null)
    {
        var solution = Solved(model, values, structureOnly, asked);
        // Only what is refused for lacking a place is looked at again, so that no type that is computed now changes.
        if (keepStored && !structureOnly && solution.Refusal?.Code == "underdetermined")
        {
            var kept = Attempt(model, values, false, asked, exact: false, keepStored: true);
            if (kept.Refusal == null) return kept;
            // A type that moves what the places it leaves free are tied to keeps the oldest element of each group where it is.
            if (Holds(holdsOf ?? model) is { Count: > 0 } holds)
            {
                kept = Attempt(Held(model, holds), values, false, asked, exact: false, keepStored: true);
                if (kept.Refusal == null) return kept;
            }
        }
        return solution;
    }

    /// <summary>The model with the places <paramref name="holds"/> anchored where they are stored.</summary>
    internal static FamilyModel Held(FamilyModel model, IReadOnlyList<FamilyHold> holds)
    {
        var variables = model.Variables.ToList();
        foreach (var hold in holds) variables[hold.Variable] = variables[hold.Variable] with { Anchored = true };
        return model with { Variables = variables };
    }

    // The most places one model has held; a model that needs more is left refused.
    private const int MaxHolds = 16;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FamilyModel, IReadOnlyList<FamilyHold>> HoldsOfModel = new();

    /// <summary>The places of <see cref="FamilyModel.HoldOrder"/> to hold where they are stored for the forms of the model to be
    /// placed: the oldest one still free and connected to an unplaced form, until all forms are placed. The choice uses only the
    /// structure of the relations. Empty when nothing is left free, when the oldest one is of a kind Revit was not seen to hold
    /// (see <see cref="FamilyStay"/>), or when holding what the model lists does not place it.</summary>
    internal static IReadOnlyList<FamilyHold> Holds(FamilyModel model) => HoldsOfModel.GetValue(model, FindHolds);

    /// <summary>The sweeps whose path has an arc or a slanted tangent: no linear relation ties their places to their radii and angles.</summary>
    private static IEnumerable<FamilySweep> CurvedSweeps(FamilyModel model) => model.Sweeps.Where(sweep => sweep.Turn != null
        || sweep.Bends.Any(radius => radius >= 0) || sweep.Slants.OfType<FamilySlant>().Any(slant => slant.Tangent != null));

    /// <summary>The arcs with a second semi-axis.</summary>
    private static IEnumerable<FamilyArcSegment> Ellipses(FamilyModel model) =>
        model.Extrusions.SelectMany(form => (form.Arcs ?? []).SelectMany(loop => loop).Concat(form.Blend?.Arcs ?? []))
            .Concat(model.Revolutions.SelectMany(form => (form.Arcs ?? []).SelectMany(loop => loop)))
            .Concat(model.Sweeps.SelectMany(form => (form.Arcs ?? []).SelectMany(loop => loop)))
            .OfType<FamilyArcSegment>().Where(arc => arc.RadiusV != null);

    private static IReadOnlyList<FamilyHold> FindHolds(FamilyModel model)
    {
        if (model.HoldOrder.Count == 0) return [];
        // Only rebuilt forms and placements need holds. A kept form may retain free places; they are still queried below
        // and checked against the stored geometry when solving a type.
        var relations = model with { Extrusions = [], Revolutions = [], Sweeps = [], Placements = [] };
        var needed = model.Extrusions.SelectMany(UsedBy).Concat(model.Revolutions.SelectMany(UsedBy)).Concat(model.Sweeps.SelectMany(UsedBy))
            .Concat(model.Placements.SelectMany(placement => placement.Origin.Concat(placement.Flex is { } flex ? [flex.Variable] : [])))
            .Distinct().ToList();
        var any = model.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.TrigParameterId }).OfType<long>().Distinct()
            .ToDictionary(id => id, _ => 0.0);
        // What Revit does with an arc, an ellipse or a curved path that the relations leave a place of was not shown (see
        // HoldsWhereStored): holding the oldest place would settle it, so a model with one is left as it is.
        var curved = model.ArcEnds.SelectMany(end => new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius, end.Span?.Variable ?? end.U })
            .Concat(Ellipses(model).SelectMany(arc => new[] { arc.CenterU, arc.CenterV, arc.Radius, arc.RadiusV!.Value }))
            .Concat(CurvedSweeps(model).SelectMany(sweep => UsedBy(sweep))).Distinct().ToList();
        if (curved.Count > 0 && Determined(relations, any, curved).Count < curved.Count) return [];
        var asked = Enumerable.Range(0, model.Variables.Count).ToArray();
        var links = model.Equations.Select(equation => equation.Terms.Where(term => term.Coefficient != 0)
                .Select(term => term.Variable).Distinct().ToArray())
            .Concat(model.ArcEnds.Select(end => new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius, end.Span?.Variable ?? end.U }.Distinct().ToArray()))
            .SelectMany((variables, index) => variables.Select(variable => (variable, index, variables)))
            .ToLookup(link => link.variable);
        var held = new List<FamilyHold>();
        while (true)
        {
            var determined = Determined(Held(relations, held), any, asked);
            var reachable = needed.Where(variable => !determined.Contains(variable)).ToHashSet();
            if (reachable.Count == 0) return held;
            // Already determined places cannot connect two remaining degrees of freedom.
            var pending = new Queue<int>(reachable);
            var visited = new HashSet<int>();
            while (pending.TryDequeue(out int variable))
                foreach (var link in links[variable])
                    if (visited.Add(link.index))
                        foreach (int next in link.variables)
                            if (!determined.Contains(next) && reachable.Add(next)) pending.Enqueue(next);
            // Only a free place that helps place a form can supply its oldest hold.
            if (held.Count == MaxHolds || model.HoldOrder.FirstOrDefault(hold => reachable.Contains(hold.Variable)) is not { Verified: true } nextHold) return [];
            held.Add(nextHold);
        }
    }

    private static FamilySolution Solved(FamilyModel model, IReadOnlyDictionary<long, double> values, bool structureOnly,
        IReadOnlyList<int>? asked)
    {
        var solution = Attempt(model, values, structureOnly, asked, exact: false);
        // The coefficients are eliminated as exact fractions, but the right sides are doubles, and the sines and cosines of the
        // sides of a polygon are no exact numbers: a row whose pivot they leave nearly 0 turns its right side into noise, and a
        // system that has a solution is found to have none. Only what is refused as inconsistent is eliminated again, with the
        // right sides as exact as the coefficients, so that no other result changes in its last bit.
        if (structureOnly || solution.Refusal?.Code != "inconsistent") return solution;
        var again = Attempt(model, values, structureOnly, asked, exact: true);
        if (again.Refusal?.Code != "inconsistent") return again;
        // The shapes the model keeps for arcs that nothing else gives one (KeepShapes) are what contradict each other where the
        // ends of such an arc move apart: Revit was shown to give such an arc the circle through its ends instead, about the
        // centre the other relations place. Keep the shapes of arcs not implicated by the exact solve: those relations can
        // be the only ones placing their ends.
        bool ConflictingShape(FamilyEquation equation) => equation.KeepsShape && again.Conflicts?.Contains(equation.SourceElementId) == true;
        if (!model.Equations.Any(ConflictingShape)) return solution;
        var relaxed = Attempt(model with { Equations = [.. model.Equations.Where(equation => !ConflictingShape(equation))] }, values, false, asked, exact: false);
        return relaxed.Refusal == null ? relaxed : solution;
    }

    /// <summary>Whether a guide is tied, through places the relations leave free, to a place a form or an instance uses. A place
    /// the relations determine passes nothing on: whatever a guide says, it stands where they put it.</summary>
    internal static bool GuidesReachForms(FamilyModel model)
    {
        var any = model.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.TrigParameterId }).OfType<long>().Distinct()
            .ToDictionary(id => id, _ => 0.0);
        var relations = model with
        {
            Extrusions = [], Revolutions = [], Sweeps = [], Placements = [], Stored = new Dictionary<int, FamilyStoredPlaces>(),
        };
        var determined = Determined(relations, any, [.. Enumerable.Range(0, model.Variables.Count)]);
        bool Free(int variable) => !determined.Contains(variable);
        var ties = model.Equations.Select(equation => equation.Terms.Select(term => term.Variable).ToArray())
            .Concat(model.ArcEnds.Select(end => new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius, end.Span?.Variable ?? end.U }))
            .Select(tie => tie.Where(Free).ToArray()).Where(tie => tie.Length > 1).ToList();
        var reached = model.Guides.SelectMany(guide => guide.Terms.Select(term => term.Variable)).Where(Free).ToHashSet();
        for (int count = -1; count != reached.Count;)
        {
            count = reached.Count;
            foreach (var tie in ties.Where(tie => tie.Any(reached.Contains))) reached.UnionWith(tie);
        }
        return reached.Overlaps(model.Extrusions.SelectMany(UsedBy).Concat(model.Revolutions.SelectMany(UsedBy))
            .Concat(model.Sweeps.SelectMany(UsedBy)).Concat(UsedByStored(model))
            .Concat(model.Placements.SelectMany(placement => placement.Origin.Concat(placement.Turn?.Used ?? [])
                .Concat(placement.Flex is { } flex ? [flex.Variable] : []))));
    }

    private static FamilySolution Attempt(FamilyModel model, IReadOnlyDictionary<long, double> values, bool structureOnly,
        IReadOnlyList<int>? asked, bool exact, bool keepStored = false)
    {
        // The guides take no part in choosing: the solution is found without them, retries included, and they are looked at once,
        // on the one chosen. A guide that is not met refuses the type; another solution is never looked for to meet it.
        FamilySolution Chosen(FamilySolution found, bool alongLines, bool centres) =>
            found.Refusal != null || structureOnly || model.Guides.Count == 0 ? found
            : SolveOnce(model, values, structureOnly, asked, alongLines, centres, guides: true, exact: exact, keepStored: keepStored);

        var solution = SolveOnce(model, values, structureOnly, asked, alongLines: false, centres: false, exact: exact, keepStored: keepStored);
        if (solution.Refusal == null || !model.ArcEnds.Any(end => end.Angle == null)) return Chosen(solution, false, false);
        solution = SolveOnce(model, values, structureOnly, asked, alongLines: true, centres: false, exact: exact, keepStored: keepStored);
        // The centre of a circle that the relations leave one coordinate of is looked for only in a model that is refused for
        // lacking it, so that nothing a type is computed with now changes; and not in what only asks about the structure.
        if (structureOnly || solution.Refusal?.Code != "underdetermined") return Chosen(solution, true, false);
        var through = SolveOnce(model, values, structureOnly, asked, alongLines: true, centres: true, exact: exact, keepStored: keepStored);
        return through.Refusal == null ? Chosen(through, true, true) : solution;
    }

    /// <summary>The equations of <paramref name="tested"/> that the other strong relations of the model do not imply, with the
    /// ends of arcs they place on their circles: held with those, each of these changes what the solver holds before the weak
    /// relations, and so which weak relations yield. That is the span of the rows, not only what they determine, and it does not
    /// depend on the values.</summary>
    internal static List<int> NotImpliedByStrong(FamilyModel model, IReadOnlyDictionary<long, double> values, IReadOnlySet<int> tested)
    {
        var notImplied = new List<int>();
        SolveOnce(model, values, structureOnly: true, asked: null, alongLines: false, centres: false, tested, notImplied);
        return notImplied;
    }

    /// <summary>Which of <paramref name="asked"/> the relations determine, found for all of them in one structural pass: a
    /// variable counts as determined where <see cref="Solve"/> asking for it refuses for anything but being underdetermined.</summary>
    internal static HashSet<int> Determined(FamilyModel model, IReadOnlyDictionary<long, double> values, IReadOnlyList<int> asked)
    {
        FamilySolution Attempt(bool alongLines, IReadOnlyList<int> queries, out DeterminationProbe probe)
        {
            probe = new DeterminationProbe(queries);
            return SolveOnce(model, values, structureOnly: true, asked: null, alongLines, centres: false, probe: probe);
        }
        static HashSet<int> Of(FamilySolution solution, DeterminationProbe probe) => solution.Refusal switch
        {
            null => [.. probe.Determined],
            { Code: "underdetermined" } => [],
            // A refusal after the variables were asked (a check of the values, which here need not agree) leaves the undetermined
            // ones undetermined, as a query for one finds; a refusal before it never got to them.
            _ => probe.Collected ? [.. probe.Determined] : [.. probe.Asked],
        };
        var solution = Attempt(false, asked, out var probe);
        if (!model.ArcEnds.Any(end => end.Angle == null)) return Of(solution, probe);
        if (solution.Refusal != null)
        {
            solution = Attempt(true, asked, out probe);
            return Of(solution, probe);
        }

        // A single query that succeeded would not retry: the line pass can place an arc end differently.
        var determined = Of(solution, probe);
        var remaining = asked.Where(variable => !determined.Contains(variable)).ToArray();
        if (remaining.Length > 0)
        {
            solution = Attempt(true, remaining, out probe);
            determined.UnionWith(Of(solution, probe));
        }
        return determined;
    }

    /// <summary>The weak equations of <paramref name="model"/> that the equations at <paramref name="assumed"/> displace: with
    /// those held as strong relations, these yield at their turn where the model without them holds them. Found once for the
    /// model; indexes are into its equations.</summary>
    internal static HashSet<int> WeakDisplaced(FamilyModel model, IReadOnlySet<int> assumed, IReadOnlyDictionary<long, double> values)
    {
        var without = model with { Equations = [.. model.Equations.Where((_, i) => !assumed.Contains(i))] };
        var kept = Enumerable.Range(0, model.Equations.Count).Where(i => !assumed.Contains(i)).ToList();
        List<int> Yielded(FamilyModel equations)
        {
            var yielded = new List<int>();
            var solution = SolveOnce(equations, values, structureOnly: true, asked: null, alongLines: false, centres: false, yielded: yielded);
            if (solution.Refusal != null && equations.ArcEnds.Any(end => end.Angle == null))
            {
                yielded.Clear();
                SolveOnce(equations, values, structureOnly: true, asked: null, alongLines: true, centres: false, yielded: yielded);
            }
            return yielded;
        }
        var held = Yielded(model).ToHashSet();
        var yieldedWithout = Yielded(without).Select(i => kept[i]).ToHashSet();
        return Enumerable.Range(0, model.Equations.Count)
            .Where(i => model.Equations[i].IsWeak && held.Contains(i) && !yieldedWithout.Contains(i)).ToHashSet();
    }

    private sealed class DeterminationProbe(IReadOnlyList<int> asked)
    {
        public IReadOnlyList<int> Asked { get; } = asked;
        public HashSet<int> Determined { get; } = [];

        /// <summary>Whether <see cref="Determined"/> was found, which a solve that is refused earlier does not get to.</summary>
        public bool Collected { get; set; }
    }

    /// <summary>Add coordinates uniquely determined by the locked relations that take no parameter.</summary>
    internal static void AddFixedCoordinates(FamilyModel model, Dictionary<int, double> known)
    {
        var pivots = new Dictionary<int, Row>();
        // A slope a label gives is no relation of the family alone: its coefficients are those of a type.
        foreach (var equation in model.Equations.Where(e => !e.IsWeak && e.ParameterId == null && e.SlopeParameterId == null && e.TrigParameterId == null))
        {
            var row = new Row { Right = equation.Constant };
            foreach (var (variable, coefficient) in equation.Terms)
            {
                if (known.TryGetValue(variable, out double at)) row.Right -= coefficient * at;
                else row.Add(variable, Fraction.Of(coefficient));
            }
            Reduce(row, pivots);
            if (row.Coefficients.Count == 0 && !(Math.Abs(row.Right) <= Tolerance)) return;
            Hold(row, pivots);
        }
        foreach (var (variable, row) in pivots)
            if (row.Coefficients.Count == 1) known[variable] = row.Right;
    }

    /// <summary>The first of the relations <paramref name="tested"/> (indexes into the equations of the model) that the relations
    /// <paramref name="given"/> do not imply, or null when they imply every one. A relation is implied when it is a sum of
    /// multiples of the given ones whatever the values of the parameters, each of which counts as a variable of its own, and
    /// whatever the weak relations hold. Only coefficients are compared, so the answer does not depend on the values. A slope
    /// that a label gives (<see cref="FamilyEquation.SlopeParameterId"/>) has the coefficients of a type: what it implies at the
    /// saved label it need not imply at another, so it implies nothing, and is not implied.</summary>
    internal static int? FirstNotImplied(FamilyModel model, IEnumerable<int> given, IEnumerable<int> tested)
    {
        var parameters = model.Equations.Select(e => e.ParameterId).OfType<long>().Distinct()
            .Select((id, i) => (id, i)).ToDictionary(pair => pair.id, pair => model.Variables.Count + pair.i);
        Row Of(int e)
        {
            var equation = model.Equations[e];
            var row = new Row();
            foreach (var (variable, coefficient) in equation.Terms)
                if (!model.Variables[variable].Anchored) row.Add(variable, Fraction.Of(coefficient));
            if (equation.ParameterId is long parameter) row.Add(parameters[parameter], Fraction.Of(-equation.Sign));
            return row;
        }
        var pivots = new Dictionary<int, Row>();
        foreach (int e in given.Where(e => model.Equations[e].SlopeParameterId == null && model.Equations[e].TrigParameterId == null))
            Hold(Reduce(Of(e), pivots), pivots);
        foreach (int e in tested)
            if (model.Equations[e].SlopeParameterId != null || model.Equations[e].TrigParameterId != null || Reduce(Of(e), pivots).Coefficients.Count > 0) return e;
        return null;
    }

    private static Row Reduce(Row row, Dictionary<int, Row> pivots)
    {
        foreach (int variable in row.Coefficients.Keys.Where(pivots.ContainsKey).ToList())
            row.Subtract(pivots[variable], row.Coefficients[variable]);
        return row;
    }

    private static void Hold(Row row, Dictionary<int, Row> pivots)
    {
        // A row left without variables repeats or contradicts the others: the check of the equations tells which.
        if (row.Coefficients.Count == 0) return;
        int pivot = row.Coefficients.Keys.Min();
        row.Divide(row.Coefficients[pivot]);
        foreach (var other in pivots.Values)
            if (other.Coefficients.TryGetValue(pivot, out var factor)) other.Subtract(row, factor);
        pivots.Add(pivot, row);
    }

    private static FamilySolution SolveOnce(FamilyModel model, IReadOnlyDictionary<long, double> values, bool structureOnly,
        IReadOnlyList<int>? asked, bool alongLines, bool centres, IReadOnlySet<int>? tested = null, List<int>? notImplied = null,
        DeterminationProbe? probe = null, List<int>? yielded = null, bool guides = false, bool exact = false, bool keepStored = false)
    {
        var targets = new double[model.Equations.Count];
        // The tangent a slope takes in this type, where a label gives it; null where the saved coefficients stand.
        var tangents = new double?[model.Equations.Count];
        // A leg that a label turns runs nowhere the file shows at an angle or a length that no leg has.
        foreach (var (angle, length) in structureOnly ? [] : model.TurnedLegs)
        {
            if (values.TryGetValue(angle, out double turned) && !(turned > 0 && turned < Math.PI)) return Refused("unsupported-construct", [angle]);
            if (values.TryGetValue(length, out double reach) && !(reach > 0)) return Refused("unsupported-construct", [length]);
        }
        for (int e = 0; e < model.Equations.Count; e++)
        {
            var equation = model.Equations[e];
            var (target, missing) = equation.TargetIn(values);
            if (target is double known) targets[e] = known;
            else return Refused("underdetermined", [missing!.Value]);
            // What the relations determine does not depend on the values: the structure is asked with the slope as saved.
            if (equation.SlopeParameterId is not long slope || structureOnly) continue;
            if (!values.TryGetValue(slope, out double angle)) return Refused("underdetermined", [slope]);
            if (SlopeScale(equation, angle) is not double scale) return Refused("inconsistent", [equation.SourceElementId]);
            tangents[e] = scale;
        }

        var pivots = new Dictionary<int, Row>(); // reduced: each row holds its own pivot, with 1, and free variables

        Row Reduced(int e, Dictionary<int, Row>? within = null)
        {
            var row = new Row { Right = targets[e], ExactRight = exact ? Exactly(targets[e]) : null };
            var terms = model.Equations[e].Terms;
            for (int t = 0; t < terms.Count; t++)
            {
                var (variable, coefficient) = (terms[t].Variable, Coefficient(terms[t], t, tangents[e]));
                if (model.Variables[variable].Anchored)
                {
                    row.Right -= coefficient * model.Variables[variable].Stored;
                    if (row.ExactRight is { } sum && Exactly(coefficient) is { } c && Exactly(model.Variables[variable].Stored) is { } stored)
                        row.ExactRight = sum - c * stored;
                    else row.ExactRight = null;
                }
                else row.Add(variable, Fraction.Of(coefficient));
            }
            if (row.ExactRight is { } whole) row.Right = whole.Value;
            return Reduce(row, within ?? pivots);
        }
        // A number that is not finite has no exact value: a row that has one goes on with its double.
        static Fraction? Exactly(double value) => double.IsFinite(value) ? Fraction.Of(value) : null;

        bool Determined(int variable) =>
            model.Variables[variable].Anchored || pivots.TryGetValue(variable, out var row) && row.Coefficients.Count == 1;
        double Value(int variable) => model.Variables[variable].Anchored ? model.Variables[variable].Stored : pivots[variable].Right;
        void Place(int variable, double value)
        {
            var row = new Row { Right = value, ExactRight = exact ? Exactly(value) : null };
            row.Add(variable, new Fraction(1));
            Hold(Reduce(row, pivots), pivots);
        }
        // Whether a label gives a side its slope: the side turns in the types, and with it every line the relations hold an end
        // of an arc on through it, whether the end is on that side or tied to it by other relations.
        bool turning = model.Equations.Any(equation => equation.SlopeParameterId != null && equation.SlopeFunction == FamilySlopeFunction.Tangent);
        // The line the relations hold an end of an arc on, when they leave its two coordinates one variable t to move with:
        // u = u0 + u1·t and v = v0 + v1·t. A variable no relation places is its own t.
        (int Free, double U0, double U1, double V0, double V1)? LineOf(FamilyArcEnd end)
        {
            int? free = null;
            bool Along(int variable, out double constant, out double slope)
            {
                int own = variable;
                (constant, slope) = (0, 1);
                if (pivots.TryGetValue(variable, out var row))
                {
                    var rest = row.Coefficients.Where(term => term.Key != variable).ToList();
                    if (rest.Count != 1) return false;
                    (own, constant, slope) = (rest[0].Key, row.Right, -rest[0].Value.Value);
                }
                if (free is int other && other != own) return false;
                free = own;
                return true;
            }
            return Along(end.U, out double u0, out double u1) && Along(end.V, out double v0, out double v1) && free is int t
                ? (t, u0, u1, v0, v1) : null;
        }
        // An end that only a line holds is where the line meets its circle: the meeting nearest to where the end was from the
        // centre as saved (as for an end a line cuts), which has no side to go to when both are as near.
        FamilySolution? PlaceOnLine(FamilyArcEnd end, (int Free, double U0, double U1, double V0, double V1) line)
        {
            double radius = Value(end.Radius), du = line.U0 - Value(end.CenterU), dv = line.V0 - Value(end.CenterV);
            double length = Math.Sqrt(line.U1 * line.U1 + line.V1 * line.V1);
            double distance = Math.Abs(du * line.V1 - dv * line.U1) / length;
            // False for a value that is not a number too: the line misses the circle.
            if (!(distance <= radius + Tolerance) && !structureOnly)
                return Refused("inconsistent", [end.SourceElementId]);
            // Measure from the closest point so a distant intercept cannot cancel the chord in the discriminant.
            double closest = -(line.U1 * du + line.V1 * dv) / length;
            // At a tangent the square root amplifies a few rounding errors into two distinct meetings.
            double gap = radius - distance;
            double roundoff = 8 * (Math.BitIncrement(1.0) - 1.0) * Math.Max(radius, distance);
            double halfChord = gap <= roundoff ? 0 : Math.Sqrt(gap * (radius + distance));
            double first = (closest - halfChord) / length, second = (closest + halfChord) / length;
            double savedU = model.Variables[end.U].Stored - model.Variables[end.CenterU].Stored;
            double savedV = model.Variables[end.V].Stored - model.Variables[end.CenterV].Stored;
            double Away(double t)
            {
                double fromU = du + line.U1 * t - savedU, fromV = dv + line.V1 * t - savedV;
                return Math.Sqrt(fromU * fromU + fromV * fromV);
            }
            double near = Away(first), far = Away(second);
            if (Math.Abs(near - far) <= Tolerance && halfChord > Tolerance && !structureOnly)
                return Refused("underdetermined", [end.SourceElementId]);
            Place(line.Free, near <= far ? first : second);
            return null;
        }
        // Places the ends of arcs whose circle is known and that the relations leave free on one coordinate, or on both when the
        // sketch holds them at their angle, or on a slanted line (LineOf), as long as that places more: what an end places follows it. When the relations leave
        // the radius of an arc free, and place both its ends, one of them held at its angle, the circle is the one through them
        // that has that direction at the held end: from the centre c = held − r·(cos, sin) and |other − c| = r, so that
        // r = −|d|² / (2·d·(cos, sin)) for d = other − held. It is looked for only once the weak relations have held what they
        // can, as they may place the radius themselves.
        FamilySolution? PlaceArcEnds(bool throughEnds)
        {
            for (bool placed = true; placed;)
            {
                placed = false;
                // The first end that only a line holds. It waits until nothing else places more, as another end may fix one of
                // its coordinates.
                (FamilyArcEnd End, (int Free, double U0, double U1, double V0, double V1) Line)? waiting = null;
                foreach (var end in model.ArcEnds)
                {
                    // An end its span places is the centre plus the radius at the angle the span gives, once those are known.
                    if (end.Span is { } span)
                    {
                        if (!Determined(end.CenterU) || !Determined(end.CenterV) || !Determined(end.Radius) || !Determined(span.Variable)
                            || Determined(end.U) && Determined(end.V))
                            continue;
                        double at = span.Base + span.Factor * Value(span.Variable), reach = Value(end.Radius);
                        if (!Determined(end.U)) Place(end.U, Value(end.CenterU) + reach * Math.Cos(at));
                        if (!Determined(end.V)) Place(end.V, Value(end.CenterV) + reach * Math.Sin(at));
                        placed = true;
                        continue;
                    }
                    if (throughEnds && end.Angle is double held && !Determined(end.Radius) && Determined(end.U) && Determined(end.V)
                        && model.ArcEnds.Where(other => other.Angle == null && other.Radius == end.Radius
                            && other.SourceElementId == end.SourceElementId).Select(other => (FamilyArcEnd?)other).FirstOrDefault() is { } free
                        && Determined(free.U) && Determined(free.V))
                    {
                        double dU = Value(free.U) - Value(end.U), dV = Value(free.V) - Value(end.V);
                        double along = dU * Math.Cos(held) + dV * Math.Sin(held);
                        if (Math.Abs(along) > Tolerance)
                        {
                            // Below zero where the circle lies behind the held end: the end that is free is then not on it, as the
                            // check of the ends below finds.
                            Place(end.Radius, -(dU * dU + dV * dV) / (2 * along));
                            placed = true;
                            continue;
                        }
                    }
                    // A circle whose ends the relations place and whose centre they place in one coordinate only is the one through
                    // its two ends about that coordinate: the other coordinate is as far from each end, and the radius follows.
                    if (centres && throughEnds && end.Angle == null && Determined(end.U) && Determined(end.V) && !Determined(end.Radius)
                        && Determined(end.CenterU) != Determined(end.CenterV)
                        && model.ArcEnds.FirstOrDefault(other => (other.U != end.U || other.V != end.V) && other.Angle == null && other.Span == null
                            && other.SourceElementId == end.SourceElementId && other.Radius == end.Radius && other.CenterU == end.CenterU
                            && other.CenterV == end.CenterV && Determined(other.U) && Determined(other.V)) is { } twin)
                    {
                        bool knownU = Determined(end.CenterU);
                        var (a0, b0, a1, b1, heldCentre, openCentre) = knownU
                            ? (Value(end.U), Value(end.V), Value(twin.U), Value(twin.V), end.CenterU, end.CenterV)
                            : (Value(end.V), Value(end.U), Value(twin.V), Value(twin.U), end.CenterV, end.CenterU);
                        var (alongStart, acrossStart, alongEnd, acrossEnd) = knownU ? (end.U, end.V, twin.U, twin.V) : (end.V, end.U, twin.V, twin.U);
                        double between = b1 - b0, centreAlong = Value(heldCentre);
                        // Two ends level across the free coordinate leave the centre anywhere along it.
                        if (!(Math.Abs(between) > Tolerance)) return Refused("underdetermined", [end.SourceElementId]);
                        double d0 = a0 - centreAlong, d1 = a1 - centreAlong;
                        // Solve relative to the first end, so distant coordinates do not cancel the chord in the squared terms.
                        double fromStart = between / 2 + (a1 - a0) * (d1 + d0) / (2 * between);
                        // The centre stays on the side of the chord it is saved on: across it the circle runs the other way round, which
                        // is no motion of the arc that was shown.
                        var kept = model.Variables;
                        double savedSide = (kept[alongEnd].Stored - kept[alongStart].Stored) * (kept[openCentre].Stored - kept[acrossStart].Stored)
                            - (kept[acrossEnd].Stored - kept[acrossStart].Stored) * (kept[heldCentre].Stored - kept[alongStart].Stored);
                        double newSide = (a1 - a0) * fromStart - between * (centreAlong - a0);
                        if (!(savedSide * newSide > 0)) return Refused("underdetermined", [end.SourceElementId]);
                        Place(openCentre, b0 + fromStart);
                        Place(end.Radius, Math.Sqrt(d0 * d0 + fromStart * fromStart));
                        placed = true;
                        continue;
                    }
                    // A centre with one coordinate left free, of a circle whose radius is known and whose end that no angle holds is
                    // placed by the relations: the centre is that far from the end across the known coordinate, on the side of the end
                    // the centre is saved on. Only once the weak relations have held what they can, as they may place the centre.
                    if (centres && throughEnds && end.Angle == null && Determined(end.U) && Determined(end.V) && Determined(end.Radius)
                        && Determined(end.CenterU) != Determined(end.CenterV))
                    {
                        bool knownU = Determined(end.CenterU);
                        var (endAlong, endAcross, centreAlong, centreAcross) = knownU
                            ? (end.U, end.V, end.CenterU, end.CenterV) : (end.V, end.U, end.CenterV, end.CenterU);
                        double reach = Value(end.Radius), distance = Value(endAlong) - Value(centreAlong);
                        if (!(Math.Abs(distance) <= reach + Tolerance)) return Refused("inconsistent", [end.SourceElementId]);
                        double depth = Math.Sqrt(Math.Max(0, reach * reach - distance * distance));
                        double side = model.Variables[endAcross].Stored - model.Variables[centreAcross].Stored;
                        if (!(Math.Abs(side) > Tolerance) && depth > Tolerance) return Refused("underdetermined", [end.SourceElementId]);
                        // A side that is not a number is no side (as Math.sign gives it on the page).
                        Place(centreAcross, Value(endAcross) - (double.IsNaN(side) ? double.NaN : Math.Sign(side)) * depth);
                        placed = true;
                        continue;
                    }
                    if (!Determined(end.CenterU) || !Determined(end.CenterV) || !Determined(end.Radius)) continue;
                    var (knowsU, knowsV) = (Determined(end.U), Determined(end.V));
                    if (knowsU && knowsV) continue;
                    if (end.Angle == null && !knowsU && !knowsV)
                    {
                        if (alongLines && waiting == null && LineOf(end) is { } line) waiting = (end, line);
                        continue;
                    }
                    double radius = Value(end.Radius);
                    if (end.Angle is double angle)
                    {
                        if (!knowsU) Place(end.U, Value(end.CenterU) + radius * Math.Cos(angle));
                        if (!knowsV) Place(end.V, Value(end.CenterV) + radius * Math.Sin(angle));
                        placed = true;
                        continue;
                    }
                    var (known, across, knownCentre, acrossCentre) = knowsU
                        ? (end.U, end.V, end.CenterU, end.CenterV) : (end.V, end.U, end.CenterV, end.CenterU);
                    double offset = Value(known) - Value(knownCentre);
                    // False for a value that is not a number too: the line misses the circle.
                    if (!(Math.Abs(offset) <= radius + Tolerance) && !structureOnly)
                        return Refused("inconsistent", [end.SourceElementId]);
                    double root = Math.Sqrt(Math.Max(0, radius * radius - offset * offset));
                    double saved = model.Variables[across].Stored - model.Variables[acrossCentre].Stored;
                    // Saved where the line touches the circle, the end has no side of the centre to go to once it cuts it.
                    if (!(Math.Abs(saved) > Tolerance) && root > Tolerance && !structureOnly)
                        return Refused("underdetermined", [end.SourceElementId]);
                    // A side that is not a number is no side (as Math.sign gives it on the page): the end is then no number either.
                    Place(across, Value(acrossCentre) + (double.IsNaN(saved) ? double.NaN : Math.Sign(saved)) * root);
                    placed = true;
                }
                if (!placed && waiting is { } last)
                {
                    // Revit was shown to put the end where a line that keeps its slope meets the circle. Where a label gives a
                    // side its slope, the line an end is held on may turn with the label (the end on that side, or a fixed offset
                    // from a point of it), and where it then meets the circle was not shown: no end is placed on a line.
                    if (!structureOnly && turning) return Refused("underdetermined", [last.End.SourceElementId]);
                    if (PlaceOnLine(last.End, last.Line) is { } miss) return miss;
                    placed = true;
                }
            }
            return null;
        }

        var all = Enumerable.Range(0, model.Equations.Count).ToList();
        foreach (int e in all.Where(e => !model.Equations[e].IsWeak && tested?.Contains(e) != true)) Hold(Reduced(e), pivots);
        var strongMiss = PlaceArcEnds(false);
        // NotImpliedByStrong: a row the others reduce to no variables is implied by them. Where the ends could not be placed,
        // nothing is taken for implied.
        if (tested != null)
        {
            notImplied!.AddRange(strongMiss != null ? tested : tested.Where(e => Reduced(e).Coefficients.Count > 0));
            return strongMiss ?? new([], null);
        }
        if (strongMiss != null) return strongMiss;
        var strongPivots = pivots.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());
        // Work-plane offsets yield to driving constraints, but precede unlocked dimensions. Peers must hold together.
        var yielding = new HashSet<int>();
        var disagreeing = new List<int>();
        HashSet<int>? unsettled = null;
        var heldWeak = new HashSet<int>();
        foreach (bool workPlane in new[] { true, false })
        {
            var group = all.Where(e => model.Equations[e].IsWeak && !model.Equations[e].Level && model.Equations[e].WorkPlane == workPlane);
            yielding.UnionWith(group.Where(e => Reduced(e).Coefficients.Count == 0));
            foreach (int e in group.Where(e => !yielding.Contains(e)))
            {
                var row = Reduced(e);
                if (row.Coefficients.Count == 0 && !workPlane && !model.Equations[e].MustHold && SecondOfTwo(e)) yielding.Add(e);
                else if (row.Coefficients.Count == 0 && !(Math.Abs(row.Right) <= Tolerance)) disagreeing.Add(e);
                else
                {
                    if (row.Coefficients.Count > 0) heldWeak.Add(e);
                    Hold(row, pivots);
                }
            }
        }
        // The wish of a free line to stay level, which Revit was seen to give up where the other relations turn the line: it comes
        // after every other weak relation. One that the others contradict or imply alone yields; the rest are held in turn, and one
        // that only the ones held before it contradict is a disagreement, which the choice below must show to change nothing.
        // Where an instance may be stretched too, a wish that the others contradict is a disagreement as well: whether the line turns
        // or the instance is stretched is not known, so the type is refused unless that changes nothing.
        var levels = all.Where(e => model.Equations[e].IsWeak && model.Equations[e].Level).ToList();
        bool stretches = model.Placements.Any(placement => placement.Flex != null);
        foreach (int e in levels.Where(e => Reduced(e).Coefficients.Count == 0).ToList())
            if (stretches &&!(Math.Abs(Reduced(e).Right) <= Tolerance)) disagreeing.Add(e);
            else yielding.Add(e);
        foreach (int e in levels.Where(e => !yielding.Contains(e) && !disagreeing.Contains(e)))
        {
            var row = Reduced(e);
            if (row.Coefficients.Count == 0 && !(Math.Abs(row.Right) <= Tolerance)) disagreeing.Add(e);
            else
            {
                if (row.Coefficients.Count > 0) heldWeak.Add(e);
                Hold(row, pivots);
            }
        }
        // The two segments of one unlocked dimension, a plane m hung between the references a and b. Revit was seen to let a plane
        // between two unlocked dimensions follow the side that moved, and to hold the first segment in the one dimension seen,
        // where that is the side that moves too: so the second yields only where the strong relations place a and b alone, a
        // moves from where it was saved and b does not, and nothing else places m. Any other case keeps its contradiction.
        bool SecondOfTwo(int e)
        {
            var same = all.Where(x => model.Equations[x].SourceElementId == model.Equations[e].SourceElementId).ToList();
            if (same.Count != 2 || same[1] != e || !heldWeak.Contains(same[0])
                || !same.All(x => model.Equations[x].IsWeak && !model.Equations[x].WorkPlane && !model.Equations[x].MustHold
                    && model.Equations[x].SlopeParameterId == null && model.Equations[x].TrigParameterId == null
                    && model.Equations[x].Terms.Count == 2)) return false;
            // a segment is m - a and the next one b - m, as the references run.
            var (first, second) = (model.Equations[same[0]].Terms, model.Equations[same[1]].Terms);
            if (first[0].Coefficient != 1 || first[1].Coefficient != -1 || second[0].Coefficient != 1 || second[1].Coefficient != -1
                || first[0].Variable != second[1].Variable) return false;
            int a = first[1].Variable, m = first[0].Variable, b = second[0].Variable;
            if (a == m || b == m || a == b) return false;
            double? Alone(int variable) => model.Variables[variable].Anchored ? model.Variables[variable].Stored
                : strongPivots.TryGetValue(variable, out var strong) && strong.Coefficients.Count == 1 ? strong.Right : null;
            // A place that is not a number is neither where it was saved nor away from it.
            double? Away(int variable) => Alone(variable) is double at ? Math.Abs(at - model.Variables[variable].Stored) : null;
            return Alone(m) == null && Away(a) > Tolerance && Away(b) <= Tolerance;
        }
        // A weak relation the held ones contradict is no relation the type needs where it does not matter which of the weak ones
        // is let go: every place a form, an instance, an arc end or a group that stays reads is the same in each choice.
        // The ends of arcs are placed after the weak relations are held and may satisfy them then: with arcs the check of the
        // equations below tells.
        if (disagreeing.Count > 0 && model.ArcEnds.Count == 0)
        {
            if (disagreeing.Count > 1) return Refused("inconsistent", [.. disagreeing.Select(e => (long)model.Equations[e].SourceElementId)]);
            var used = UsedVariables(model, asked);
            var base_ = Settle(model, pivots);
            unsettled = [];
            var weak = all.Where(e => model.Equations[e].IsWeak && !yielding.Contains(e)).ToList();
            foreach (int last in weak)
            {
                var other = strongPivots.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());
                foreach (int e in weak.Where(e => e != last).Append(last)) Hold(Reduced(e, other), other);
                var elsewhere = Settle(model, other);
                var differs = Enumerable.Range(0, base_.Length).Where(variable => !(Math.Abs(elsewhere[variable] - base_[variable]) <= Tolerance)).ToList();
                if (differs.Any(used.Contains)) return Refused("inconsistent", [model.Equations[disagreeing[0]].SourceElementId]);
                unsettled.UnionWith(differs);
            }
            yielding.UnionWith(disagreeing);
        }
        // Revit moves an element only when a relation is broken: a variable the relations do not place stays where it is stored
        // when every relation holds with it there, and the type asks nothing of it.
        bool HoldsWhereStored()
        {
            var at = model.Variables.Select((variable, v) => Determined(v) ? Value(v) : variable.Stored).ToArray();
            bool Unmoved(int variable) => Math.Abs(at[variable] - model.Variables[variable].Stored) <= Rounding;
            // The circle of an arc is no linear relation: a rounding of it moves an end that a line holds by far more. An end the
            // relations leave a coordinate of stays only on a circle that is as stored, whole.
            bool Untouched(FamilyArcEnd end) => new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius, end.Span?.Variable ?? end.U }.All(Unmoved);
            // A form with a place no relation gives stays whole as stored or is placed whole by the relations: what Revit does with
            // a free place of a sketch whose other places move, or with the end of an extrusion that moves against a free one, was
            // not shown, and the contour could turn inside out or cross itself.
            bool Whole(IEnumerable<int> used) { var list = used.ToList(); return list.All(Determined) || list.All(Unmoved); }
            return all.All(e => yielding.Contains(e) && !model.Equations[e].MustHold && model.Equations[e].Terms.All(term => Determined(term.Variable))
                    // A relation that yielded with a free place in it was not met in the saved state, nor does it say where the place goes.
                    || Math.Abs(model.Equations[e].Terms.Select((term, t) => Coefficient(term, t, tangents[e]) * at[term.Variable]).Sum() - targets[e]) <= Tolerance)
                && model.ArcEnds.All(end => OnCircle(end, at) && (new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius }.All(Determined) || Untouched(end)))
                && model.Extrusions.All(form => Whole(UsedBy(form))) && model.Revolutions.All(form => Whole(UsedBy(form)))
                && model.Sweeps.All(form => Whole(UsedBy(form))) && model.Stored.Values.All(form => Whole(form.Variables))
                && model.Combinations.All(form => form.Paint.All(paint => paint.Used.All(Determined)))
                // Where an instance of a loaded family stands with a free place, the host that moves it was not shown.
                && model.Placements.All(placement => placement.Origin.Concat(placement.Flex is { } flex ? [flex.Variable] : []).All(Determined))
                // What Revit does with a semi-axis the relations leave free was not shown (see KeepLooseEllipses). A family with a form
                // kept as stored is the exception: there an ellipse none of whose places moved also stays.
                && Ellipses(model).All(arc => { int[] places = [arc.CenterU, arc.CenterV, arc.Radius, arc.RadiusV!.Value];
                    return places.All(Determined) || model.Stored.Count > 0 && places.All(Unmoved); });
        }
        if (yielded != null) yielded.AddRange(all.Where(yielding.Contains));
        if (PlaceArcEnds(true) is { } weakMiss) return weakMiss;
        // The slope a side takes is that of places the relations have found by now, which is no linear relation.
        foreach (var parallel in model.Parallels)
        {
            var (leader, follower) = (parallel.Leader, parallel.Follower);
            if (!leader.Concat([follower[0], follower[2]]).All(Determined)) continue;
            double run = Value(leader[2]) - Value(leader[0]);
            // A side that stands upright or turns over puts the other one on a side of it that was not seen.
            if (!structureOnly && !(run * Math.Sign(model.Variables[leader[2]].Stored - model.Variables[leader[0]].Stored) > Tolerance))
                return Refused("inconsistent", [parallel.SourceElementId]);
            double slope = run == 0 ? 0 : (Value(leader[3]) - Value(leader[1])) / run;
            for (int end = 0; end < 4; end += 2)
                Place(follower[end + 1], Value(leader[1]) + slope * (Value(follower[end]) - Value(leader[0]))
                    + parallel.Offset * Math.Sqrt(1 + slope * slope));
        }
        // Asked after the ends are placed through their circles, as a query for one variable is: that pass finds the radius and the
        // centre of an arc from its ends, and what they place of other arcs follows.
        if (probe != null)
        {
            foreach (int variable in probe.Asked)
                if (Determined(variable)) probe.Determined.Add(variable);
            probe.Collected = true;
        }
        var undetermined = model.Extrusions.Where(extrusion => !UsedBy(extrusion).All(Determined))
            .Select(extrusion => (long)extrusion.ElementId)
            .Concat(model.Revolutions.Where(revolution => !UsedBy(revolution).All(Determined)).Select(revolution => (long)revolution.ElementId))
            .Concat(model.Sweeps.Where(sweep => !UsedBy(sweep).All(Determined)).Select(sweep => (long)sweep.ElementId))
            // A structural query asks what the relations determine, not whether the kept forms are placed.
            .Concat(!structureOnly ? model.Stored.Where(form => !form.Value.Variables.All(Determined)).Select(form => (long)form.Key) : [])
            .Concat(model.Placements.Where(placement => !placement.Origin.Concat(placement.Flex is { } flex ? [flex.Variable] : []).All(Determined))
                .Select(placement => (long)placement.ElementId))
            .Concat(!structureOnly ? model.Combinations.Where(form => !form.Paint.All(paint => paint.Used.All(Determined))).Select(form => (long)form.ElementId) : [])
            .Concat((asked ?? []).Where(variable => !Determined(variable)).Select(variable => (long)variable))
            .ToList();
        if (undetermined.Count > 0 && (structureOnly || !keepStored || !HoldsWhereStored())) return Refused("underdetermined", undetermined);

        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var radii = new List<Row>();
        foreach (int radius in model.ArcEnds.Where(end => end.Angle != null).Select(end => end.Radius).Distinct())
        {
            if (Determined(radius)) continue;
            // Express the radius in changes from the stored free coordinates.
            var row = new Row();
            row.Add(radius, new Fraction(-1));
            Reduce(row, pivots);
            foreach (var (key, value) in row.Coefficients) row.Right -= value.Value * positions[key];
            radii.Add(row);
        }
        if (radii.Any(row => row.Right <= Tolerance))
        {
            // Fitting a radius moves free places, which are to stay where they are stored.
            if (undetermined.Count > 0) return Refused("underdetermined", undetermined);
            FitRadii(radii, positions);
        }
        foreach (var (pivot, row) in pivots)
            positions[pivot] = row.Right - row.Coefficients.Where(term => term.Key != pivot)
                .Sum(term => term.Value.Value * positions[term.Key]);

        var broken = all.Where(e => (!yielding.Contains(e) || model.Equations[e].MustHold) && !(Math.Abs(
                model.Equations[e].Terms.Select((term, t) => Coefficient(term, t, tangents[e]) * positions[term.Variable]).Sum()
                - targets[e]) <= Tolerance))
            .Select(e => (long)model.Equations[e].SourceElementId)
            // Two places a relation reads one from the other may not be one.
            .Concat(model.Apart.Where(apart => !structureOnly && !(Math.Abs(positions[apart.First] - positions[apart.Second]) > Tolerance))
                .Select(apart => (long)apart.SourceElementId))
            // Another thickness or an arc may have placed the side already: it must still run beside its leader.
            .Concat(model.Parallels.Where(parallel => !structureOnly && !Beside(parallel, positions)).Select(parallel => (long)parallel.SourceElementId))
            // An end the relations place must be on its circle, and at its angle when the sketch holds it there.
            .Concat(model.ArcEnds.Where(end => new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius }.All(Determined)
                    && !OnCircle(end, positions))
                .Select(end => (long)end.SourceElementId))
            // At an angle the radius is above zero: below it the end is on the other side of the centre, placed or not.
            .Concat(model.ArcEnds.Where(end => (end.Angle != null || end.Span != null) && !(positions[end.Radius] > Tolerance))
                .Select(end => (long)end.SourceElementId))
            // A span must be positive; the profile checks whether its ends are too close. It stays on the side of half a turn
            // that the saved one is on, as the arc keeps the side its ends are drawn on; at half a turn nothing shows that side.
            .Concat(model.ArcEnds.Where(end => end.Span is { } span && !SpanKept(model.Variables[span.Variable].Stored, positions[span.Variable]))
                .Select(end => (long)end.SourceElementId)).ToList();
        if (broken.Count > 0) return Refused("inconsistent", broken);
        // A group no element of a checked kind holds may not move: where it goes would depend on which element Revit holds.
        if (!structureOnly && model.Stays.FirstOrDefault(stay => !stay.Verified && stay.Variables.Any(variable =>
                !(Math.Abs(positions[variable] - model.Variables[variable].Stored) <= Tolerance))) is { } moved)
            return Refused("unverified-anchor", [moved.ElementId]);
        // A place a form uses that the relations leave free stays where it is stored: no guide may be met by moving it.
        var kept = undetermined.Count == 0 ? null
            : model.Extrusions.SelectMany(UsedBy).Concat(model.Revolutions.SelectMany(UsedBy)).Concat(model.Sweeps.SelectMany(UsedBy))
                .Concat(UsedByStored(model))
                .Concat(model.Placements.SelectMany(placement => placement.Origin.Concat(placement.Flex is { } flex ? [flex.Variable] : [])))
                .Concat(asked ?? []).Where(variable => !Determined(variable)).ToHashSet();
        return guides && UnmetGuide(model, pivots, positions, kept) is { } unmet
            ? Refused("inconsistent", [unmet.SourceElementId]) : new(positions, null) { Unsettled = unsettled ?? [] };
    }

    // The first guide that the chosen positions do not meet. A guide may move only what the relations leave free and nothing else
    // depends on: what they tie to an arc, whose circle is no linear relation, or to a group that stays, directly or through other
    // free places, stands where it was chosen. That goes by whole groups of tied variables, as which of a group is the free one is
    // only a matter of their numbers. The guides must then hold together for some place of the rest.
    private static FamilyEquation? UnmetGuide(FamilyModel model, Dictionary<int, Row> pivots, double[] positions, IReadOnlySet<int>? kept)
    {
        var chosen = model.Stays.SelectMany(stay => stay.Variables).Concat(kept ?? new HashSet<int>())
            .Concat(model.ArcEnds.SelectMany(end => new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius }))
            .Concat(model.ArcEnds.Select(end => end.Span?.Variable).OfType<int>()).ToHashSet();
        for (int count = -1; count != chosen.Count;)
        {
            count = chosen.Count;
            foreach (var row in pivots.Values.Where(row => row.Coefficients.Keys.Any(chosen.Contains))) chosen.UnionWith(row.Coefficients.Keys);
        }
        foreach (var guide in model.Guides)
        {
            var row = new Row { Right = guide.Constant };
            foreach (var (variable, coefficient) in guide.Terms)
            {
                if (model.Variables[variable].Anchored || chosen.Contains(variable)) row.Right -= coefficient * positions[variable];
                else row.Add(variable, Fraction.Of(coefficient));
            }
            Reduce(row, pivots);
            if (row.Coefficients.Count == 0 && !(Math.Abs(row.Right) <= Tolerance)) return guide;
            Hold(row, pivots);
        }
        return null;
    }

    // Maximise the smallest radius by simplex until it is positive. Each radius is the minimum plus a
    // nonnegative slack (keys after the model variables). Initially the smallest has zero slack.
    private static void FitRadii(List<Row> radii, double[] positions)
    {
        int count = positions.Length;
        var minimum = radii.MinBy(row => row.Right)!;
        minimum.Add(count, new Fraction(1));
        var basis = new Dictionary<int, Row>();
        foreach (var row in radii.Where(row => row != minimum))
        {
            row.Subtract(minimum, new Fraction(1));
            basis.Add(count + basis.Count + 1, row);
        }
        while (minimum.Right <= Tolerance)
        {
            // Free coordinates can move either way. Break ties by variable index (Bland's rule).
            int enter = minimum.Coefficients.Where(t => t.Key < count || t.Value.Value < 0)
                .Select(t => t.Key).DefaultIfEmpty(-1).Min();
            if (enter < 0) return;
            double gain = -minimum.Coefficients[enter].Value;
            int leave = -1;
            double limit = double.PositiveInfinity;
            foreach (var (key, row) in basis)
            {
                if (key < count || !row.Coefficients.TryGetValue(enter, out var term) || term.Value * gain <= 0) continue;
                double step = Math.Max(0, row.Right) / Math.Abs(term.Value);
                if (step < limit || step == limit && key < leave) (leave, limit) = (key, step);
            }
            if (leave < 0)
            {
                // No slack limits this direction. Choose a finite step and substitute it in the basic coordinates.
                double step = (1 - minimum.Right) / gain;
                if (enter < count) positions[enter] += step;
                foreach (var row in basis.Values)
                    if (row.Coefficients.TryGetValue(enter, out var term)) row.Right -= term.Value * step;
                break;
            }
            var pivot = basis[leave];
            basis.Remove(leave);
            pivot.Add(leave, new Fraction(1));
            pivot.Divide(pivot.Coefficients[enter]);
            foreach (var row in basis.Values.Append(minimum))
                if (row.Coefficients.TryGetValue(enter, out var factor)) row.Subtract(pivot, factor);
            pivot.Coefficients.Remove(enter);
            basis.Add(enter, pivot);
        }
        foreach (var (key, row) in basis)
            if (key < count) positions[key] += row.Right;
    }

    // Whether both ends of the follower are at the offset from the line of the leader, square to it, on the side it is on.
    private static bool Beside(FamilyParallel parallel, double[] positions)
    {
        var (leader, follower) = (parallel.Leader, parallel.Follower);
        double run = positions[leader[2]] - positions[leader[0]], rise = positions[leader[3]] - positions[leader[1]];
        return Enumerable.Range(0, 2).All(end => Math.Abs((run * (positions[follower[2 * end + 1]] - positions[leader[1]])
            - rise * (positions[follower[2 * end]] - positions[leader[0]])) / Math.Sqrt(run * run + rise * rise)
            - parallel.Offset * Math.Sign(run)) <= Tolerance);
    }

    private static bool OnCircle(FamilyArcEnd end, double[] positions)
    {
        double du = positions[end.U] - positions[end.CenterU], dv = positions[end.V] - positions[end.CenterV];
        double radius = positions[end.Radius];
        double? held = end.Span is { } span ? span.Base + span.Factor * positions[span.Variable] : end.Angle;
        return held is double angle
            ? Math.Abs(du - radius * Math.Cos(angle)) <= Tolerance && Math.Abs(dv - radius * Math.Sin(angle)) <= Tolerance
            : Math.Abs(Math.Sqrt(du * du + dv * dv) - radius) <= Tolerance;
    }

    /// <summary>The variables something outside the relations reads: the forms, what an instance stands at or holds, the ends of
    /// arcs, the groups that stay, and those asked for.</summary>
    private static HashSet<int> UsedVariables(FamilyModel model, IReadOnlyList<int>? asked)
    {
        var used = new HashSet<int>(asked ?? []);
        foreach (var extrusion in model.Extrusions) used.UnionWith(UsedBy(extrusion));
        foreach (var revolution in model.Revolutions) used.UnionWith(UsedBy(revolution));
        foreach (var sweep in model.Sweeps) used.UnionWith(UsedBy(sweep));
        used.UnionWith(UsedByStored(model));
        foreach (var placement in model.Placements)
            used.UnionWith(placement.Origin.Concat(placement.Turn?.Used ?? []).Concat(placement.Flex is { } flex ? [flex.Variable] : []));
        foreach (var end in model.ArcEnds) used.UnionWith([end.U, end.V, end.CenterU, end.CenterV, end.Radius, end.Span?.Variable ?? end.U]);
        foreach (var guide in model.Guides) used.UnionWith(guide.Terms.Select(term => term.Variable));
        used.UnionWith(UsedUnseen(model));
        return used;
    }

    /// <summary>Those of the variables read outside the relations that a page is given nothing else of: the corners of a loaded profile
    /// left to close, the places an instance holds and every group that stays, verified or not. The program of a page lists them, so that
    /// it refuses what <see cref="Solve"/> does.</summary>
    internal static HashSet<int> UsedUnseen(FamilyModel model) =>
    [
        .. model.Meetings.SelectMany(gap => new[] { gap.First.X, gap.First.Y, gap.First.Z, gap.Second.X, gap.Second.Y, gap.Second.Z }),
        .. model.HeldPlanes.SelectMany(plane => plane.Offsets).SelectMany(offset => model.Equations[offset.Equation].Terms).Select(term => term.Variable),
        .. model.Stays.SelectMany(stay => stay.Variables),
        .. model.Combinations.SelectMany(combination => combination.Paint).SelectMany(paint => paint.Used),
    ];

    // The place of every variable when the rows held are all there is: a pivot is what its row says of the free ones, which stand
    // where they are stored.
    private static double[] Settle(FamilyModel model, Dictionary<int, Row> pivots)
    {
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        foreach (var (pivot, row) in pivots)
            positions[pivot] = row.Right - row.Coefficients.Where(term => term.Key != pivot).Sum(term => term.Value.Value * model.Variables[term.Key].Stored);
        return positions;
    }

    /// <summary>The places of the forms kept as the file stores them: each is read like the places a form is built from.</summary>
    internal static IEnumerable<int> UsedByStored(FamilyModel model) => model.Stored.Values.SelectMany(form => form.Variables);

    internal static IEnumerable<int> UsedBy(FamilyExtrusion extrusion)
    {
        foreach (var loop in extrusion.Blend is { } blend ? extrusion.Loops.Append(blend.Loop) : extrusion.Loops)
            foreach (var vertex in loop)
            {
                if (extrusion.Axis != 0) yield return vertex.X;
                if (extrusion.Axis != 1) yield return vertex.Y;
                if (extrusion.Axis != 2) yield return vertex.Z;
            }
        foreach (var arc in (extrusion.Arcs ?? []).SelectMany(loop => loop).Concat(extrusion.Blend?.Arcs ?? []).OfType<FamilyArcSegment>())
        {
            yield return arc.CenterU;
            yield return arc.CenterV;
            yield return arc.Radius;
            if (arc.RadiusV is int across) yield return across;
        }
        yield return extrusion.Start;
        yield return extrusion.End;
    }

    // The corners of a revolution are in its plane, so their coordinates along its normal are the plane's.
    internal static IEnumerable<int> UsedBy(FamilyRevolution revolution)
    {
        foreach (var vertex in revolution.Loops.SelectMany(loop => loop).Concat(revolution.Gaps.SelectMany(gap => new[] { gap.First, gap.Second })))
        {
            if (revolution.Normal != 0) yield return vertex.X;
            if (revolution.Normal != 1) yield return vertex.Y;
            if (revolution.Normal != 2) yield return vertex.Z;
        }
        foreach (var arc in (revolution.Arcs ?? []).SelectMany(loop => loop).OfType<FamilyArcSegment>())
        {
            yield return arc.CenterU;
            yield return arc.CenterV;
            yield return arc.Radius;
            if (arc.RadiusV is int across) yield return across;
        }
        yield return revolution.PlanePosition;
        yield return revolution.AxisPosition;
        if (revolution.AxisAlong >= 0) yield return revolution.AxisAlong;
    }

    // The path of a sweep is used whole, the corners of its profile but for the coordinate along the segment it is drawn on.
    private static IEnumerable<int> UsedBy(FamilySweep sweep)
    {
        foreach (var corner in sweep.Path)
        {
            yield return corner.X;
            yield return corner.Y;
            yield return corner.Z;
        }
        foreach (int radius in sweep.Bends.Where(radius => radius >= 0).Concat(sweep.Slants.OfType<FamilySlant>()
                     .Where(slant => slant.Tangent != null).Select(slant => slant.Tangent!.Radius)))
            yield return radius;
        // The line a leg along no axis lies on places the corners of that leg.
        foreach (var end in sweep.Slants.OfType<FamilySlant>().SelectMany(slant => new[] { slant.From, slant.To }
            .Concat(slant.Tangent is { } tangent ? [tangent.Centre] : [])))
        {
            yield return end.X;
            yield return end.Y;
            yield return end.Z;
        }
        if (sweep.Turn is { } turn)
        {
            yield return turn.Radius;
            yield return turn.Angle;
        }
        if (sweep.ProfileAt >= 0) yield return sweep.ProfileAt;
        int along = sweep.Steps[sweep.On].Axis;
        foreach (var vertex in sweep.Loops.SelectMany(loop => loop).Concat(sweep.Gaps.SelectMany(gap => new[] { gap.First, gap.Second })))
        {
            if (along != 0) yield return vertex.X;
            if (along != 1) yield return vertex.Y;
            if (along != 2) yield return vertex.Z;
        }
        foreach (var arc in (sweep.Arcs ?? []).SelectMany(loop => loop).OfType<FamilyArcSegment>())
        {
            yield return arc.CenterU;
            yield return arc.CenterV;
            yield return arc.Radius;
            if (arc.RadiusV is int across) yield return across;
        }
    }

    // Whether a span (the angle between the ends of an arc) is one the arc keeps its ends on the saved side with.
    private static bool SpanKept(double saved, double span) => saved > Math.PI + HalfTurn
        ? span >= Math.PI + HalfTurn && span < 2 * Math.PI - HalfTurn : span > 0 && span <= Math.PI - HalfTurn;

    private static FamilySolution Refused(string code, IEnumerable<long> ids)
    {
        var distinct = ids.ToHashSet();
        return new(null, new(code, string.Join(", ", distinct.Order().Select(id => id.ToString(CultureInfo.InvariantCulture)))))
        {
            Conflicts = code == "inconsistent" ? distinct : null,
        };
    }

    /// <summary>The double nearest a whole number, and of two as near the one whose last bit is 0, as the page's
    /// <c>Number</c> of a BigInt gives it: .NET 10 converts a BigInteger past 2^53 towards zero instead.</summary>
    internal static double Nearest(BigInteger value)
    {
        var magnitude = BigInteger.Abs(value);
        int shift = (int)magnitude.GetBitLength() - 53;
        if (shift <= 0) return (double)value;
        var kept = magnitude >> shift;
        var rest = magnitude - (kept << shift);
        var half = BigInteger.One << (shift - 1);
        if (rest > half || rest == half && !kept.IsEven) kept += 1;
        return value.Sign * Math.ScaleB((double)kept, shift);
    }

    private sealed class Row
    {
        public Dictionary<int, Fraction> Coefficients { get; } = [];
        public double Right { get; set; }
        /// <summary>The right side as the exact fraction it is, when the elimination is exact; Right is then the double nearest it.</summary>
        public Fraction? ExactRight { get; set; }

        public Row Clone()
        {
            var copy = new Row { Right = Right, ExactRight = ExactRight };
            foreach (var (variable, value) in Coefficients) copy.Coefficients.Add(variable, value);
            return copy;
        }

        public void Add(int variable, Fraction value)
        {
            if (Coefficients.TryGetValue(variable, out var present)) value = present + value;
            if (value.IsZero) Coefficients.Remove(variable);
            else Coefficients[variable] = value;
        }

        public void Subtract(Row other, Fraction factor)
        {
            foreach (var (variable, value) in other.Coefficients) Add(variable, -(factor * value));
            if (ExactRight is { } mine && other.ExactRight is { } theirs)
            {
                ExactRight = mine - factor * theirs;
                Right = ExactRight.Value.Value;
            }
            else
            {
                Right -= factor.Value * other.Right;
                ExactRight = null;
            }
        }

        public void Divide(Fraction divisor)
        {
            foreach (int variable in Coefficients.Keys.ToList()) Coefficients[variable] /= divisor;
            if (ExactRight is { } mine)
            {
                ExactRight = mine / divisor;
                Right = ExactRight.Value.Value;
            }
            else Right /= divisor.Value;
        }
    }

    private readonly struct Fraction
    {
        private readonly BigInteger _numerator;
        private readonly BigInteger _denominator;

        public Fraction(BigInteger numerator, BigInteger denominator)
        {
            var common = BigInteger.GreatestCommonDivisor(numerator, denominator);
            if (denominator.Sign < 0) common = -common;
            _numerator = numerator / common;
            _denominator = denominator / common;
        }

        public Fraction(int whole) : this(whole, BigInteger.One) { }

        /// <summary>The fraction a double is: doubling it is exact, and a finite one is whole after at most 1074 doublings.</summary>
        public static Fraction Of(double value)
        {
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A coefficient must be finite.");
            var denominator = BigInteger.One;
            for (; value != Math.Floor(value); value *= 2) denominator *= 2;
            return new(new BigInteger(value), denominator);
        }

        public bool IsZero => _numerator.IsZero;
        public double Value => Nearest(_numerator) / Nearest(_denominator);

        public static Fraction operator +(Fraction a, Fraction b) =>
            new(a._numerator * b._denominator + b._numerator * a._denominator, a._denominator * b._denominator);
        public static Fraction operator -(Fraction a) => new(-a._numerator, a._denominator);
        public static Fraction operator -(Fraction a, Fraction b) => a + -b;
        public static Fraction operator *(Fraction a, Fraction b) =>
            new(a._numerator * b._numerator, a._denominator * b._denominator);
        public static Fraction operator /(Fraction a, Fraction b) =>
            new(a._numerator * b._denominator, a._denominator * b._numerator);
    }
}
