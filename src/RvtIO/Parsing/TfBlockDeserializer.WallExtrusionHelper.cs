namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    /// <summary>The serialized profile helper of an own wall root: <paramref name="Present"/> is false for a readable
    /// wall without a VWallExtrusionHelper cell, otherwise Complete is ExtrusionHelper.m_complete and
    /// LoopCurveCounts the number of curves of each ElementExtrusionHelper.m_pCurveLoops loop, in source order. OutlineCount is
    /// the number of those loops that are not holes, null when it is not known (see <see cref="CountOutlines"/>).</summary>
    internal sealed record OwnWallHelperInput(ushort RootClassId, bool Present, bool Complete, IReadOnlyList<int> LoopCurveCounts,
        int? OutlineCount = null);

    /// <summary>Reads the profile helper from the complete owned FIFO of an own wall root (class 3524/361).
    /// Null when the frame is not completely readable or the helper is ambiguous (several cells, unknown loop class).</summary>
    internal static OwnWallHelperInput? ExtractOwnWallHelperInput(byte[] data, int start, uint size, ushort classId,
        WallCompleteInputRead? shared = null)
    {
        var input = shared == null
            ? ExtractOwnWallCompleteInputs(data, start, size, classId, out _)
            : shared.Read(out _);
        if (input == null) return null;
        var helpers = input.LaterObjects.Where(o => o.ClassId == 4041).ToArray();
        if (helpers.Length == 0) return new(classId, false, false, []);
        if (helpers.Length != 1) return null;
        var complete = helpers[0].Fields.Where(f => f.Declaring == 570 && f.Name == "m_complete").ToArray();
        var loops = helpers[0].Fields.Where(f => f.Declaring == 569 && f.Name == "m_pCurveLoops").ToArray();
        if (complete is not [{ Bytes.Length: 1 } completeField] || loops is not [var loopsField]) return null;
        var byIndex = input.LaterObjects.ToDictionary(o => o.QueueIndex);
        var counts = new List<int>();
        var polygons = new List<List<double[]>?>();
        foreach (int index in loopsField.QueuedObjects)
        {
            if (!byIndex.TryGetValue(index, out var loop) || loop.ClassId != 938) return null;
            var curves = loop.Fields.Where(f => f.Declaring == 938 && f.Name == "m_curves").ToArray();
            if (curves is not [var curvesField] || curvesField.Bytes.Length < 4) return null;
            uint count = BitConverter.ToUInt32(curvesField.Bytes, 0);
            if (count == uint.MaxValue || count != curvesField.QueuedObjects.Count) return null;
            counts.Add((int)count);
            polygons.Add(ReadLinePolygon(curvesField.QueuedObjects.Select(curve => byIndex.GetValueOrDefault(curve)).ToList()));
        }
        return new(classId, true, completeField.Bytes[0] != 0, counts, CountOutlines(polygons));
    }

    /// <summary>The start points of the lines of a closed loop, in the order of the loop; null when they do not form one.
    /// shortcut: a loop with an arc has no polygon, and the outlines of its profile are then not counted; upgrade by keeping the
    /// fields of GArc in the complete wall input.</summary>
    private static List<double[]>? ReadLinePolygon(IReadOnlyList<WallCompleteInputObject?> curves)
    {
        var ends = new List<(double[] A, double[] B)>();
        foreach (var curve in curves)
        {
            if (curve is not { ClassId: 1736 } || Doubles(curve, 1737, "m_endParams", 2) is not { } parameters
                || Doubles(curve, 1736, "m_origin", 3) is not { } origin || Doubles(curve, 1736, "m_dirVec", 3) is not { } direction)
                return null;
            double[] At(double t) => [origin[0] + t * direction[0], origin[1] + t * direction[1], origin[2] + t * direction[2]];
            var (a, b) = (At(parameters[0]), At(parameters[1]));
            if (!a.Concat(b).All(double.IsFinite)) return null;
            ends.Add((a, b));
        }
        if (ends.Count < 3) return null;
        // A line can be stored against the direction of its loop.
        bool Touches(double[] point, (double[] A, double[] B) line) => Same(point, line.A) || Same(point, line.B);
        var polygon = new List<double[]>();
        var current = Touches(ends[0].B, ends[1]) ? ends[0].A : ends[0].B;
        foreach (var (a, b) in ends)
        {
            if (!Same(current, a) && !Same(current, b)) return null;
            polygon.Add(current);
            current = Same(current, a) ? b : a;
        }
        return Same(current, polygon[0]) ? polygon : null;

        static bool Same(double[] a, double[] b) => Enumerable.Range(0, 3).All(axis => Math.Abs(a[axis] - b[axis]) < 1e-6);

        static double[]? Doubles(WallCompleteInputObject source, int declaring, string name, int count) =>
            source.Fields.Where(f => f.Declaring == declaring && f.Name == name).ToArray() is [{ Bytes: var bytes }] && bytes.Length == 8 * count
                ? Enumerable.Range(0, count).Select(i => BitConverter.ToDouble(bytes, 8 * i)).ToArray() : null;
    }

    /// <summary>How many loops of a profile are outlines: those inside an even number of the other loops. Null when a loop has no
    /// polygon.</summary>
    internal static int? CountOutlines(IReadOnlyList<List<double[]>?> polygons)
    {
        if (polygons.Count == 0 || polygons.Any(polygon => polygon == null)) return null;
        if (polygons.Count == 1) return 1;
        // The loops lie in one plane: it is seen along the axis its normal is closest to.
        var normal = new double[3];
        var first = polygons[0]!;
        for (int i = 0; i < first.Count; i++)
        {
            var (a, b) = (first[i], first[(i + 1) % first.Count]);
            for (int axis = 0; axis < 3; axis++)
                normal[axis] += (a[(axis + 1) % 3] - b[(axis + 1) % 3]) * (a[(axis + 2) % 3] + b[(axis + 2) % 3]);
        }
        int along = Enumerable.Range(0, 3).MaxBy(axis => Math.Abs(normal[axis]));
        if (normal[along] == 0) return null;
        int u = (along + 1) % 3, v = (along + 2) % 3;
        // shortcut: the first vertex decides, which holds for loops that do not touch each other.
        return polygons.Count(loop => polygons.Count(other => other != loop && Inside(other!, loop![0])) % 2 == 0);

        bool Inside(List<double[]> polygon, double[] point)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var (a, b) = (polygon[i], polygon[j]);
                if (a[v] > point[v] != b[v] > point[v] && point[u] < (b[u] - a[u]) * (point[v] - a[v]) / (b[v] - a[v]) + a[u])
                    inside = !inside;
            }
            return inside;
        }
    }
}
