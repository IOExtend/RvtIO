using System.Globalization;
using System.Numerics;

namespace RvtIO.Families;

/// <summary>
/// Solves the relations of a family for the values of one type. The coefficients are whole numbers, so which variables
/// the relations determine is found exactly: the coefficients are eliminated as fractions, and the right sides go through
/// the same operations in double. A weak relation holds only what the others leave free; weak ones that disagree are a
/// contradiction. A variable the relations leave free keeps its stored value.
/// </summary>
internal static class FamilySolver
{
    private const double Tolerance = 1e-6; // feet

    public static FamilySolution Solve(FamilyModel model, IReadOnlyDictionary<long, double> values)
    {
        var targets = new double[model.Equations.Count];
        for (int e = 0; e < model.Equations.Count; e++)
        {
            var equation = model.Equations[e];
            if (equation.ParameterId is not long parameter) targets[e] = equation.Constant;
            else if (values.TryGetValue(parameter, out double value)) targets[e] = equation.Sign * value;
            else return Refused("underdetermined", [parameter]);
        }

        var pivots = new Dictionary<int, Row>(); // reduced: each row holds its own pivot, with 1, and free variables
        Row Reduced(int e)
        {
            var row = new Row { Right = targets[e] };
            foreach (var (variable, coefficient) in model.Equations[e].Terms)
            {
                if (model.Variables[variable].Anchored) row.Right -= coefficient * model.Variables[variable].Stored;
                else row.Add(variable, new Fraction(coefficient));
            }
            foreach (int variable in row.Coefficients.Keys.Where(pivots.ContainsKey).ToList())
                row.Subtract(pivots[variable], row.Coefficients[variable]);
            return row;
        }
        void Hold(Row row)
        {
            // A row left without variables repeats or contradicts the others: the check of the equations tells which.
            if (row.Coefficients.Count == 0) return;
            int pivot = row.Coefficients.Keys.Min();
            row.Divide(row.Coefficients[pivot]);
            foreach (var other in pivots.Values)
                if (other.Coefficients.TryGetValue(pivot, out var factor)) other.Subtract(row, factor);
            pivots.Add(pivot, row);
        }

        var all = Enumerable.Range(0, model.Equations.Count).ToList();
        foreach (int e in all.Where(e => !model.Equations[e].IsWeak)) Hold(Reduced(e));
        // A weak equation about nothing the strong ones leave free yields to them. The others must all hold together.
        var yielding = all.Where(e => model.Equations[e].IsWeak && Reduced(e).Coefficients.Count == 0).ToHashSet();
        foreach (int e in all.Where(e => model.Equations[e].IsWeak && !yielding.Contains(e))) Hold(Reduced(e));

        bool Determined(int variable) =>
            model.Variables[variable].Anchored || pivots.TryGetValue(variable, out var row) && row.Coefficients.Count == 1;
        var undetermined = model.Extrusions.Where(extrusion => !UsedBy(extrusion).All(Determined))
            .Select(extrusion => (long)extrusion.ElementId)
            .Concat(model.Revolutions.Where(revolution => !UsedBy(revolution).All(Determined)).Select(revolution => (long)revolution.ElementId))
            .Concat(model.Sweeps.Where(sweep => !UsedBy(sweep).All(Determined)).Select(sweep => (long)sweep.ElementId))
            .Concat(model.Placements.Where(placement => !placement.Origin.All(Determined)).Select(placement => (long)placement.ElementId))
            .ToList();
        if (undetermined.Count > 0) return Refused("underdetermined", undetermined);

        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        foreach (var (pivot, row) in pivots)
            positions[pivot] = row.Right - row.Coefficients.Where(term => term.Key != pivot)
                .Sum(term => term.Value.Value * model.Variables[term.Key].Stored);

        var broken = all.Where(e => !yielding.Contains(e) && !(Math.Abs(
                model.Equations[e].Terms.Sum(term => term.Coefficient * positions[term.Variable]) - targets[e]) <= Tolerance))
            .Select(e => (long)model.Equations[e].SourceElementId).ToList();
        return broken.Count > 0 ? Refused("inconsistent", broken) : new(positions, null);
    }

    private static IEnumerable<int> UsedBy(FamilyExtrusion extrusion)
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
        }
        yield return extrusion.Start;
        yield return extrusion.End;
    }

    // The corners of a revolution are in its plane, so their coordinates along its normal are the plane's.
    private static IEnumerable<int> UsedBy(FamilyRevolution revolution)
    {
        foreach (var vertex in revolution.Loops.SelectMany(loop => loop))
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
        }
        yield return revolution.PlanePosition;
        yield return revolution.AxisPosition;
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
        foreach (int radius in sweep.Bends.Where(radius => radius >= 0)) yield return radius;
        if (sweep.Turn is { } turn)
        {
            yield return turn.Radius;
            yield return turn.Angle;
        }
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
        }
    }

    private static FamilySolution Refused(string code, IEnumerable<long> ids) => new(null, new(code,
        string.Join(", ", ids.Distinct().Order().Select(id => id.ToString(CultureInfo.InvariantCulture)))));

    private sealed class Row
    {
        public Dictionary<int, Fraction> Coefficients { get; } = [];
        public double Right { get; set; }

        public void Add(int variable, Fraction value)
        {
            if (Coefficients.TryGetValue(variable, out var present)) value = present + value;
            if (value.IsZero) Coefficients.Remove(variable);
            else Coefficients[variable] = value;
        }

        public void Subtract(Row other, Fraction factor)
        {
            foreach (var (variable, value) in other.Coefficients) Add(variable, -(factor * value));
            Right -= factor.Value * other.Right;
        }

        public void Divide(Fraction divisor)
        {
            foreach (int variable in Coefficients.Keys.ToList()) Coefficients[variable] /= divisor;
            Right /= divisor.Value;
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

        public bool IsZero => _numerator.IsZero;
        public double Value => (double)_numerator / (double)_denominator;

        public static Fraction operator +(Fraction a, Fraction b) =>
            new(a._numerator * b._denominator + b._numerator * a._denominator, a._denominator * b._denominator);
        public static Fraction operator -(Fraction a) => new(-a._numerator, a._denominator);
        public static Fraction operator *(Fraction a, Fraction b) =>
            new(a._numerator * b._numerator, a._denominator * b._denominator);
        public static Fraction operator /(Fraction a, Fraction b) =>
            new(a._numerator * b._denominator, a._denominator * b._numerator);
    }
}
