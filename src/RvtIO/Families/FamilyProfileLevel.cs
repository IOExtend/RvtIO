namespace RvtIO.Families;

/// <summary>The profile of a sweep stands on a leg of its path in the plane square to that leg, so on a leg along no axis of the plane
/// of the path it lies in a plane that is square to no axis. The profile is carried along the path from where it stands, and what
/// the model measures of it is its distance to the side of the leg and its place along the normal of the plane of the path, which
/// the turn of the leg about that normal changes in nothing. This turns what is drawn of the profile (its sketch, the planes it is
/// drawn from, the directions of what is measured among them) about the normal of the plane of the path, through the point the leg
/// starts at, to where the leg would be if it ran along the axis it runs most along: what builds the model then reads a profile
/// across an axis, as it reads every other. What is measured to the profile and to something outside it, and what is hosted on it,
/// names a place that goes with the slope of the leg, and is not read.</summary>
internal static class FamilyProfileLevel
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The records with the profile of each sweep that stands on a leg along no axis turned that way (and the sweep marked
    /// <see cref="FamilySweepRecord.Leveled"/>); the same records when none does. <paramref name="unsupported"/> names what such a
    /// profile is measured by, or hosts, that cannot be turned with it.</summary>
    public static FamilyRecords Apply(FamilyRecords records, out string? unsupported)
    {
        unsupported = null;
        var current = records;
        foreach (var sweep in records.Sweeps ?? [])
        {
            if (Level(current, sweep, out unsupported) is { } leveled) current = leveled;
            else if (unsupported != null) return records;
        }
        return current;
    }

    private static FamilyRecords? Level(FamilyRecords records, FamilySweepRecord sweep, out string? unsupported)
    {
        unsupported = null;
        if (sweep.Loaded != null || sweep.Leveled || sweep.Path.ToList().FindIndex(run => run.LineId == sweep.ProfileLine) is not (>= 0 and var index))
            return null;
        var curve = sweep.Path[index];
        var line = records.Lines.FirstOrDefault(candidate => candidate.Id == curve.LineId);
        if (line is not { IsStraight: true, Arc: null, Ellipse: null }) return null;
        // The path lies in a plane square to an axis, and the leg runs in it along neither of the other two.
        int normal = Array.FindIndex(sweep.PathNormal, component => Math.Abs(Math.Abs(component) - 1) <= Tolerance);
        if (normal < 0) return null;
        double[] run = curve.Reversed ? Difference(line.Start, line.End) : Difference(line.End, line.Start);
        double size = Length(run);
        if (!(size > Tolerance) || Math.Abs(run[normal]) > Tolerance) return null;
        run = [.. run.Select(component => component / size)];
        int u = (normal + 1) % 3, v = (normal + 2) % 3;
        if (Math.Abs(run[u]) <= Tolerance || Math.Abs(run[v]) <= Tolerance) return null;
        // The plane of the profile is square to the leg.
        double length = Length(sweep.ProfileNormal);
        if (!(length > Tolerance) || double.IsInfinity(length)) return null;
        double way = Math.Sign(Dot(sweep.ProfileNormal, run));
        if (way == 0 || !Enumerable.Range(0, 3).All(i => Math.Abs(sweep.ProfileNormal[i] / length - way * run[i]) <= Tolerance)) return null;

        // The axis the leg runs most along, and the turn about the normal of the path that puts the leg along it.
        // The ends are compared as they are, as the builder does: the unit run may have equal components where the ends differ.
        int along = Math.Abs(line.End[u] - line.Start[u]) >= Math.Abs(line.End[v] - line.Start[v]) ? u : v;
        double[] target = new double[3];
        target[along] = Math.Sign(run[along]);
        double[] axis = new double[3];
        axis[normal] = Math.Sign(sweep.PathNormal[normal]);
        double by = Math.Atan2(Dot(Cross(run, target), axis), Dot(run, target));
        double[] pivot = curve.Reversed ? line.End : line.Start;

        bool OfProfile(FamilySketchLine candidate) => candidate.SketchId == sweep.ProfileSketchId;
        var drawn = records.Lines.Where(OfProfile).Select(candidate => candidate.Id)
            .Concat(sweep.ProfilePlanes.Select(plane => plane.ElementId)).ToHashSet();
        // Measured to the profile and to something else, a place would go with the slope of the leg that no model follows.
        bool Mixed(IEnumerable<FamilyReference> references) =>
            references.Any(reference => drawn.Contains(reference.ElementId)) && !references.All(reference => drawn.Contains(reference.ElementId));
        var mixed = records.Dimensions.Where(dimension => Mixed(dimension.References)).Select(dimension => dimension.Id)
            .Concat((records.AngularDimensions ?? []).Where(angle => Mixed(angle.References)).Select(angle => angle.Id))
            .Concat(records.ArcAlignments.Where(alignment => Mixed([alignment.First, alignment.Second])).Select(alignment => alignment.Id)).ToList();
        if (mixed.Count > 0)
        {
            unsupported = $"profile of {sweep.Id} measured by {mixed.Min()}";
            return null;
        }
        // What is hosted on a plane the profile is drawn from stays where it was drawn while the plane goes with the slope.
        bool Drawn(FamilyReference? host) => host is { } reference && drawn.Contains(reference.ElementId);
        var hosting = records.Extrusions.Where(form => Drawn(form.PlaneHost)).Select(form => form.Id)
            .Concat((records.Revolutions ?? []).Where(form => Drawn(form.PlaneHost)).Select(form => form.Id))
            .Concat((records.Instances ?? []).Where(instance => Drawn(instance.Host)).Select(instance => instance.Id)).ToList();
        if (hosting.Count > 0)
        {
            unsupported = $"profile of {sweep.Id} hosts {hosting.Min()}";
            return null;
        }

        double[] Direction(double[] vector) => Turn(vector, axis, by);
        double[] Point(double[] point) => Sum(pivot, Turn(Difference(point, pivot), axis, by));
        return records with
        {
            Lines = [.. records.Lines.Select(candidate => !OfProfile(candidate) ? candidate : candidate with
            {
                Start = Point(candidate.Start), End = Point(candidate.End),
                Arc = candidate.Arc is { } own ? own with { Center = Point(own.Center), XAxis = Direction(own.XAxis), YAxis = Direction(own.YAxis) } : null,
                Ellipse = candidate.Ellipse is { } oval
                    ? oval with { Center = Point(oval.Center), XAxis = Direction(oval.XAxis), YAxis = Direction(oval.YAxis) } : null,
            })],
            Dimensions = [.. records.Dimensions.Select(dimension =>
                dimension.References.Any(reference => drawn.Contains(reference.ElementId)) ? dimension with { Axis = Direction(dimension.Axis) } : dimension)],
            Sweeps = [.. records.Sweeps!.Select(candidate => candidate.Id != sweep.Id ? candidate : candidate with
            {
                ProfileOrigin = Point(candidate.ProfileOrigin), ProfileNormal = Direction(candidate.ProfileNormal), Leveled = true,
                ProfilePlanes = [.. candidate.ProfilePlanes.Select(plane => plane with { Origin = Point(plane.Origin), Normal = Direction(plane.Normal) })],
            })],
        };
    }

    /// <summary>The vector turned about the unit <paramref name="axis"/> through <paramref name="angle"/>, right-handed (Rodrigues).</summary>
    private static double[] Turn(double[] vector, double[] axis, double angle)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle), along = Dot(vector, axis);
        double[] across = Cross(axis, vector);
        return [.. Enumerable.Range(0, 3).Select(i => vector[i] * cos + across[i] * sin + axis[i] * along * (1 - cos))];
    }

    private static double[] Cross(double[] a, double[] b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double Length(double[] a) => Math.Sqrt(Dot(a, a));

    private static double[] Difference(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];

    private static double[] Sum(double[] a, double[] b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
}
