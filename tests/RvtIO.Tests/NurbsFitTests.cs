using RvtIO.Geometry.Meshing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The 3D edge curves of the fixtures that are not lines or circles are the natural cubic interpolation of the edge samples
/// (chord length knots): fitting the samples recovered from a dumped curve gives back its knots and control points.</summary>
public class NurbsFitTests
{
    [Fact]
    public void TheDumpedNurbsEdgesAreTheNaturalInterpolationOfTheirSamples()
    {
        using var doc = MeshFixtures.Load("cylinder.mj.json.gz");
        int checkedCurves = 0;
        foreach (var fcase in doc.RootElement.GetProperty("cases").EnumerateArray())
            foreach (var loop in fcase.GetProperty("loops").EnumerateArray())
                foreach (var edge in loop.EnumerateArray())
                {
                    var curve = edge.GetProperty("c");
                    if (curve.GetProperty("t").GetString() != "N") continue;
                    var nb = curve.GetProperty("nb");
                    var dumped = new Nurbs
                    {
                        Degree = nb.GetProperty("d").GetInt32(),
                        Knots = MeshFixtures.Vec(nb.GetProperty("k")),
                        ControlPoints = MeshFixtures.Vecs(nb.GetProperty("c")),
                    };
                    if (dumped.Degree != 3 || dumped.Knots.Length != dumped.ControlPoints.Length + 4) continue;
                    // the samples are the curve at the distinct breakpoints
                    var breaks = new List<double> { dumped.Knots[3] };
                    breaks.AddRange(dumped.Knots.Skip(4).Take(dumped.Knots.Length - 8));
                    breaks.Add(dumped.Knots[^4]);
                    var samples = breaks.Select(t => NurbsEval.Point3d(dumped, t)).ToList();
                    var fitted = NurbsFit.Fit(samples);
                    if (fitted == null) throw new Xunit.Sdk.XunitException($"null: n={samples.Count} first={string.Join(',', samples[0])} second={string.Join(',', samples[1])} last={string.Join(',', samples[^1])} knots={string.Join(' ', dumped.Knots)}");
                    Assert.Equal(dumped.ControlPoints.Length, fitted!.ControlPoints.Length);
                    for (int i = 0; i < dumped.Knots.Length; i++) Assert.Equal(dumped.Knots[i], fitted.Knots[i], 9);
                    for (int i = 0; i < dumped.ControlPoints.Length; i++)
                        for (int k = 0; k < 3; k++) Assert.Equal(dumped.ControlPoints[i][k], fitted.ControlPoints[i][k], 8);
                    checkedCurves++;
                }
        Assert.True(checkedCurves > 100, $"only {checkedCurves} curves checked");
    }

    [Fact]
    public void FewerThanThreeDistinctSamplesAreNotFitted()
    {
        Assert.Null(NurbsFit.Fit([[0, 0, 0], [1, 0, 0]]));
        Assert.Equal(2, NurbsFit.Distinct([[0, 0, 0], [0, 0, 0], [1, 0, 0]]).Count);
    }

    /// <summary>The fit keeps four cells of a row of its system; its knots and control points are, bit for bit, those of the
    /// elimination on the square matrix of the whole system: for curves of every length up to a few thousand samples, in the
    /// plane and in space, with exact zeros, zeros of either sign and repeated coordinates among the samples, with parameters
    /// that repeat, do not grow or are not numbers, and it fails on the same systems. The four cells decide every system of
    /// parameters that grow, and leave to the square matrix the ones whose rows they cannot hold.</summary>
    [Fact]
    public void TheFitInTheBandIsBitForBitTheFitOnTheSquareMatrix()
    {
        const int Rounds = 14;
        var random = new Random(20261129);
        int fitted = 0, singular = 0, negativeZeros = 0, inTheBand = 0;
        foreach (int n in Enumerable.Range(3, 60).Concat([97, 128, 255, 400, 2000]))
            for (int round = 0; round < Rounds; round++)
            {
                // the points of an edge, and its parameter curve on a face: both are fitted with the chord lengths of the points
                var points = Samples(n, 3, round);
                var parameters = Samples(n, 2, round);
                double[] chord = round switch
                {
                    5 => [.. Enumerable.Range(0, n).Select(i => (double)i * i)],
                    6 or 7 or 9 => [.. Enumerable.Range(0, n).Select(i => (double)i)],
                    8 => [.. Enumerable.Range(0, n).Select(i => (double)(i % 2 == 0 ? i : i - 3))],          // do not grow
                    10 => [.. Enumerable.Range(0, n).Select(i => i == n / 2 ? double.NaN : i)],
                    // one parameter behind the one before it: its row starts three columns before its own, the most there is
                    11 => [.. Enumerable.Range(0, n).Select(i => i == n / 2 ? i - 1.5 : i)],
                    // and behind three before it: its row starts further back than the four cells reach
                    12 => [.. Enumerable.Range(0, n).Select(i => i == n / 2 ? i - 3.5 : i)],
                    13 => [.. Enumerable.Range(0, n).Select(i => (double)i)],
                    _ => ReferenceChordLengths(points),                                                       // repeat in round 3
                };
                if (round < 5) Assert.Equal(Bits(chord), Bits(NurbsFit.ChordLengths(points)));
                foreach (var samples in new[] { points, parameters })
                {
                    var expected = ReferenceFitValues(samples, chord);
                    var actual = NurbsFit.FitValues(samples, chord, out bool band);

                    // rounds 0 to 7 have numbers for samples; in 10 and 12 a row starts further back than four cells reach
                    bool grows = chord.Zip(chord.Skip(1)).All(pair => pair.Second > pair.First);
                    if (round <= 7 && grows) Assert.True(band, $"round {round}, {n} samples: left to the square matrix");
                    if (round is 10 or 12 && n >= 8) Assert.False(band, $"round {round}, {n} samples: decided in the band");
                    if (band) inTheBand++;
                    if (expected == null) { Assert.Null(actual); singular++; continue; }
                    Assert.NotNull(actual);
                    Assert.Equal(Bits(expected.Knots), Bits(actual.Knots));
                    Assert.Equal(expected.ControlPoints.Length, actual.ControlPoints.Length);
                    for (int i = 0; i < expected.ControlPoints.Length; i++)
                        Assert.Equal(Bits(expected.ControlPoints[i]), Bits(actual.ControlPoints[i]));
                    fitted++;
                    negativeZeros += expected.ControlPoints.Sum(point => point.Count(value => value == 0.0 && double.IsNegative(value)));
                }
            }
        Assert.True(fitted > 800 && singular > 20 && inTheBand > 1000, $"{fitted} curves fitted, {singular} singular, {inTheBand} decided in the band");
        Assert.True(negativeZeros > 1000, $"only {negativeZeros} negative zeros among the control points");

        List<double[]> Samples(int count, int dim, int round)
        {
            var samples = new List<double[]>(count);
            for (int i = 0; i < count; i++)
            {
                var point = new double[dim];
                for (int k = 0; k < dim; k++)
                    point[k] = (round, k) switch
                    {
                        (1, 0) => 0.0,                                   // a curve in a coordinate plane
                        (2, 1) => -0.0,
                        (3, _) => Math.Round(random.NextDouble() * 4),   // repeated coordinates
                        (6, _) => random.Next(2) == 0 ? 0.0 : -0.0,      // zeros of either sign
                        (7, _) => random.Next(4) switch { 0 => 0.0, 1 => -0.0, 2 => 1.0, _ => -1.0 },
                        (13, _) => (random.NextDouble() - 0.5) * double.MaxValue,   // sums that overflow
                        _ => (random.NextDouble() - 0.5) * 100,
                    };
                if (round == 4) point[0] = i;                            // strictly increasing: never singular
                if (round == 9 && i == count / 2) point[0] = dim == 3 ? double.NaN : double.PositiveInfinity;
                samples.Add(point);
            }
            return samples;
        }

        // every value bit for bit; a value that is not a number has no sign or payload to keep (they follow the operand order)
        static long[] Bits(double[] values) => [.. values.Select(value => double.IsNaN(value) ? long.MaxValue : BitConverter.DoubleToInt64Bits(value))];
    }

    /// <summary>The fit of a long curve allocates in proportion to its samples: no cell for every pair of them.</summary>
    [Fact]
    public void TheFitOfALongCurveAllocatesNoSquareOfItsSamples()
    {
        const int n = 4000;
        var random = new Random(7);
        var samples = Enumerable.Range(0, n).Select(i => new[] { (double)i, random.NextDouble(), random.NextDouble() }).ToList();
        var chord = NurbsFit.ChordLengths(samples);
        NurbsFit.FitValues(samples, chord);   // the first fit rents the rows

        long before = GC.GetAllocatedBytesForCurrentThread();
        var fitted = NurbsFit.FitValues(samples, chord);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.NotNull(fitted);
        Assert.Equal(n + 2, fitted.ControlPoints.Length);
        // the square matrix of this system takes 128 MB
        Assert.True(allocated < 1024 * 1024, $"{allocated} bytes allocated");
    }

    // The fit as it was on a square matrix of its own: the reference of the test above.
    private static double[] ReferenceChordLengths(IReadOnlyList<double[]> samples) => ChordLengths(samples);

    private static Nurbs? ReferenceFitValues(IReadOnlyList<double[]> samples, double[] chord) => FitValues(samples, chord);

    private const int Degree = 3;



    /// <summary>The cumulative chord lengths of the samples (the knots of the interpolating spline).</summary>
    private static double[] ChordLengths(IReadOnlyList<double[]> samples)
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
    private static Nurbs? FitValues(IReadOnlyList<double[]> samples, double[] chord)
    {
        int n = samples.Count, dim = samples[0].Length;
        if (n < 3 || chord.Length != n || !(chord[^1] > 0.0)) return null;
        var knots = new double[n + 6];
        for (int i = 0; i < 4; i++) { knots[i] = chord[0]; knots[n + 2 + i] = chord[n - 1]; }
        for (int i = 1; i < n - 1; i++) knots[3 + i] = chord[i];
        int m = n + 2;
        var a = new double[m, m + dim];
        FillDerivativeRow(knots, chord[0], 0, a, m);
        for (int r = 0; r < n; r++)
        {
            var row = Basis(knots, chord[r]);
            for (int j = 0; j < m; j++) a[r + 1, j] = row[j];
            for (int k = 0; k < dim; k++) a[r + 1, m + k] = samples[r][k];
        }
        FillDerivativeRow(knots, chord[n - 1], m - 1, a, m);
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
    }

    private static int Span(double[] knots, double t, int count)
    {
        // clamped cubic: the last non empty span for t at the end
        if (t >= knots[count]) return count - 1;
        int s = Degree;
        while (s < count - 1 && t >= knots[s + 1]) s++;
        return s;
    }

    /// <summary>All basis functions at t (only four are non zero).</summary>
    private static double[] Basis(double[] knots, double t)
    {
        int count = knots.Length - Degree - 1;
        var result = new double[count];
        int span = Span(knots, t, count);
        var n = new double[Degree + 1]; var left = new double[Degree + 1]; var right = new double[Degree + 1];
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
        for (int j = 0; j <= Degree; j++) result[span - Degree + j] = n[j];
        return result;
    }

    /// <summary>Row of the second derivatives of the basis functions at an end of the clamped knot vector (the NURBS book A2.3).</summary>
    private static void FillDerivativeRow(double[] knots, double t, int row, double[,] a, int m)
    {
        int count = knots.Length - Degree - 1;
        int span = Span(knots, t, count);
        const int nd = 2;
        var ndu = new double[Degree + 1, Degree + 1]; var left = new double[Degree + 1]; var right = new double[Degree + 1];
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
        var ders = new double[nd + 1, Degree + 1];
        for (int j = 0; j <= Degree; j++) ders[0, j] = ndu[j, Degree];
        var rows = new double[2, Degree + 1];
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
        for (int j = 0; j <= Degree; j++) a[row, span - Degree + j] = ders[2, j];
    }
}
