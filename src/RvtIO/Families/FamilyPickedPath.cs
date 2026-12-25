namespace RvtIO.Families;

/// <summary>The path of a sweep along a 3D path: the lines of a sketch its curves were picked from, in the order the path runs
/// (the file keeps a copy of them, and what the parameters of the family move are the lines). <c>SketchId</c> is the sketch they
/// are all lines of.</summary>
internal sealed record FamilyPickedPath(IReadOnlyList<FamilyProfileCurve> Curves, bool Closed, int SketchId)
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The path whose <paramref name="curves"/> (by tag, each from its start to its end, in the order the path runs) were
    /// picked from the lines <paramref name="picks"/> names by tag, or null with <paramref name="why"/>: a curve with no
    /// pick, a line that is no straight line of a sketch (no arc, for a curve whose tag is in <paramref name="arcs"/>), lines of
    /// more than one sketch, a line twice, a line that is not where its curve is, curves that do not meet, a closed path that does
    /// not close.</summary>
    internal static FamilyPickedPath? From(IReadOnlyList<(int Tag, double[] Start, double[] End)> curves, bool closed,
        IReadOnlyDictionary<int, int> picks, IReadOnlyDictionary<int, FamilySketchLine> lines, IReadOnlySet<int> arcs, out string? why)
    {
        why = null;
        if (curves.Count == 0)
        {
            why = "no curve";
            return null;
        }
        var path = new List<FamilyProfileCurve>();
        var used = new HashSet<int>();
        int? sketch = null;
        foreach (var (tag, start, end) in curves)
        {
            if (!picks.TryGetValue(tag, out int id))
            {
                why = $"curve {tag} picked from nothing";
                return null;
            }
            bool arc = arcs.Contains(tag);
            if (!lines.TryGetValue(id, out var line) || line.SketchId <= 0
                || (arc ? line.Arc == null : !line.IsStraight || line.Arc != null))
            {
                why = $"line {id} of curve {tag} is no {(arc ? "arc" : "straight line")} of a sketch";
                return null;
            }
            if (!used.Add(id))
            {
                why = $"line {id} picked twice";
                return null;
            }
            if (sketch is int first && first != line.SketchId)
            {
                why = $"line {id} is in sketch {line.SketchId}, not {first}";
                return null;
            }
            sketch = line.SketchId;
            bool forward = Meet(start, line.Start) && Meet(end, line.End), backward = Meet(start, line.End) && Meet(end, line.Start);
            if (!forward && !backward)
            {
                why = $"line {id} off its curve {tag}";
                return null;
            }
            path.Add(new(id, !forward));
        }
        for (int i = 1; i < curves.Count; i++)
            if (!Meet(curves[i - 1].End, curves[i].Start))
            {
                why = $"curves {curves[i - 1].Tag} and {curves[i].Tag} do not meet";
                return null;
            }
        if (closed && !Meet(curves[^1].End, curves[0].Start))
        {
            why = "path does not close";
            return null;
        }
        return new(path, closed, sketch!.Value);
    }

    /// <summary>The plane a path of drawn curves lies in, which no sketch gives it: the one plane across an axis that holds all the
    /// ends of its <paramref name="curves"/> (a point on it and its unit normal). Null with <paramref name="why"/> when no such plane
    /// or more than one holds them: a path that runs in one line leaves its plane open.</summary>
    internal static (double[] Origin, double[] Normal)? Plane(IReadOnlyList<(int Tag, double[] Start, double[] End)> curves, out string? why)
    {
        why = null;
        var points = curves.SelectMany(curve => new[] { curve.Start, curve.End }).ToList();
        var flat = Enumerable.Range(0, 3).Where(axis => points.All(point => Math.Abs(point[axis] - points[0][axis]) <= Tolerance)).ToList();
        if (flat.Count != 1)
        {
            why = flat.Count == 0 ? "the drawn curves lie in no plane across an axis" : "the drawn curves lie in more than one plane";
            return null;
        }
        return ([.. Enumerable.Range(0, 3).Select(axis => axis == flat[0] ? points[0][axis] : 0)],
            [.. Enumerable.Range(0, 3).Select(axis => axis == flat[0] ? 1.0 : 0)]);
    }

    /// <summary>The joins of consecutive <paramref name="path"/> curves (the last and the first, when it closes), which the path
    /// itself holds as one chain of curves that end where the next one starts.</summary>
    internal static List<FamilySketchJoint> Joins(IReadOnlyList<FamilyProfileCurve> path, bool closed) =>
    [
        .. Enumerable.Range(0, path.Count - (closed ? 0 : 1)).Select(i =>
        {
            var (before, after) = (path[i], path[(i + 1) % path.Count]);
            return new FamilySketchJoint(before.LineId, before.Reversed ? 0 : 1, after.LineId, after.Reversed ? 1 : 0);
        }),
    ];

    private static bool Meet(double[] a, double[] b) => Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - b[i]) <= Tolerance);
}
