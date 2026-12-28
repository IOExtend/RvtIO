namespace RvtIO.Internal;

/// <summary>
/// A curved surface of the file as a surface of revolution: a profile in the half plane of the radius and the height, turned
/// about the axis <c>Z</c>. The profile is a line (a cylinder, a cone, a revolved line) or a circle (a revolved arc).
/// </summary>
internal sealed class ExactSurface
{
    private readonly double[] _origin, _x, _y, _z;
    // The profile: with a radius of 0 the line through (_radial, _height) along the unit (_along, _up), else the circle about that point.
    private readonly double _radial, _height, _along, _up, _radius;

    private ExactSurface(double[] origin, double[] x, double[] y, double[] z, double radial, double height, double along, double up,
        double radius)
        => (_origin, _x, _y, _z, _radial, _height, _along, _up, _radius) = (origin, x, y, z, radial, height, along, up, radius);

    /// <summary>The cylinder of radius |<paramref name="radius"/>| about the axis, or null when the frame is not of unit axes.</summary>
    internal static ExactSurface? Cylinder(double[] origin, double[] x, double[] y, double[] z, double radius)
        => double.IsFinite(radius) && radius != 0 ? Of(origin, x, y, z, Math.Abs(radius), 0, 0, 1, 0) : null;

    /// <summary>The cone of the half angle about the axis with its apex at the origin, or null.</summary>
    internal static ExactSurface? Cone(double[] origin, double[] x, double[] y, double[] z, double halfAngle)
        => double.IsFinite(halfAngle) ? Of(origin, x, y, z, 0, 0, Math.Sin(halfAngle), Math.Cos(halfAngle), 0) : null;

    /// <summary>The line through (radius, height) along (<paramref name="along"/>, <paramref name="up"/>) turned about the axis, or null.</summary>
    internal static ExactSurface? RevolvedLine(double[] origin, double[] x, double[] y, double[] z, double radial, double height,
        double along, double up)
    {
        double length = Math.Sqrt(along * along + up * up);
        return length > 0 && double.IsFinite(length) ? Of(origin, x, y, z, radial, height, along / length, up / length, 0) : null;
    }

    /// <summary>The circle of <paramref name="radius"/> about (radius, height) turned about the axis (a torus, a sphere), or null.</summary>
    internal static ExactSurface? RevolvedCircle(double[] origin, double[] x, double[] y, double[] z, double radial, double height,
        double radius)
        => double.IsFinite(radius) && radius != 0 ? Of(origin, x, y, z, radial, height, 0, 0, Math.Abs(radius)) : null;

    private static ExactSurface? Of(double[] origin, double[] x, double[] y, double[] z, double radial, double height, double along,
        double up, double radius)
    {
        static bool Unit(double[] a) => Math.Abs(Dot(a, a) - 1) < 1e-8;
        if (!double.IsFinite(radial) || !double.IsFinite(height) || !origin.Take(3).All(double.IsFinite)
            || !Unit(x) || !Unit(y) || !Unit(z) || Math.Abs(Dot(x, y)) > 1e-8 || Math.Abs(Dot(x, z)) > 1e-8 || Math.Abs(Dot(y, z)) > 1e-8)
            return null;
        return new((double[])origin.Clone(), (double[])x.Clone(), (double[])y.Clone(), (double[])z.Clone(), radial, height, along, up, radius);
    }

    internal const int MatchCoordinateCount = 17;
    internal const double MatchTolerance = 1e-9;

    /// <summary>The frame, profile and radius used to compare surfaces.</summary>
    internal void CopyMatchCoordinates(Span<double> to)
    {
        _origin.AsSpan(0, 3).CopyTo(to);
        _x.AsSpan(0, 3).CopyTo(to[3..]);
        _y.AsSpan(0, 3).CopyTo(to[6..]);
        _z.AsSpan(0, 3).CopyTo(to[9..]);
        (to[12], to[13], to[14], to[15], to[16]) = (_radial, _height, _along, _up, _radius);
    }

    /// <summary>Whether both are the one surface: the same frame, profile and radius, within a billionth.</summary>
    internal bool SameAs(ExactSurface other)
    {
        static bool Close(double a, double b) => Math.Abs(a - b) <= MatchTolerance;
        static bool Close3(double[] a, double[] b) => Close(a[0], b[0]) && Close(a[1], b[1]) && Close(a[2], b[2]);
        return Close3(_origin, other._origin) && Close3(_x, other._x) && Close3(_y, other._y) && Close3(_z, other._z)
            && Close(_radial, other._radial) && Close(_height, other._height) && Close(_along, other._along) && Close(_up, other._up)
            && Close(_radius, other._radius);
    }

    /// <summary>The surface moved by a rigid placement of twelve values (see <c>GeoInstance.Transform</c>).</summary>
    internal ExactSurface Placed(double[] t)
    {
        double[] Turn(double[] a) =>
        [
            a[0] * t[0] + a[1] * t[1] + a[2] * t[2], a[0] * t[3] + a[1] * t[4] + a[2] * t[5], a[0] * t[6] + a[1] * t[7] + a[2] * t[8],
        ];
        var origin = Turn(_origin);
        for (int axis = 0; axis < 3; axis++) origin[axis] += t[9 + axis];
        return new(origin, Turn(_x), Turn(_y), Turn(_z), _radial, _height, _along, _up, _radius);
    }

    /// <summary>The surface moved by a placement of twelve values that also scales it the same every way, or null for another
    /// placement.</summary>
    internal ExactSurface? Scaled(double[] t)
    {
        var moved = Placed(t);
        double scale = Math.Sqrt(Dot(moved._x, moved._x));
        if (!(scale > 0)) return null;
        double[] Unit(double[] a) => [a[0] / scale, a[1] / scale, a[2] / scale];
        // Axes that the placement stretches differently are no unit axes that are square to one another.
        return Of(moved._origin, Unit(moved._x), Unit(moved._y), Unit(moved._z), _radial * scale, _height * scale, _along, _up,
            _radius * scale);
    }

    /// <summary>The unit normal of the surface beside a point, or null where it has no one: on the axis only a normal along the
    /// axis is the same from every side (the apex of a cone has another along each).</summary>
    internal double[]? NormalAt(double[] point)
    {
        if (!TryLocate(point, out _, out var normal, out _, out _)) return null;
        if (Math.Abs(Dot(normal, _z)) > 1 - 1e-9) return normal;
        double[] d = [point[0] - _origin[0], point[1] - _origin[1], point[2] - _origin[2]];
        double a = Dot(d, _x), b = Dot(d, _y);
        // Nearer the axis than a millionth of a foot, the side the point is on is the noise of its numbers.
        return a * a + b * b > 1e-12 ? normal : null;
    }

    /// <summary>Where a point stands on the surface: the nearest point of it, its unit normal there, the angle about the axis (NaN for
    /// a point of the axis) and, for a revolved circle, the angle along the profile (else 0). False where the nearest point is not one.</summary>
    internal bool TryLocate(double[] point, out double[] nearest, out double[] normal, out double turn, out double along)
    {
        double[] d = [point[0] - _origin[0], point[1] - _origin[1], point[2] - _origin[2]];
        double a = Dot(d, _x), b = Dot(d, _y), h = Dot(d, _z), rho = Math.Sqrt(a * a + b * b);
        bool onAxis = rho < 1e-9;
        double cos = onAxis ? 1 : a / rho, sin = onAxis ? 0 : b / rho;
        double best = double.PositiveInfinity, radial = 0, height = 0, outRadial = 0, outHeight = 0, side = 1;
        along = 0;
        // The point lies in the half plane of the profile at its own angle, or at the opposite angle with a negative radius.
        foreach (double s in (ReadOnlySpan<double>)[1, -1])
        {
            double qr = s * rho - _radial, qh = h - _height, r, v, nr, nh, turned = 0;
            if (_radius == 0)
            {
                double t = qr * _along + qh * _up;
                (r, v, nr, nh) = (_radial + t * _along, _height + t * _up, -_up, _along);
            }
            else
            {
                double length = Math.Sqrt(qr * qr + qh * qh);
                if (length < 1e-12) continue;
                (nr, nh) = (qr / length, qh / length);
                (r, v) = (_radial + _radius * nr, _height + _radius * nh);
                turned = Math.Atan2(nh, nr);
            }
            double distance = (s * rho - r) * (s * rho - r) + (h - v) * (h - v);
            // The other half plane is taken only when it is clearly nearer: for a sphere both hold the same circle, and the noise
            // of the numbers would choose between them.
            if (distance < best - 1e-14) (best, radial, height, outRadial, outHeight, side, along) = (distance, r, v, nr, nh, s, turned);
        }
        double[] Combine(double r, double v) =>
        [
            side * r * (cos * _x[0] + sin * _y[0]) + v * _z[0], side * r * (cos * _x[1] + sin * _y[1]) + v * _z[1],
            side * r * (cos * _x[2] + sin * _y[2]) + v * _z[2],
        ];
        nearest = Combine(radial, height);
        for (int axis = 0; axis < 3; axis++) nearest[axis] += _origin[axis];
        normal = Combine(outRadial, outHeight);
        // Nearer the axis than a millionth of a foot, the angle of a point is the noise of its numbers: it has none.
        turn = rho < 1e-6 ? double.NaN : Math.Atan2(side * sin, side * cos);
        // A point of the axis has no direction off it, so only a point of the surface there is one.
        return double.IsFinite(best) && (!onAxis || best < 1e-14);
    }

    /// <summary>Whether the profile is a circle (a torus, a sphere), whose place along it is an angle that goes round.</summary>
    internal bool ProfileIsCircle => _radius != 0;

    /// <summary>Where a point stands on the surface in its own coordinates: the angle about the axis and the place along the
    /// profile (the length along a line, the angle on a circle). False where the point has no such place.</summary>
    internal bool TryParameters(double[] point, out double turn, out double along)
    {
        if (!TryLocate(point, out var nearest, out _, out turn, out along) || double.IsNaN(turn)) return false;
        if (_radius == 0)
        {
            double[] d = [nearest[0] - _origin[0], nearest[1] - _origin[1], nearest[2] - _origin[2]];
            double radial = Dot(d, _x) * Math.Cos(turn) + Dot(d, _y) * Math.Sin(turn);
            along = (radial - _radial) * _along + (Dot(d, _z) - _height) * _up;
        }
        return true;
    }

    /// <summary>The point of the surface at an angle about the axis and a place on the profile (see <see cref="TryParameters"/>).</summary>
    internal double[] PointAt(double turn, double along)
    {
        var (r, h) = _radius == 0 ? (_radial + along * _along, _height + along * _up)
            : (_radial + _radius * Math.Cos(along), _height + _radius * Math.Sin(along));
        double cos = Math.Cos(turn), sin = Math.Sin(turn);
        return [.. Enumerable.Range(0, 3).Select(k => _origin[k] + r * (cos * _x[k] + sin * _y[k]) + h * _z[k])];
    }

    /// <summary>The point of the surface halfway between two points of it in its own coordinates, the angle about the axis and the
    /// place on the profile, so that it lies between them however flat the surface is. Null when neither has an angle, or when
    /// they are half a turn apart and there is no one way between.</summary>
    internal double[]? Between(double[] a, double[] b)
    {
        if (!TryLocate(a, out var first, out _, out double turnA, out double alongA)
            || !TryLocate(b, out var second, out _, out double turnB, out double alongB)) return null;
        // A point of the axis takes the angle of the other.
        if (double.IsNaN(turnA)) turnA = turnB;
        if (double.IsNaN(turnB)) turnB = turnA;
        static double Way(double from, double to) => Math.IEEERemainder(to - from, 2 * Math.PI);
        double turned = Way(turnA, turnB), swept = Way(alongA, alongB);
        if (!(Math.Abs(turned) < Math.PI - 1e-6 && Math.Abs(swept) < Math.PI - 1e-6)) return null;

        (double R, double H) Profile(double[] p, double turn)
        {
            double[] d = [p[0] - _origin[0], p[1] - _origin[1], p[2] - _origin[2]];
            return (Dot(d, _x) * Math.Cos(turn) + Dot(d, _y) * Math.Sin(turn), Dot(d, _z));
        }
        var (one, other) = (Profile(first, turnA), Profile(second, turnB));
        var (r, h) = _radius == 0 ? ((one.R + other.R) / 2, (one.H + other.H) / 2)
            : (_radial + _radius * Math.Cos(alongA + swept / 2), _height + _radius * Math.Sin(alongA + swept / 2));
        double middle = turnA + turned / 2, cos = Math.Cos(middle), sin = Math.Sin(middle);
        return [.. Enumerable.Range(0, 3).Select(k => _origin[k] + r * (cos * _x[k] + sin * _y[k]) + h * _z[k])];
    }

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
