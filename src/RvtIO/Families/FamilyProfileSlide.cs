namespace RvtIO.Families;

/// <summary>The profile of a sweep may stand anywhere on an arc of its path, in a plane the arc does not run along an axis in. The
/// profile is carried round the path from where it stands, so the solid is the same wherever that is: a profile drawn at an angle
/// of the arc is the profile at an end of it, turned about the centre of the arc through the angle between the two. This turns
/// what is drawn of the profile (its sketch, the planes it is drawn from, the directions of what is measured among them) that
/// way, so that what builds the model reads a profile at an end: the one the sketch holds, where the arc is the whole path. What
/// is measured to the profile and to something outside it, and what is hosted on it, names a place that goes with the angle of
/// the arc, and is not read.</summary>
internal static class FamilyProfileSlide
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The records with the profile of each sweep that stands elsewhere on an arc of its path than at an end moved there;
    /// the same records when none is. <paramref name="unsupported"/> names what a profile that would be moved is measured by, or
    /// hosts, that cannot be moved with it.</summary>
    public static FamilyRecords Apply(FamilyRecords records, out string? unsupported)
    {
        unsupported = null;
        var current = records;
        foreach (var sweep in records.Sweeps ?? [])
        {
            if (Slide(current, sweep, out unsupported) is { } slid) current = slid;
            else if (unsupported != null) return records;
        }
        return current;
    }

    private static FamilyRecords? Slide(FamilyRecords records, FamilySweepRecord sweep, out string? unsupported)
    {
        unsupported = null;
        if (sweep.Path.ToList().FindIndex(run => run.LineId == sweep.ProfileLine) is not (>= 0 and var index)) return null;
        var curve = sweep.Path[index];
        var line = records.Lines.FirstOrDefault(candidate => candidate.Id == curve.LineId);
        if (line?.Arc is not { } arc || !(arc.Radius > Tolerance)) return null;
        // Where the sketch holds one end at its angle, that is where what builds the model reads the profile as standing: an arc
        // that is the whole path needs exactly one. A path with legs takes it at either end, else at the one it comes to first.
        var held = records.ArcEndAngles?.Where(held => held.SketchId == line.SketchId && held.ArcLineId == line.Id)
            .Select(held => held.End).Distinct().ToList() ?? [];
        double[] axis = Cross(arc.XAxis, arc.YAxis);
        if (!(Math.Abs(Length(axis) - 1) <= Tolerance)) return null;
        // A path that is one arc of a segmented sweep has no end held by a constraint (see FamilyModelBuilder.RadialTurn): the end
        // that lies on an axis through the centre is where the profile is read as standing.
        if (held.Count == 0 && sweep.Path.Count == 1 && sweep.MaxSegment > 0)
        {
            var onAxis = Enumerable.Range(0, 2).Where(candidate => OnAxis(arc, candidate == 0 ? arc.StartAngle : arc.EndAngle)).ToList();
            if (onAxis is not [var lone]) return null;
            held = [lone];
        }
        if (held.Count != 1 && sweep.Path.Count == 1) return null;
        int end = held is [var only] ? only : curve.Reversed ? 1 : 0;

        // The angle of the profile on the arc: where its origin is, which is on the circle of the arc, between its ends.
        var offset = Difference(sweep.ProfileOrigin, arc.Center);
        if (!(Math.Abs(Dot(offset, axis)) <= Tolerance)) return null;
        double x = Dot(offset, arc.XAxis), y = Dot(offset, arc.YAxis);
        if (!(Math.Abs(Math.Sqrt(x * x + y * y) - arc.Radius) <= Tolerance)) return null;
        double low = Math.Min(arc.StartAngle, arc.EndAngle), high = Math.Max(arc.StartAngle, arc.EndAngle), middle = (low + high) / 2;
        double at = Math.Atan2(y, x) + 2 * Math.PI * Math.Round((middle - Math.Atan2(y, x)) / (2 * Math.PI)), slack = Tolerance / arc.Radius;
        if (!(at >= low - slack && at <= high + slack)) return null;
        // Between legs a profile at either end already stands where it is read.
        if (sweep.Path.Count > 1 && (at <= low + slack || at >= high - slack)) return null;
        // A path cut into segments is cut from the ends of its arc. The solid of a profile at an end, and of one at the middle of the
        // arc where a duct elbow draws it, was shown to be the same; at any other place it is not known.
        if (sweep.MaxSegment > 0 && at > low + slack && at < high - slack && Math.Abs(at - middle) > slack) return null;
        double by = (end == 0 ? arc.StartAngle : arc.EndAngle) - at;
        if (Math.Abs(by) * arc.Radius <= Tolerance) return null;

        // The plane of the profile is square to the arc there: its normal is the direction the arc runs in.
        double[] run = [.. Enumerable.Range(0, 3).Select(i => -Math.Sin(at) * arc.XAxis[i] + Math.Cos(at) * arc.YAxis[i])];
        double size = Length(sweep.ProfileNormal);
        if (!(size > Tolerance) || double.IsInfinity(size)) return null; // no direction (Math.Sign would throw on a NaN)
        double way = Math.Sign(Dot(sweep.ProfileNormal, run));
        if (way == 0 || !Enumerable.Range(0, 3).All(i => Math.Abs(sweep.ProfileNormal[i] / size - way * run[i]) <= Tolerance))
            return null;

        // A profile that a loaded family draws has no sketch here (0, which lines of no sketch have too).
        bool OfProfile(FamilySketchLine candidate) => sweep.Loaded == null && candidate.SketchId == sweep.ProfileSketchId;
        var drawn = records.Lines.Where(OfProfile).Select(candidate => candidate.Id)
            .Concat(sweep.ProfilePlanes.Select(plane => plane.ElementId)).ToHashSet();
        // Measured to the profile and to something else, a place would go with the angle of the arc that no model follows.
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
        // What is hosted on a plane the profile is drawn from stays where it was drawn while the plane goes with the angle of the arc, so
        // it would stand elsewhere in every type but the saved one.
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
        double[] Point(double[] point) => Sum(arc.Center, Turn(Difference(point, arc.Center), axis, by));
        return records with
        {
            Lines = [.. records.Lines.Select(candidate => !OfProfile(candidate) ? candidate : candidate with
            {
                Start = Point(candidate.Start), End = Point(candidate.End),
                Arc = candidate.Arc is { } own ? own with { Center = Point(own.Center), XAxis = Direction(own.XAxis), YAxis = Direction(own.YAxis) } : null,
            })],
            Dimensions = [.. records.Dimensions.Select(dimension =>
                dimension.References.Any(reference => drawn.Contains(reference.ElementId)) ? dimension with { Axis = Direction(dimension.Axis) } : dimension)],
            Sweeps = [.. records.Sweeps!.Select(candidate => candidate.Id != sweep.Id ? candidate : candidate with
            {
                ProfileOrigin = Point(candidate.ProfileOrigin), ProfileNormal = Direction(candidate.ProfileNormal),
                ProfilePlanes = [.. candidate.ProfilePlanes.Select(plane => plane with { Origin = Point(plane.Origin), Normal = Direction(plane.Normal) })],
                Loaded = candidate.Loaded is { } family
                    ? family with { Origin = Point(family.Origin), PlaneX = Direction(family.PlaneX), PlaneY = Direction(family.PlaneY) } : null,
            })],
        };
    }

    /// <summary>Whether the direction from the centre of the arc at <paramref name="angle"/> runs along an axis of the family.</summary>
    private static bool OnAxis(FamilyArc arc, double angle) =>
        Enumerable.Range(0, 3).Any(i => Math.Abs(Math.Cos(angle) * arc.XAxis[i] + Math.Sin(angle) * arc.YAxis[i]) is var along && Math.Abs(along - 1) <= Tolerance);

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
