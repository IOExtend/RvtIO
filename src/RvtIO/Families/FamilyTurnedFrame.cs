using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>
/// The forms of a leaning branch: reference lines of a sketch across Y that a locked, unlabelled angle to a plane across X or Z
/// holds at one angle in every type, the sweeps and swept blends that are drawn along them, and the sketches and planes those are
/// drawn from. The records of the branch are turned about Y by that angle into a frame (u, y, w) in which every one of its lines
/// runs along an axis, so that the model reads them as it reads any form, and the faces its forms make are turned back
/// (<see cref="Back(List{GeoFace}, double)"/>). A relation between the branch and a plane across X or Z of the rest is a <c>Cross</c> relation, and is
/// read by the model builder alone. Its twin in a page is <c>turned</c> in <c>family_types.js</c>.
/// </summary>
internal static class FamilyTurnedFrame
{
    private const double Tolerance = 1e-6;

    /// <summary>The records with the branch turned, or as they are (the same object) where no angle holds a line of a sketch at a
    /// slant, where no sweep or swept blend is drawn along such a line, or where a form that is not turned back is drawn from the
    /// lines that would be turned.</summary>
    internal static FamilyRecords Apply(FamilyRecords records)
    {
        if (Branch(records) is not var (angle, sketches)) return records;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double[] Point(double[] p) => p.Length != 3 ? p : [cos * p[0] + sin * p[2], p[1], -sin * p[0] + cos * p[2]];

        var lines = records.Lines.Where(line => sketches.Contains(line.SketchId)).Select(line => line.Id).ToHashSet();
        var forms = new HashSet<int>();
        var planes = new HashSet<int>();
        var turnedSweeps = new List<FamilySweepRecord>();
        foreach (var sweep in records.Sweeps ?? [])
            if (sketches.Contains(sweep.PathSketchId))
            {
                forms.Add(sweep.Id);
                planes.UnionWith(sweep.ProfilePlanes.Select(plane => plane.ElementId));
                // A profile that a family draws has no sketch here.
                if (sweep.Loaded == null) sketches.Add(sweep.ProfileSketchId);
            }
        foreach (var extrusion in records.Extrusions)
            if (extrusion.Blend?.Swept is { } swept && lines.Contains(swept.LineId))
            {
                forms.Add(extrusion.Id);
                planes.UnionWith(swept.Planes.Select(plane => plane.ElementId));
                sketches.Add(extrusion.SketchId);
                sketches.Add(extrusion.Blend.TopSketchId);
            }
        lines = [.. records.Lines.Where(line => sketches.Contains(line.SketchId)).Select(line => line.Id)];
        // Only the faces of the forms of the branch are turned back: any other form drawn from its lines would be built turned.
        if (forms.Count == 0 || AnotherFormUses(records, forms, sketches, lines)) return records;
        var turned = new HashSet<int>(lines.Concat(sketches).Concat(forms).Concat(planes));

        // A length or an alignment between the branch and the rest is read as it is, apart from the ones across Y, which turning
        // leaves as they are. The angles that hold the branch at its slant are what turned it.
        var (cross, rotated) = (new HashSet<int>(), new HashSet<int>());
        var dimensions = new List<FamilyDimensionRecord>();
        foreach (var dimension in records.Dimensions)
        {
            int inside = dimension.References.Count(reference => turned.Contains(reference.ElementId));
            // A dimension across Y reads as it is; the points a dimension keeps stay in the frame of the family, where the planes are.
            bool acrossY = FamilyModelBuilder.AxisOf(dimension.Axis) == 1;
            if (inside == 0) dimensions.Add(dimension);
            else if (inside == dimension.References.Count)
                dimensions.Add(dimension with { Axis = Point(dimension.Axis), RefPoints = dimension.RefPoints?.Select(Point).ToList() });
            else if (acrossY) dimensions.Add(dimension);
            else if (!dimension.IsAlignment && FamilyModelBuilder.AxisOf(dimension.Axis) == null
                && FamilyModelBuilder.AxisOf(Point(dimension.Axis)) is 0 or 2)
            {
                rotated.Add(dimension.Id);
                dimensions.Add(dimension with { Axis = Point(dimension.Axis) });
            }
            else
            {
                cross.Add(dimension.Id);
                dimensions.Add(dimension);
            }
        }
        var holding = (records.AngularDimensions ?? []).Where(held => IsHolding(records, held, turned)).Select(held => held.Id).ToHashSet();

        FamilyArc Arc(FamilyArc arc) => arc with { Center = Point(arc.Center), XAxis = Point(arc.XAxis), YAxis = Point(arc.YAxis) };
        FamilyEllipse Ellipse(FamilyEllipse ellipse) =>
            ellipse with { Center = Point(ellipse.Center), XAxis = Point(ellipse.XAxis), YAxis = Point(ellipse.YAxis) };
        FamilyPlaneRecord Plane(FamilyPlaneRecord plane) => plane with { Origin = Point(plane.Origin), Normal = Point(plane.Normal) };
        return records with
        {
            Dimensions = dimensions,
            Lines = [.. records.Lines.Select(line => !lines.Contains(line.Id) ? line : line with
            {
                Start = Point(line.Start), End = Point(line.End), Arc = line.Arc == null ? null : Arc(line.Arc),
                Ellipse = line.Ellipse == null ? null : Ellipse(line.Ellipse),
            })],
            SketchPlanes = records.SketchPlanes.ToDictionary(pair => pair.Key,
                pair => sketches.Contains(pair.Key) ? pair.Value with { Normal = Point(pair.Value.Normal) } : pair.Value),
            Extrusions = [.. records.Extrusions.Select(extrusion => !forms.Contains(extrusion.Id) ? extrusion : extrusion with
            {
                PlaneOrigin = Point(extrusion.PlaneOrigin), PlaneNormal = Point(extrusion.PlaneNormal),
                SketchNormal = extrusion.SketchNormal == null ? null : Point(extrusion.SketchNormal),
                Blend = extrusion.Blend! with { Swept = extrusion.Blend.Swept! with { Planes = [.. extrusion.Blend.Swept.Planes.Select(Plane)] } },
            })],
            Sweeps = records.Sweeps?.Select(sweep => !forms.Contains(sweep.Id) ? sweep : sweep with
            {
                PathOrigin = Point(sweep.PathOrigin), PathNormal = Point(sweep.PathNormal), ProfileOrigin = Point(sweep.ProfileOrigin),
                ProfileNormal = Point(sweep.ProfileNormal), ProfilePlanes = [.. sweep.ProfilePlanes.Select(Plane)],
                Loaded = sweep.Loaded == null ? null : sweep.Loaded with
                {
                    Origin = Point(sweep.Loaded.Origin), PlaneX = Point(sweep.Loaded.PlaneX), PlaneY = Point(sweep.Loaded.PlaneY),
                },
            }).ToList(),
            Turned = new(angle, turned, forms, cross, rotated, holding),
        };
    }

    /// <summary>Whether a form that is not one of <paramref name="forms"/> is drawn from one of the sketches or lines.</summary>
    private static bool AnotherFormUses(FamilyRecords records, HashSet<int> forms, HashSet<int> sketches, HashSet<int> lines)
    {
        bool Uses(IEnumerable<FamilyProfileCurve> curves) => curves.Any(curve => lines.Contains(curve.LineId));
        return records.Extrusions.Any(extrusion => !forms.Contains(extrusion.Id) && (sketches.Contains(extrusion.SketchId)
                || extrusion.Blend is { } blend && sketches.Contains(blend.TopSketchId) || Uses(extrusion.ProfileCurves.Values)))
            || (records.Revolutions ?? []).Any(revolution => sketches.Contains(revolution.SketchId)
                || lines.Contains(revolution.AxisLineId) || Uses(revolution.Loops.SelectMany(loop => loop)))
            || (records.Sweeps ?? []).Any(sweep => !forms.Contains(sweep.Id) && (sweep.Loaded == null && sketches.Contains(sweep.ProfileSketchId)
                || Uses(sweep.Path) || Uses(sweep.Loops.SelectMany(loop => loop))));
    }

    /// <summary>The angle the lines of the branch lean by from the X axis, in radians, and the sketches they are in: those of lines
    /// that a locked angle, unlabelled and computed from nothing, holds at the angle it says to a plane across X or Z, in a sketch
    /// across Y whose every line then runs at that angle or across it. Null for any other family.</summary>
    private static (double Angle, HashSet<int> Sketches)? Branch(FamilyRecords records)
    {
        var lines = records.Lines.ToDictionary(line => line.Id);
        var planes = records.Planes.ToDictionary(plane => plane.ElementId);
        double? angle = null;
        var sketches = new HashSet<int>();
        foreach (var held in records.AngularDimensions ?? [])
        {
            if (!(Holds(held, planes, lines, out var line, out double slant))) continue;
            // The first line gives the angle; every other must be at it.
            angle ??= slant;
            if (Math.Abs(Math.Abs(slant) - Math.Abs(angle.Value)) > Tolerance || Math.Sign(slant) != Math.Sign(angle.Value)) return null;
            sketches.Add(line.SketchId);
        }
        if (angle is not double lean) return null;
        // Every straight line of those sketches is at the angle or across it, and the sketch is across Y.
        foreach (int sketch in sketches)
        {
            if (!records.SketchPlanes.TryGetValue(sketch, out var plane) || FamilyModelBuilder.AxisOf(plane.Normal) != 1) return null;
            foreach (var line in records.Lines.Where(line => line.SketchId == sketch))
            {
                double length = Math.Sqrt(Math.Pow(line.End[0] - line.Start[0], 2) + Math.Pow(line.End[1] - line.Start[1], 2)
                    + Math.Pow(line.End[2] - line.Start[2], 2));
                if (!line.IsStraight || !(length > Tolerance)) return null;
                double along = (Math.Cos(lean) * (line.End[0] - line.Start[0]) + Math.Sin(lean) * (line.End[2] - line.Start[2])) / length;
                double across = (-Math.Sin(lean) * (line.End[0] - line.Start[0]) + Math.Cos(lean) * (line.End[2] - line.Start[2])) / length;
                if (Math.Abs(line.End[1] - line.Start[1]) > Tolerance || Math.Min(Math.Abs(along), Math.Abs(across)) > Tolerance) return null;
            }
        }
        return (lean, sketches);
    }

    /// <summary>Whether <paramref name="held"/> holds a straight line of a sketch across Y at <c>slant</c> from the X axis (the
    /// direction angle of the line, from X towards Z) to a plane across X or Z, in every type.</summary>
    private static bool Holds(FamilyAngularDimension held, Dictionary<int, FamilyPlaneRecord> planes, Dictionary<int, FamilySketchLine> lines,
        out FamilySketchLine line, out double slant)
    {
        (line, slant) = (null!, 0);
        if (held.ParameterId != -1 || held.Driven || held.SegmentFlags != FamilyRules.LockedSegmentFlag
            || !FamilyRules.IsKnownDimensionFlags(false, held.Flags) || held.References is not [var first, var second])
            return false;
        var (lineReference, planeReference) = lines.ContainsKey(first.ElementId) ? (first, second) : (second, first);
        if (lineReference is not { GeometryTag: 0, SubTag: -1 } || !lines.TryGetValue(lineReference.ElementId, out var found)
            || !found.IsStraight || !planes.TryGetValue(planeReference.ElementId, out var plane)
            || plane.Origin.Length != 3)
            return false;
        if (FamilyModelBuilder.AxisOf(plane.Normal) is not int across || across == 1 || planeReference is not { SubTag: -1 }) return false;
        double[] run = [.. Enumerable.Range(0, 3).Select(axis => found.End[axis] - found.Start[axis])];
        double length = Math.Sqrt(run.Sum(component => component * component));
        if (!(length > Tolerance) || Math.Abs(run[1]) > Tolerance) return false;
        // The angle to a plane across X or Z is that of the line to the plane, from 0 to a quarter turn.
        double drawn = Math.Asin(Math.Min(1, Math.Abs(run[across]) / length));
        if (!(Math.Abs(Math.Acos(Math.Min(1, Math.Abs(Math.Cos(held.Value)))) - drawn) <= Tolerance) || !(drawn > Tolerance)
            || !(Math.PI / 2 - drawn > Tolerance))
            return false;
        // The direction of the line from X towards Z, taken from the half turn the line is in (a line has no way).
        double direction = Math.Atan2(run[2], run[0]);
        if (direction > Math.PI / 2 + Tolerance) direction -= Math.PI;
        else if (direction < -Math.PI / 2 - Tolerance) direction += Math.PI;
        (line, slant) = (found, direction);
        return true;
    }

    /// <summary>Whether the angle is one of the angles that hold a line of the branch at its slant (it is dropped once the branch
    /// is turned: its line runs along an axis there).</summary>
    private static bool IsHolding(FamilyRecords records, FamilyAngularDimension held, HashSet<int> turned) =>
        held.References.Count(reference => turned.Contains(reference.ElementId)) == 1
        && Holds(held, records.Planes.ToDictionary(plane => plane.ElementId), records.Lines.ToDictionary(line => line.Id), out _, out _);

    /// <summary>A point turned back from the frame of the branch by <paramref name="angle"/> into that of the family.</summary>
    internal static double[] Back(double[] p, double angle)
    {
        if (angle == 0) return p;
        var (cos, sin) = FamilyContourChecks.CosSin(angle);
        return [cos * p[0] - sin * p[2], p[1], sin * p[0] + cos * p[2]];
    }

    /// <summary>The faces turned back from the frame of the branch by <paramref name="angle"/> into that of the family.</summary>
    internal static List<GeoFace> Back(List<GeoFace> faces, double angle)
    {
        if (angle == 0) return faces;
        double[] Point(double[] p) => Back(p, angle);
        return [.. faces.Select(face =>
        {
            var turned = face.Copy();
            turned.Origin = Point(face.Origin);
            turned.Normal = Point(face.Normal);
            turned.OuterVertices = face.OuterVertices?.Select(Point).ToList();
            turned.InnerVertices = face.InnerVertices?.Select(hole => hole.Select(Point).ToList()).ToList();
            return turned;
        })];
    }
}
