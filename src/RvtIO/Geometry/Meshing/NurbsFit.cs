using System.Buffers;

namespace RvtIO.Geometry.Meshing;

internal static class NurbsFit
{
    private const int Degree = 3;

    /// <summary>The samples with consecutive duplicates (closer than 1e-9) removed.</summary>
    internal static List<double[]> Distinct(IEnumerable<double[]> samples)
    {
        var result = new List<double[]>();
        foreach (var p in samples)
            if (result.Count == 0 || Math.Abs(p[0] - result[^1][0]) > 1e-9 || Math.Abs(p[1] - result[^1][1]) > 1e-9 || Math.Abs(p[2] - result[^1][2]) > 1e-9)
                result.Add(p);
        return result;
    }

    /// <summary>The interpolating spline of at least three distinct samples; null when the system is singular.</summary>
    internal static Nurbs? Fit(IReadOnlyList<double[]> samples) => FitValues(samples, ChordLengths(samples));

    /// <summary>The cumulative chord lengths of the samples (the knots of the interpolating spline).</summary>
    internal static double[] ChordLengths(IReadOnlyList<double[]> samples)
    {
        var chord = new double[samples.Count];
        for (int i = 1; i < samples.Count; i++)
        {
            double dx = samples[i][0] - samples[i - 1][0], dy = samples[i][1] - samples[i - 1][1], dz = samples[i][2] - samples[i - 1][2];
            chord[i] = chord[i - 1] + Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return chord;
    }

    /// <summary>The interpolating spline of the values (any dimension) at the given parameters: the parameter curve of an edge on a face is the
    /// interpolation of its uv samples with the knots of the 3D edge curve.</summary>
    internal static Nurbs? FitValues(IReadOnlyList<double[]> samples, double[] chord) => FitValues(samples, chord, out _);

    /// <summary><paramref name="inTheBand"/> tells that the four cells of each row decided the answer, not the square matrix.</summary>
    internal static Nurbs? FitValues(IReadOnlyList<double[]> samples, double[] chord, out bool inTheBand)
    {
        inTheBand = false;
        int n = samples.Count, dim = samples[0].Length;
        if (n < 3 || chord.Length != n || !(chord[^1] > 0.0)) return null;
        var knots = new double[n + 6];
        for (int i = 0; i < 4; i++) { knots[i] = chord[0]; knots[n + 2 + i] = chord[n - 1]; }
        for (int i = 1; i < n - 1; i++) knots[3 + i] = chord[i];
        var fitted = FitInTheBand(samples, chord, knots, dim, out inTheBand);
        return inTheBand ? fitted : FitInTheSquare(samples, chord, knots, dim);
    }

    /// <summary>Gaussian elimination with partial pivoting on the rows as they are: four cells from the first column of a row,
    /// then its values. The system of n samples has n + 2 rows, every row has its cells in four neighbouring columns, and a row
    /// with a cell in the pivot column is one of the next three: the pivot row and the rows it is taken from share the four
    /// columns from the pivot on, and nothing is written outside them. The cells are computed in the order and with the
    /// operations of <see cref="FitInTheSquare"/> and have the same bits: the square matrix only adds zeros, which a finite
    /// factor leaves as they are. <paramref name="decided"/> is false where that does not hold: rows that are not laid out so,
    /// a factor or a control point that is not finite.</summary>
    private static Nurbs? FitInTheBand(IReadOnlyList<double[]> samples, double[] chord, double[] knots, int dim, out bool decided)
    {
        const int Band = Degree + 1;
        int n = samples.Count, m = n + 2, stride = Band + dim;
        decided = false;
        var first = new int[m];
        double[] rows = ArrayPool<double>.Shared.Rent(m * stride);
        try
        {
            Array.Clear(rows, 0, m * stride);
            first[0] = FillDerivativeRow(knots, chord[0], rows.AsSpan(0, Band));
            for (int r = 0; r < n; r++)
            {
                int row = (r + 1) * stride;
                first[r + 1] = FillBasisRow(knots, chord[r], rows.AsSpan(row, Band));
                for (int k = 0; k < dim; k++) rows[row + Band + k] = samples[r][k];
            }
            first[m - 1] = FillDerivativeRow(knots, chord[n - 1], rows.AsSpan((m - 1) * stride, Band));
            // parameters that do not grow put a row more than three columns before its own
            for (int r = 0; r < m; r++) if (first[r] < r - Degree) return null;

            for (int c = 0; c < m; c++)
            {
                int last = Math.Min(m - 1, c + Degree);
                int pivot = c;
                for (int r = c + 1; r <= last; r++) if (Math.Abs(Cell(r, c)) > Math.Abs(Cell(pivot, c))) pivot = r;
                if (Math.Abs(Cell(pivot, c)) < 1e-14) { decided = true; return null; }
                if (pivot != c) Swap(c, pivot);
                StartAt(c, c);
                int at = c * stride;
                for (int r = c + 1; r <= last; r++)
                {
                    double f = Cell(r, c) / rows[at];
                    if (f == 0.0) continue;
                    if (!double.IsFinite(f)) return null;
                    StartAt(r, c);
                    int row = r * stride;
                    for (int j = 0; j < stride; j++) rows[row + j] -= f * rows[at + j];
                }
            }

            var cps = new double[m][];
            // a control point four rows on or further has a negative value there, a negative zero included
            var negativeBehind = new bool[dim];
            for (int i = m - 1; i >= 0; i--)
            {
                int row = i * stride;
                var p = new double[dim];
                for (int k = 0; k < dim; k++)
                {
                    if (i + Band < m && double.IsNegative(cps[i + Band][k])) negativeBehind[k] = true;
                    double s = rows[row + Band + k];
                    for (int t = 1; t < Band && i + t < m; t++) s -= rows[row + t] * cps[i + t][k];
                    // The square matrix goes on through the zeros behind the four cells. A zero times a negative value is a
                    // negative zero, and a negative zero less a negative zero is a positive zero: nothing else changes there.
                    if (s == 0.0 && double.IsNegative(s) && negativeBehind[k]) s = 0.0;
                    p[k] = s / rows[row];
                    if (!double.IsFinite(p[k])) return null;
                }
                cps[i] = p;
            }
            decided = true;
            return new Nurbs { Degree = Degree, Knots = knots, ControlPoints = cps };
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rows);
        }

        // the cell of a row in a column: a zero outside its four
        double Cell(int r, int column)
        {
            int t = column - first[r];
            return (uint)t < Band ? rows[r * stride + t] : 0.0;
        }

        void Swap(int r, int other)
        {
            (first[r], first[other]) = (first[other], first[r]);
            var a = rows.AsSpan(r * stride, stride);
            var b = rows.AsSpan(other * stride, stride);
            for (int j = 0; j < stride; j++) (a[j], b[j]) = (b[j], a[j]);
        }

        // Moves the four cells of a row to start at the pivot column: the columns before it are not read again.
        void StartAt(int r, int column)
        {
            int shift = column - first[r];
            if (shift == 0) return;
            var cells = rows.AsSpan(r * stride, Band);
            for (int t = 0; t < Band; t++) cells[t] = t + shift < Band ? cells[t + shift] : 0.0;
            first[r] = column;
        }
    }

    /// <summary>The same elimination on a square matrix of the whole system, a cell for every pair of rows: for the systems
    /// <see cref="FitInTheBand"/> leaves undecided.</summary>
    private static Nurbs? FitInTheSquare(IReadOnlyList<double[]> samples, double[] chord, double[] knots, int dim)
    {
        int n = samples.Count, m = n + 2;
        var a = new double[m, m + dim];
        Span<double> four = stackalloc double[Degree + 1];
        FillRow(0, FillDerivativeRow(knots, chord[0], four), four);
        for (int r = 0; r < n; r++)
        {
            FillRow(r + 1, FillBasisRow(knots, chord[r], four), four);
            for (int k = 0; k < dim; k++) a[r + 1, m + k] = samples[r][k];
        }
        FillRow(m - 1, FillDerivativeRow(knots, chord[n - 1], four), four);
        for (int c = 0; c < m; c++)
        {
            int pivot = c;
            for (int r = c + 1; r < m; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[pivot, c])) pivot = r;
            if (Math.Abs(a[pivot, c]) < 1e-14) return null;
            if (pivot != c) for (int j = 0; j < m + dim; j++) (a[c, j], a[pivot, j]) = (a[pivot, j], a[c, j]);
            for (int r = c + 1; r < m; r++)
            {
                double f = a[r, c] / a[c, c];
                if (f == 0.0) continue;
                for (int j = c; j < m + dim; j++) a[r, j] -= f * a[c, j];
            }
        }
        var cps = new double[m][];
        for (int i = m - 1; i >= 0; i--)
        {
            var p = new double[dim];
            for (int k = 0; k < dim; k++)
            {
                double s = a[i, m + k];
                for (int j = i + 1; j < m; j++) s -= a[i, j] * cps[j][k];
                p[k] = s / a[i, i];
            }
            cps[i] = p;
        }
        return new Nurbs { Degree = Degree, Knots = knots, ControlPoints = cps };

        void FillRow(int row, int start, ReadOnlySpan<double> cells)
        {
            for (int j = 0; j <= Degree; j++) a[row, start + j] = cells[j];
        }
    }

    private static int Span(double[] knots, double t, int count)
    {
        // clamped cubic: the last non empty span for t at the end
        if (t >= knots[count]) return count - 1;
        int s = Degree;
        while (s < count - 1 && t >= knots[s + 1]) s++;
        return s;
    }

    /// <summary>The four basis functions that are not zero at t, into <paramref name="cells"/>; returns the column of the first.</summary>
    private static int FillBasisRow(double[] knots, double t, Span<double> cells)
    {
        int count = knots.Length - Degree - 1;
        int span = Span(knots, t, count);
        Span<double> n = stackalloc double[Degree + 1], left = stackalloc double[Degree + 1], right = stackalloc double[Degree + 1];
        n[0] = 1.0;
        for (int j = 1; j <= Degree; j++)
        {
            left[j] = t - knots[span + 1 - j]; right[j] = knots[span + j] - t;
            double saved = 0.0;
            for (int r = 0; r < j; r++)
            {
                double tmp = n[r] / (right[r + 1] + left[j - r]);
                n[r] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            n[j] = saved;
        }
        for (int j = 0; j <= Degree; j++) cells[j] = n[j];
        return span - Degree;
    }

    /// <summary>The second derivatives of the four basis functions at an end of the clamped knot vector (the NURBS book A2.3), into
    /// <paramref name="cells"/>; returns the column of the first.</summary>
    private static int FillDerivativeRow(double[] knots, double t, Span<double> cells)
    {
        int count = knots.Length - Degree - 1;
        int span = Span(knots, t, count);
        const int nd = 2;
        var ndu = new Table(stackalloc double[(Degree + 1) * (Degree + 1)], Degree + 1);
        Span<double> left = stackalloc double[Degree + 1], right = stackalloc double[Degree + 1];
        ndu[0, 0] = 1.0;
        for (int j = 1; j <= Degree; j++)
        {
            left[j] = t - knots[span + 1 - j]; right[j] = knots[span + j] - t;
            double saved = 0.0;
            for (int r = 0; r < j; r++)
            {
                ndu[j, r] = right[r + 1] + left[j - r];
                double tmp = ndu[r, j - 1] / ndu[j, r];
                ndu[r, j] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            ndu[j, j] = saved;
        }
        var ders = new Table(stackalloc double[(nd + 1) * (Degree + 1)], Degree + 1);
        for (int j = 0; j <= Degree; j++) ders[0, j] = ndu[j, Degree];
        var rows = new Table(stackalloc double[2 * (Degree + 1)], Degree + 1);
        for (int r = 0; r <= Degree; r++)
        {
            int s1 = 0, s2 = 1;
            rows[0, 0] = 1.0;
            for (int k = 1; k <= nd; k++)
            {
                double d = 0.0;
                int rk = r - k, pk = Degree - k;
                if (r >= k)
                {
                    rows[s2, 0] = rows[s1, 0] / ndu[pk + 1, rk];
                    d = rows[s2, 0] * ndu[rk, pk];
                }
                int j1 = rk >= -1 ? 1 : -rk;
                int j2 = r - 1 <= pk ? k - 1 : Degree - r;
                for (int j = j1; j <= j2; j++)
                {
                    rows[s2, j] = (rows[s1, j] - rows[s1, j - 1]) / ndu[pk + 1, rk + j];
                    d += rows[s2, j] * ndu[rk + j, pk];
                }
                if (r <= pk)
                {
                    rows[s2, k] = -rows[s1, k - 1] / ndu[pk + 1, r];
                    d += rows[s2, k] * ndu[r, pk];
                }
                ders[k, r] = d;
                (s1, s2) = (s2, s1);
            }
        }
        double factor = Degree;
        for (int k = 1; k <= nd; k++)
        {
            for (int j = 0; j <= Degree; j++) ders[k, j] *= factor;
            factor *= Degree - k;
        }
        for (int j = 0; j <= Degree; j++) cells[j] = ders[2, j];
        return span - Degree;
    }

    /// <summary>A small table on the stack, addressed by row and column.</summary>
    private readonly ref struct Table(Span<double> cells, int columns)
    {
        private readonly Span<double> _cells = cells;
        internal ref double this[int row, int column] => ref _cells[row * columns + column];
    }
}
