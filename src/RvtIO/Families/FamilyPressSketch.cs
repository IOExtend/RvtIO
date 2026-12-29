namespace RvtIO.Families;

/// <summary>Which lines of the sketch of a reference line (<see cref="FamilyModelBuilder"/>: a leg is aligned to it) the sketch
/// places by itself: from planes that stand, by what the file holds of a line (a direction, a length) and of a point (two planes).
/// It tells nothing of where a line is, only that its own relations leave it nowhere else, so that a relation of another element
/// that names it can only move that element.</summary>
internal static class FamilyPressSketch
{
    private const double Tolerance = 1e-6;

    /// <param name="lines">The straight lines of the sketch.</param>
    /// <param name="sketchNormal">The normal of the plane of the sketch.</param>
    /// <param name="standing">The normal of a plane that stands where it is without the relations that are asked about, else null.</param>
    internal static HashSet<int> PlacedLines(IReadOnlyList<FamilySketchLine> lines, double[] sketchNormal, FamilyRecords records,
        IReadOnlyList<FamilyAngularDimension> angles, Func<int, double[]?> standing)
    {
        var ids = lines.Select(line => line.Id).ToHashSet();
        var byId = lines.ToDictionary(line => line.Id);
        // A point of the sketch is the end of one line or of several that a joint puts together.
        var root = new Dictionary<(int, int), (int, int)>();
        (int, int) Find((int, int) point)
        {
            while (root.TryGetValue(point, out var up) && up != point) point = up;
            return point;
        }
        foreach (var line in lines)
            foreach (int end in new[] { 0, 1 }) root[(line.Id, end)] = (line.Id, end);
        foreach (var joint in records.Joints.Where(j => ids.Contains(j.LineId) && ids.Contains(j.OtherLineId) && j.End is 0 or 1 && j.OtherEnd is 0 or 1))
            root[Find((joint.LineId, joint.End))] = Find((joint.OtherLineId, joint.OtherEnd));

        var onPlanes = new Dictionary<(int, int), List<double[]>>();
        var known = new HashSet<int>();
        var measured = new HashSet<int>();
        var placed = new HashSet<(int, int)>();
        void AtPlane(int line, int end, double[] normal)
        {
            var point = Find((line, end));
            if (!onPlanes.TryGetValue(point, out var list)) onPlanes[point] = list = [];
            list.Add(normal);
        }
        bool Held(long parameter, long flags) => parameter != -1 || flags == FamilyRules.LockedSegmentFlag;
        double[] Along(FamilySketchLine line) => [.. Enumerable.Range(0, 3).Select(axis => line.End[axis] - line.Start[axis])];
        bool Parallel(double[] first, double[] second)
        {
            double a = Math.Sqrt(first.Sum(c => c * c)), b = Math.Sqrt(second.Sum(c => c * c));
            return a > Tolerance && b > Tolerance && Math.Abs(first.Zip(second, (x, y) => x * y).Sum()) / (a * b) > 1 - Tolerance;
        }
        bool Across(double[] normal) => Math.Abs(normal.Zip(sketchNormal, (x, y) => x * y).Sum()) < 1 - Tolerance;

        foreach (var dimension in records.Dimensions.Where(d => !d.OnlyShows && d.DrivenSegments.Count == 0 && d.References.Count == 2
            && d.SegmentFlags.Count == 1 && d.ParameterIds.Count == 1 && d.SegmentValues.Count == 1 && d.References.Any(r => ids.Contains(r.ElementId))))
        {
            var (first, second) = (dimension.References[0], dimension.References[1]);
            if (dimension.IsAlignment)
            {
                // A locked alignment with no gap puts a line, or an end of it, on the plane.
                var (target, other) = ids.Contains(first.ElementId) ? (first, second) : (second, first);
                if (!ids.Contains(target.ElementId) || target.GeometryTag != 0 || standing(other.ElementId) is not { } normal
                    || other.GeometryTag != 0 || other.SubTag != -1 || dimension.SegmentFlags[0] != FamilyRules.LockedSegmentFlag
                    || Math.Abs(dimension.SegmentValues[0]) > Tolerance || !Across(normal)) continue;
                if (target.SubTag == -1)
                {
                    known.Add(target.ElementId);
                    AtPlane(target.ElementId, 0, normal);
                    AtPlane(target.ElementId, 1, normal);
                }
                else if (target.SubTag is 0 or 1) AtPlane(target.ElementId, target.SubTag, normal);
            }
            else if (first.ElementId == second.ElementId && ids.Contains(first.ElementId) && first.GeometryTag == 0 && second.GeometryTag == 0
                && first.SubTag + second.SubTag == 1 && first.SubTag is 0 or 1 && Held(dimension.ParameterIds[0], dimension.SegmentFlags[0])
                && Parallel(dimension.Axis, Along(byId[first.ElementId])))
                // The length of the line, as the dimension runs along it.
                measured.Add(first.ElementId);
        }
        foreach (var constraint in records.Constraints.Where(c => c.CurveId is int curve && ids.Contains(curve)))
        {
            if (constraint.ClassName == "VarSketchHorVerConstrObj") known.Add(constraint.CurveId!.Value);
            else if (constraint.ClassName == "VarSketchDistConstrObj" && constraint.Distance != null) measured.Add(constraint.CurveId!.Value);
        }
        var turns = angles.Where(a => !a.Driven && a.References.Count == 2 && Held(a.ParameterId, a.SegmentFlags)
            && a.References.All(r => r.GeometryTag == 0 && r.SubTag == -1) && a.References.Any(r => ids.Contains(r.ElementId))).ToList();

        for (bool changed = true; changed;)
        {
            changed = false;
            // A line has the direction a label or a lock turns from a line or a plane that has one.
            foreach (var turn in turns)
            {
                var (first, second) = (turn.References[0], turn.References[1]);
                foreach (var (line, from) in new[] { (first, second), (second, first) })
                    if (ids.Contains(line.ElementId) && !known.Contains(line.ElementId)
                        && (ids.Contains(from.ElementId) ? known.Contains(from.ElementId) : standing(from.ElementId) is { } normal && Across(normal)))
                        changed |= known.Add(line.ElementId);
            }
            // A point is where two planes of different traces in the sketch cross.
            foreach (var (point, normals) in onPlanes.ToList())
                if (!placed.Contains(point) && normals.Any(first => normals.Any(second =>
                    {
                        var cross = new[] { first[1] * second[2] - first[2] * second[1], first[2] * second[0] - first[0] * second[2], first[0] * second[1] - first[1] * second[0] };
                        double size = Math.Sqrt(cross.Sum(c => c * c));
                        return size > Tolerance && Math.Abs(cross.Zip(sketchNormal, (x, y) => x * y).Sum()) > Tolerance * size;
                    })))
                    changed |= placed.Add(point);
            // A line of a known direction and length is placed by one end.
            foreach (var line in lines.Where(line => known.Contains(line.Id) && measured.Contains(line.Id)))
            {
                var (start, end) = (Find((line.Id, 0)), Find((line.Id, 1)));
                if (placed.Contains(start)) changed |= placed.Add(end);
                else if (placed.Contains(end)) changed |= placed.Add(start);
            }
        }
        return [.. lines.Where(line => placed.Contains(Find((line.Id, 0))) && placed.Contains(Find((line.Id, 1)))).Select(line => line.Id)];
    }
}
