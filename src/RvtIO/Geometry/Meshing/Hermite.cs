namespace RvtIO.Geometry.Meshing;

internal static class Hermite
{
    private static double[] Knots(double[] t)
    {
        var k = new List<double>();
        for (int i = 0; i < t.Length; i++)
            for (int m = 0; m < (i == 0 || i == t.Length - 1 ? 4 : 2); m++) k.Add(t[i]);
        return k.ToArray();
    }

    private static double[][] Control(double[] t, double[][] p, double[][] d)
    {
        var c = new double[2 * t.Length][];
        for (int k = 0; k < t.Length; k++)
        {
            double a = k > 0 ? t[k] - t[k - 1] : 0.0, b = k + 1 < t.Length ? t[k + 1] - t[k] : 0.0;
            c[2 * k] = p[k].Zip(d[k], (x, y) => x - a / 3.0 * y).ToArray();
            c[2 * k + 1] = p[k].Zip(d[k], (x, y) => x + b / 3.0 * y).ToArray();
        }
        return c;
    }

    private static bool Valid(double[] t) => t.Length >= 2 && t.All(double.IsFinite) && Enumerable.Range(1, t.Length - 1).All(i => t[i] > t[i - 1]);

    /// <summary>The curve through the nodes (t[k], p[k]) with the derivatives d[k]; null for fewer than two nodes or parameters that are
    /// not increasing.</summary>
    internal static Nurbs? Curve(double[] t, double[][] p, double[][] d)
    {
        if (!Valid(t) || p.Length != t.Length || d.Length != t.Length) return null;
        return new Nurbs { Degree = 3, Knots = Knots(t), ControlPoints = Control(t, p, d) };
    }

    /// <summary>The surface through the node grid; the node of (u[iu], v[iv]) is at index iv * u.Length + iu (the order of the Revit
    /// record). null for a grid smaller than 2 x 2 or parameters that are not increasing.</summary>
    internal static NurbsSurface? Surface(double[] u, double[] v, double[][] p, double[][] du, double[][] dv, double[][] duv)
    {
        int nu = u.Length, nv = v.Length, n = nu * nv;
        if (!Valid(u) || !Valid(v) || p.Length != n || du.Length != n || dv.Length != n || duv.Length != n) return null;
        var vFactors = new (double Before, double After)[nv];
        for (int j = 0; j < nv; j++)
            vFactors[j] = Factors(v, j);

        var controls = new double[4 * n][];
        int stride = 2 * nv;
        // Each node supplies a 2 x 2 group in the U-major control net. Apply U to
        // the points and V derivatives first, then V, as in the separable construction.
        for (int i = 0; i < nu; i++)
        {
            var (uBefore, uAfter) = Factors(u, i);
            int firstColumn = 2 * i * stride;
            for (int j = 0; j < nv; j++)
            {
                int node = j * nu + i;
                var (vBefore, vAfter) = vFactors[j];
                int at = firstColumn + 2 * j;
                int dimensions = Math.Min(Math.Min(p[node].Length, du[node].Length), Math.Min(dv[node].Length, duv[node].Length));
                var lowLow = controls[at] = new double[dimensions];
                var lowHigh = controls[at + 1] = new double[dimensions];
                var highLow = controls[at + stride] = new double[dimensions];
                var highHigh = controls[at + stride + 1] = new double[dimensions];
                for (int axis = 0; axis < dimensions; axis++)
                {
                    double position = p[node][axis], slopeU = du[node][axis];
                    double slopeV = dv[node][axis], slopeUV = duv[node][axis];
                    double low = position - uBefore * slopeU, high = position + uAfter * slopeU;
                    double lowSlopeV = slopeV - uBefore * slopeUV, highSlopeV = slopeV + uAfter * slopeUV;
                    lowLow[axis] = low - vBefore * lowSlopeV;
                    lowHigh[axis] = low + vAfter * lowSlopeV;
                    highLow[axis] = high - vBefore * highSlopeV;
                    highHigh[axis] = high + vAfter * highSlopeV;
                }
            }
        }
        return new NurbsSurface { DegreeU = 3, DegreeV = 3, KnotsU = Knots(u), KnotsV = Knots(v), ControlPoints = controls };

        static (double Before, double After) Factors(double[] knots, int index) =>
            (index > 0 ? (knots[index] - knots[index - 1]) / 3.0 : 0.0,
                index + 1 < knots.Length ? (knots[index + 1] - knots[index]) / 3.0 : 0.0);
    }
}
