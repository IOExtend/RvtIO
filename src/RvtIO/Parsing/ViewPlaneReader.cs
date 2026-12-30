using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Parsing;

/// <summary>
/// The plane of a view (origin and axes) as the file's own schema stores it in DBView: m_horzDir, m_origin, m_scale, m_vertDir and
/// m_viewDir. A file read by its own layout has no class word the plane scan of <see cref="BlockParser.CollectViewPlanes"/> knows, so
/// the plane comes from the field walk of the view block. The same acceptance rules as the scan apply.
/// </summary>
internal static class ViewPlaneReader
{
    private const string Prefix = AllItemsKeyPrefix + "DBView.";

    internal static string? Key(SchemaClass declaring, SchemaField field) =>
        declaring.Name == "DBView" && field.Name is "m_horzDir" or "m_origin" or "m_vertDir" or "m_viewDir"
            ? Prefix + field.Name : null;

    /// <summary>The origin, horizontal axis, vertical axis and view direction of the view, or null when the block stores no plane
    /// the print can map through.</summary>
    internal static (double[] Origin, double[] Horiz, double[] Vert, double[] ViewDir)? Read(Walk walk)
    {
        if (!walk.RootRead) return null;
        var root = walk.Captures.Where(field => field.QueueIndex == -1 && field.Kind == CaptureKind.Real).ToArray();
        double[]? horizontal = Vector(root, "m_horzDir"), origin = Vector(root, "m_origin"),
            vertical = Vector(root, "m_vertDir"), stored = Vector(root, "m_viewDir");
        if (horizontal == null || origin == null || vertical == null || stored == null
            || root.FirstOrDefault(field => field.Key == Prefix + "m_scale") is not { Key: not null } scaleField
            || !double.IsFinite(scaleField.Real) || scaleField.Real <= 0
            || origin.Any(value => Math.Abs(value) > 1e6)) return null;
        double denominator = 1 / scaleField.Real;
        // an axis-aligned view with a vertical z axis: the stored vector points from the model toward the camera
        // and the horizontal axis follows from the two (the horizontal direction stored beside them is not used)
        if (denominator is >= 2 and <= 1000 && Math.Abs(denominator - Math.Round(denominator)) <= 1e-3
            && Math.Abs(horizontal[2]) <= 1e-9
            && Math.Abs(vertical[0]) <= 1e-6 && Math.Abs(vertical[1]) <= 1e-6 && Math.Abs(vertical[2] - 1) <= 1e-6
            && AxisAligned(stored))
        {
            double dx = -stored[0], dy = -stored[1], dz = -stored[2];
            return (origin, [dy * vertical[2] - dz * vertical[1], dz * vertical[0] - dx * vertical[2], dx * vertical[1] - dy * vertical[0]],
                vertical, [dx, dy, dz]);
        }
        // any other view whose axes are unit vectors in the usual position: the stored axes as they are
        if (Unit(horizontal) && Math.Abs(horizontal[2]) <= 0.01 && Unit(vertical)
            && Math.Abs(vertical[0]) <= 0.01 && Math.Abs(vertical[1]) <= 0.01
            && Unit(stored) && Math.Abs(stored[2]) <= 0.01
            && Math.Abs(horizontal[0] * stored[0] + horizontal[1] * stored[1] + horizontal[2] * stored[2]) <= 0.01)
            return (origin, horizontal, vertical, stored);
        return null;
    }

    private static double[]? Vector(Capture[] root, string name)
    {
        var values = new double[3];
        for (int i = 0; i < 3; i++)
        {
            string key = Prefix + name + "@" + i;
            var found = root.Where(field => field.Key == key).ToArray();
            if (found.Length != 1 || !double.IsFinite(found[0].Real)) return null;
            values[i] = found[0].Real;
        }
        return values;
    }

    private static bool Unit(double[] v)
    {
        double length = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        return length is >= 0.999 and <= 1.001;
    }

    private static bool AxisAligned(double[] v) =>
        v.All(value => Math.Abs(value) < 1e-6 || Math.Abs(Math.Abs(value) - 1) < 1e-6)
        && Math.Abs(Math.Abs(v[0]) + Math.Abs(v[1]) + Math.Abs(v[2]) - 1) < 1e-6;
}
