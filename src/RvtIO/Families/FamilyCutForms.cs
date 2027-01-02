using RvtIO.Geometry;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>A curved side of a form in the frame of the host, expressed in the frame of the form: a point of it lies on the
/// curve of the side, and within the extent of the form along its axis.</summary>
internal abstract record CurvedSide(double[][] Basis, double[] Origin)
{
    protected double[] Local(double[] point)
    {
        var local = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double sum = 0;
            for (int axis = 0; axis < 3; axis++) sum += (point[axis] - Origin[axis]) * Basis[c][axis];
            local[c] = sum;
        }
        return local;
    }

    public abstract bool Holds(double[] point, double tolerance);
}

/// <summary>The faces of one void of a cutter, placed in the frame of the host: its faces looking out of it, for each whether
/// it is flat (a cap, or a side along a straight edge of the profile) and not a facet of a curved side, and the curves of the
/// curved sides of the form that it comes from.</summary>
internal sealed record CutterVoid(IReadOnlyList<GeoFace> Faces, IReadOnlyList<bool> Flat, IReadOnlyList<CurvedSide> Curved);

/// <summary>A form of the family that the file stores cut by instances of loaded families (<see cref="FamilyModel.CutForms"/>):
/// it is computed whole, and cut by the voids of those instances placed for the type. The cut of the saved type must be the one
/// the file stores before any other type is computed.</summary>
internal static class FamilyCutForms
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The furthest a corner of a placed void may be from the origin, in feet: a resource bound, the same in the page
    /// (<c>MAX_VOID_EXTENT</c>). A type that gives a void more extent than any model has is refused, as the join of the page does
    /// not end in a time a page can wait for with a void of that size.</summary>
    internal const double MaxVoidExtent = 1e6;

    /// <summary>Gives each face a form builds, at the stored positions, the style of the stored faces of the cut form: the faces
    /// of a cut are not those the file stores for it, so there is no face for each of them to take a style from. The file stores all
    /// the faces of such a form in one style, which the faces of the form have, or the form is refused. The material the model gives
    /// each face at the saved type (<paramref name="saved"/>) must be that style's, as it must be for a form that is not cut
    /// (<paramref name="styled"/> gives the material a graphics style gives a face).</summary>
    internal static RvtFamilyRefusal? Styles(FamilyModel model, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored,
        Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace> matched, IReadOnlyDictionary<long, double> saved,
        Func<GeoFace, int> styled)
    {
        var material = ElementMeshes.MaterialIn(saved);
        foreach (int form in model.CutForms.Keys.Order())
        {
            var extrusion = model.Extrusions.FirstOrDefault(item => item.ElementId == form);
            var sweep = model.Sweeps.FirstOrDefault(item => item.ElementId == form);
            if (extrusion == null && sweep == null) return new("unsupported-construct", $"cut form {form}");
            if (!stored.TryGetValue(form, out var held) || held.Count == 0) return new("saved-state-mismatch", $"element {form}");
            var first = held[0];
            var mismatch = new RvtFamilyRefusal("saved-state-mismatch", $"materials of the cut faces of element {form}");
            if (held.Any(face => face.RenderStyleId != first.RenderStyleId || face.GeometryStyle != first.GeometryStyle
                    || face.NestedRenderStyleId != first.NestedRenderStyleId))
                return mismatch;
            int stores = Math.Max(first.RenderStyleId ?? 0, 0);
            if (sweep != null)
            {
                // As the faces of a sweep that is not cut: the material its parameter gives, where that holds none the one the graphics
                // style of the stored face gives.
                if (sweep.MaterialParameterId is long chosenBy)
                {
                    if (!saved.TryGetValue(chosenBy, out double chosen)) return mismatch;
                    int finish = (int)chosen > 0 || held.All(face => Math.Max(face.RenderStyleId ?? 0, 0) == 0) ? (int)chosen : styled(first);
                    if (stores != Math.Max(finish, 0)) return mismatch;
                }
                matched.TryAdd((form, FamilySweepBuilder.SideKey), first);
                continue;
            }
            var keys = new List<FamilyFaceKey>();
            var built = FamilyExtrusionBuilder.Faces(extrusion!, model.Variables.Select(variable => variable.Stored).ToArray(), key =>
            {
                keys.Add(key);
                return material(extrusion!, key);
            });
            // As a face of a form that is not cut: the same material, or none where the style of the stored face gives that one.
            if (built.Any(face => Math.Max(face.RenderStyleId ?? 0, 0) != stores
                    && !(face.RenderStyleId is null or <= 0 && styled(first) == stores)))
                return mismatch;
            foreach (var key in keys) matched.TryAdd((form, key), first);
        }
        return null;
    }

    /// <summary>The voids that cut <paramref name="form"/> in a type, placed, or why they are not known: the voids of each cutter the
    /// type shows. A member of an array beyond the count the type gives it cuts nothing. A type may give an array of cutters more
    /// members than the file stores; the ones beyond the stored members stand along the line of the first two. The file does not
    /// say so: it is what Revit's output shows for this kind of file (volumes of the cut forms against Revit's), and a family of
    /// another kind may continue its array another way.</summary>
    internal static (List<CutterVoid>? Voids, RvtFamilyRefusal? Refusal) VoidsOf(FamilyPreparation prepared, FamilyRecords records,
        int form, IReadOnlyDictionary<long, double> values, IReadOnlyList<double> positions, int facetsPerTurn)
    {
        var model = prepared.Model!;
        (List<CutterVoid>?, RvtFamilyRefusal?) No(string detail) => (null, new("unsupported-construct", detail));
        if (!model.CutForms.TryGetValue(form, out var ids)) return No($"cut form {form}");
        var cutters = new List<(FamilyPlacement Placement, NestedPlacementState State)>();
        foreach (int id in ids)
        {
            if (model.Placements.FirstOrDefault(placement => placement.ElementId == id) is not { } placement
                || prepared.Nested?.GetValueOrDefault(id) is not { Shape.IsCutter: true } state)
                return No($"cutter {id} of element {form}");
            cutters.Add((placement, state));
        }

        var voids = new List<CutterVoid>();
        // A member is solved once: the members an array goes on with are computed from the first two.
        var solved = new Dictionary<int, NestedSolution>();
        (NestedSolution? Solution, RvtFamilyRefusal? Refusal) Solve(FamilyPlacement placement, NestedPlacementState state)
        {
            if (solved.TryGetValue(placement.ElementId, out var done)) return (done, null);
            var (solution, refusal) = FamilyNested.Solve(state.Shape, placement, records, values, positions,
                FamilyTypeProgram.AskedOf(state.Shape));
            if (solution == null) return (null, refusal);
            // The voids are not shown forms of the loaded family, so the check of the profiles that Solve makes does not see them.
            var degenerate = FamilyContourChecks.Check(solution.Shown with { Extrusions = state.Shape.Voids, Revolutions = [], Sweeps = [] },
                solution.Positions, solution.Values);
            if (degenerate != null) return (null, degenerate);
            solved[placement.ElementId] = solution;
            return (solution, null);
        }
        void Add(NestedSolution solution, FamilyPlacement placement, IReadOnlyList<FamilyExtrusion> forms) =>
            voids.AddRange(forms.Select(own => Place(own, solution, placement, facetsPerTurn)));

        foreach (var (placement, state) in cutters)
        {
            if (!ElementMeshes.IsShown(placement, values)) continue;
            var (solution, refusal) = Solve(placement, state);
            if (solution == null) return (null, refusal);
            Add(solution, placement, state.Shape.Voids);
        }
        foreach (var array in cutters.Select(cutter => cutter.Placement.Array).OfType<FamilyArrayPlace>().DistinctBy(array => array.ArrayId))
        {
            // Checked before any member is placed: a count is a resource a type gives.
            if (array.Count(values) is not int count || count <= array.Stored) continue;
            if (!array.Cutter || array.LastHeld || array.Stored < 2 || count > FamilyArrayPlace.MaxExtendedMembers) return No($"count of array {array.ArrayId}");
            var members = cutters.Where(cutter => cutter.Placement.Array?.ArrayId == array.ArrayId)
                .OrderBy(cutter => cutter.Placement.Array!.Index).ToList();
            if (members.Count != array.Stored || !members.Select(member => member.Placement.Array!.Index).SequenceEqual(Enumerable.Range(0, array.Stored)))
                return No($"members of array {array.ArrayId}");
            var solutions = new List<NestedSolution>();
            foreach (var (placement, state) in members)
            {
                var (solution, refusal) = Solve(placement, state);
                if (solution == null) return (null, refusal);
                solutions.Add(solution);
            }
            if (!Alike(members, solutions)) return No($"members of array {array.ArrayId} differ");
            // Every member beyond the stored ones is the second one, moved on by the step between the first two.
            var (first, second) = (solutions[0].Origin, solutions[1].Origin);
            for (int index = array.Stored; index < count; index++)
                Add(solutions[1] with { Origin = [.. first.Select((origin, axis) => origin + index * (second[axis] - origin))] },
                    members[1].Placement, members[1].State.Shape.Voids);
        }
        // Checked before the voids are joined: a size the join cannot be waited for is a resource a type gives, as a count is.
        if (!voids.All(placed => placed.Faces.All(face => face.OuterVertices!.All(corner => corner.All(
                coordinate => Math.Abs(coordinate) <= MaxVoidExtent)))))
            return No($"size of the voids that cut element {form}");
        return (voids, null);
    }

    // Whether the members of an array stand alike, so that one continues the others: the same loaded family, the same stand, and
    // the same numbers given to the parameters its shape depends on (those a page is given, FamilyTypeProgram.ReadBy).
    private static bool Alike(List<(FamilyPlacement Placement, NestedPlacementState State)> members, List<NestedSolution> solved)
    {
        var read = FamilyTypeProgram.ReadBy(members[0].State.Shape.Model).ToList();
        return members.Zip(solved).All(item => item.First.State.Shape == members[0].State.Shape
            && item.First.Placement.Basis.Zip(members[0].Placement.Basis).All(pair => pair.First.SequenceEqual(pair.Second))
            && read.All(parameter => item.Second.Values.TryGetValue(parameter, out double one) == solved[0].Values.TryGetValue(parameter, out double other)
                && one == other));
    }

    private static CutterVoid Place(FamilyExtrusion form, NestedSolution solution, FamilyPlacement placement, int facetsPerTurn)
    {
        var keys = new List<FamilyFaceKey>();
        var faces = FamilyExtrusionBuilder.Faces(form, solution.Positions, key =>
        {
            keys.Add(key);
            return 0;
        }, facetsPerTurn, allOut: true);
        return new([.. faces.Select(face => FamilyNested.Place(placement.Basis, solution.Origin, face.Normal, face.OuterVertices!, face.InnerVertices))],
            [.. keys.Select(key => IsFlat(form, key))], CurvedSides(form, solution.Positions, placement.Basis, solution.Origin));
    }

    // A cap, or a side along a straight edge of the profile, at both ends of a blend.
    private static bool IsFlat(FamilyExtrusion form, FamilyFaceKey key) =>
        key.Kind != FamilyFaceKind.Side
        || form.Arcs?.ElementAtOrDefault(key.Loop)?.ElementAtOrDefault(key.Segment) == null
            && form.Blend?.Arcs?.ElementAtOrDefault(key.Segment) == null;

    // The curves of the sides of the form that are not flat: the arcs of its profile, with the straight segments of a blend
    // that meet them. A plain extrusion has the same profile at both ends; a blend joins the one at its start to the one at
    // its end, so each curve holds at its own end only.
    private static List<CurvedSide> CurvedSides(FamilyExtrusion form, IReadOnlyList<double> positions, double[][] basis,
        double[] origin)
    {
        var sides = new List<CurvedSide>();
        double start = positions[form.Start], end = positions[form.End];
        int u = (form.Axis + 1) % 3, v = (form.Axis + 2) % 3;
        static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;
        void AddArc(IReadOnlyList<FamilyVertex> loop, FamilyArcSegment arc, int segment, double from, double to)
        {
            double centreU = positions[arc.CenterU], centreV = positions[arc.CenterV];
            double radiusU = positions[arc.Radius], radiusV = arc.RadiusV is int across ? positions[across] : radiusU;
            double startAngle, span;
            if (arc.Quarters == 0)
            {
                double fromU = positions[Component(loop[segment], u)], fromV = positions[Component(loop[segment], v)];
                var next = loop[(segment + 1) % loop.Count];
                double toU = positions[Component(next, u)], toV = positions[Component(next, v)];
                startAngle = Math.Atan2((fromV - centreV) / radiusV, (fromU - centreU) / radiusU);
                double endAngle = Math.Atan2((toV - centreV) / radiusV, (toU - centreU) / radiusU);
                span = arc.Way * (endAngle - startAngle);
                span -= 2 * Math.PI * Math.Floor(span / (2 * Math.PI));
            }
            else
            {
                startAngle = Math.PI / 2 * arc.StartQuarter;
                span = Math.PI / 2 * arc.Quarters;
            }
            sides.Add(new ArcSide(basis, origin, form.Axis, from, to, centreU, centreV, radiusU, radiusV, startAngle, span, arc.Way));
        }
        void AddLine(IReadOnlyList<FamilyVertex> loop, int segment, double depth)
        {
            double[] Corner(int index)
            {
                var corner = new double[3];
                corner[form.Axis] = depth;
                corner[u] = positions[Component(loop[index], u)];
                corner[v] = positions[Component(loop[index], v)];
                return corner;
            }
            sides.Add(new LineSide(basis, origin, Corner(segment), Corner((segment + 1) % loop.Count)));
        }
        if (form.Blend == null)
        {
            for (int index = 0; index < form.Loops.Count; index++)
            {
                var loop = form.Loops[index];
                var arcs = form.Arcs?.ElementAtOrDefault(index);
                for (int segment = 0; segment < loop.Count; segment++)
                    if (arcs?.ElementAtOrDefault(segment) is { } arc) AddArc(loop, arc, segment, start, end);
            }
            return sides;
        }
        // A blend has one loop at each end.
        var loopAtStart = form.Loops[0];
        var arcsAtStart = form.Arcs?.ElementAtOrDefault(0);
        for (int segment = 0; segment < loopAtStart.Count; segment++)
        {
            var first = arcsAtStart?.ElementAtOrDefault(segment);
            var second = form.Blend.Arcs?.ElementAtOrDefault(segment);
            if (first == null && second == null) continue;
            if (first is { } startArc) AddArc(loopAtStart, startArc, segment, start, start);
            else AddLine(loopAtStart, segment, start);
            if (second is { } endArc) AddArc(form.Blend.Loop, endArc, segment, end, end);
            else AddLine(form.Blend.Loop, segment, end);
        }
        return sides;
    }

    private sealed record ArcSide(double[][] Basis, double[] Origin, int Axis, double From, double To, double CentreU,
        double CentreV, double RadiusU, double RadiusV, double StartAngle, double Span, int Way) : CurvedSide(Basis, Origin)
    {
        public override bool Holds(double[] point, double tolerance)
        {
            var local = Local(point);
            double along = local[Axis];
            if (along < Math.Min(From, To) - tolerance || along > Math.Max(From, To) + tolerance) return false;
            double u = local[(Axis + 1) % 3], v = local[(Axis + 2) % 3];
            double du = (u - CentreU) / RadiusU, dv = (v - CentreV) / RadiusV;
            if (!(double.IsFinite(du) && double.IsFinite(dv))) return false;
            double angle = Math.Atan2(dv, du);
            double x = CentreU + RadiusU * Math.Cos(angle), y = CentreV + RadiusV * Math.Sin(angle);
            double dx = u - x, dy = v - y;
            if (dx * dx + dy * dy > tolerance * tolerance) return false;
            double delta = Way * (angle - StartAngle);
            delta -= 2 * Math.PI * Math.Floor(delta / (2 * Math.PI));
            double angular = tolerance / Math.Max(Math.Max(RadiusU, RadiusV), tolerance);
            return delta <= Span + angular || delta >= 2 * Math.PI - angular;
        }
    }

    private sealed record LineSide(double[][] Basis, double[] Origin, double[] From, double[] To) : CurvedSide(Basis, Origin)
    {
        public override bool Holds(double[] point, double tolerance)
        {
            var local = Local(point);
            double[] side = [To[0] - From[0], To[1] - From[1], To[2] - From[2]];
            double length = Dot(side, side);
            double along = length > 0 ? Math.Clamp(Dot([local[0] - From[0], local[1] - From[1], local[2] - From[2]], side) / length, 0, 1) : 0;
            double[] off = [local[0] - From[0] - along * side[0], local[1] - From[1] - along * side[1],
                local[2] - From[2] - along * side[2]];
            return Dot(off, off) <= tolerance * tolerance;
        }
    }

    /// <summary>Why the cut the voids of the saved type make of each cut form is not the stored one; null when it is. The saved
    /// type must show the cutters as the file stores the form; one that a parameter hides is no cutter that can be told from one
    /// that is not there. The cut is the stored one when its flat faces lie in the planes of the stored flat faces, each plane with
    /// as many faces as the file has in it, and the holes agree (<see cref="FamilySavedState.SameCut"/>): a void too many, and a
    /// strip lost or gained, change one of those. A void that cuts nothing changes none, so each void is taken away in turn and the
    /// cut must change (the last loop).</summary>
    internal static RvtFamilyRefusal? CheckSaved(FamilyPreparation prepared, FamilyRecords records,
        IReadOnlyDictionary<long, double> saved, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored)
    {
        var model = prepared.Model!;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        foreach (var (form, cutters) in model.CutForms.OrderBy(pair => pair.Key))
        {
            var mismatch = new RvtFamilyRefusal("saved-state-mismatch", $"element {form}");
            foreach (int cutter in cutters)
                if (model.Placements.FirstOrDefault(placement => placement.ElementId == cutter) is not { } placement
                    || !ElementMeshes.IsShown(placement, saved))
                    return new("unsupported-construct", $"cutter {cutter} of element {form}");
            if (!stored.TryGetValue(form, out var held)) return mismatch;
            var (voids, refusal) = VoidsOf(prepared, records, form, saved, positions, 0);
            if (voids == null) return refusal;
            List<GeoFace> own;
            List<bool> flatOwn;
            IEnumerable<CurvedSide> curves;
            Func<double[], bool>? onOwn = null;
            if (model.Extrusions.FirstOrDefault(extrusion => extrusion.ElementId == form) is { } plate)
            {
                var keys = new List<FamilyFaceKey>();
                own = FamilyExtrusionBuilder.Faces(plate, positions, key =>
                {
                    keys.Add(key);
                    return 0;
                }, 0, allOut: true);
                flatOwn = [.. keys.Select(key => IsFlat(plate, key))];
                curves = CurvedSides(plate, positions, IdentityBasis, ZeroOrigin);
            }
            else if (model.Sweeps.FirstOrDefault(sweep => sweep.ElementId == form) is { } swept)
            {
                (own, flatOwn) = FamilySweepBuilder.FlatFaces(swept with { CapsTurned = FamilyEnds.None }, positions, 0);
                curves = [];
                onOwn = point => FamilySweepBuilder.OnCurvedSide(swept, positions, point);
            }
            else return mismatch;
            if (FamilyCombine.Join([own], [.. voids.Select(cut => cut.Faces)], _ => 0) is not { } cut
                || !FamilySavedState.SameCut(cut, held)
                || !SamePlanes(cut, held, own.Zip(flatOwn).Concat(voids.SelectMany(placed => placed.Faces.Zip(placed.Flat))))
                || !SameCurved(held, curves.Concat(voids.SelectMany(placed => placed.Curved)), onOwn))
                return mismatch;
            // A void that cuts nothing leaves no face in the stored cut to be told by: nothing proves it is the size it is.
            for (int blind = 0; blind < voids.Count; blind++)
                if (FamilyCombine.Join([own], [.. voids.Where((_, index) => index != blind).Select(other => other.Faces)], _ => 0)
                        is not { } without || FamilySavedState.SameCut(without, cut))
                    return mismatch;
        }
        return null;
    }

    // Whether every corner of every curved face the file stores lies on a curved side of a form that was cut: a round hole
    // whose radius a type changes no longer lies on the arc of the void that cuts it. The file draws a curved face as chords, so
    // where the edge of a cut crosses one, the corner is on the chord and not on the arc: the corner is then taken to the nearest
    // place of the surface the file stores for the face, if it stores one, which has the radius and the axis the arc must have.
    private static bool SameCurved(IReadOnlyList<GeoFace> stored, IEnumerable<CurvedSide> sides, Func<double[], bool>? onOwn = null)
    {
        var curves = sides.ToList();
        bool Held(double[] point) => curves.Exists(side => side.Holds(point, Tolerance)) || onOwn?.Invoke(point) == true;
        foreach (var face in stored.Where(face => face.CurvedSurface || face.Surface != null))
            if (face.OuterVertices is not { } corners || corners.Exists(corner => !Held(corner)
                    && !(face.Surface is { } surface && surface.TryLocate(corner, out var nearest, out _, out _, out _) && Held(nearest))))
                return false;
        return true;
    }

    /// <summary>Whether the faces <paramref name="built"/> of a cut lie in the planes of the flat faces the file stores
    /// (<paramref name="stored"/>) as they do in the file: each plane holds as many built faces, facing each way, as stored ones,
    /// and no built face lies in a plane that holds none unless it is a facet of a curved side. <paramref name="sources"/> are the
    /// faces of the forms that were cut, each with whether it is flat: the facet of a curved side lies in no plane of a flat one.</summary>
    internal static bool SamePlanes(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored,
        IEnumerable<(GeoFace Face, bool Flat)> sources)
    {
        var planes = new List<(double[] N, double D, int[] Stored, int[] Built)>();
        int Find(double[] n, double d)
        {
            for (int i = 0; i < planes.Count; i++)
                if (Math.Abs(Dot(planes[i].N, n)) >= 1 - 1e-9 && Math.Abs(planes[i].D - Math.Sign(Dot(planes[i].N, n)) * d) <= Tolerance)
                    return i;
            return -1;
        }
        foreach (var face in stored.Where(face => !face.CurvedSurface && face.Surface == null))
        {
            if (PlaneOf(face) is not { } plane) continue;
            var (n, d) = plane;
            int at = Find(n, d);
            if (at < 0)
            {
                planes.Add((n, d, new int[2], new int[2]));
                at = planes.Count - 1;
            }
            planes[at].Stored[Dot(face.Normal, planes[at].N) >= 0 ? 0 : 1]++;
        }
        var flatPlanes = sources.Where(source => source.Flat && PlaneOf(source.Face) != null)
            .Select(source => PlaneOf(source.Face)!.Value).ToList();
        foreach (var face in built)
        {
            if (PlaneOf(face) is not { } plane) continue;
            var (n, d) = plane;
            int at = Find(n, d);
            if (at >= 0) planes[at].Built[Dot(face.Normal, planes[at].N) >= 0 ? 0 : 1]++;
            // A flat face where the file has none is one more void, or a void that cuts nothing there, than the file has.
            else if (flatPlanes.Exists(plane => Math.Abs(Dot(plane.N, n)) >= 1 - 1e-9
                         && Math.Abs(plane.D - Math.Sign(Dot(plane.N, n)) * d) <= Tolerance))
                return false;
        }
        return planes.All(plane => plane.Stored.SequenceEqual(plane.Built));
    }

    // The plane of a face by its unit normal and its distance from the origin along it; null for a face without area, or one whose
    // corners are not in a plane.
    private static (double[] N, double D)? PlaneOf(GeoFace face)
    {
        if (face.OuterVertices is not { Count: >= 3 } ring || ring.Any(point => point.Length != 3)) return null;
        double x = 0, y = 0, z = 0;
        for (int i = 1; i + 1 < ring.Count; i++)
        {
            double[] a = ring[i], b = ring[i + 1], o = ring[0];
            x += (a[1] - o[1]) * (b[2] - o[2]) - (a[2] - o[2]) * (b[1] - o[1]);
            y += (a[2] - o[2]) * (b[0] - o[0]) - (a[0] - o[0]) * (b[2] - o[2]);
            z += (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
        }
        double length = Math.Sqrt(x * x + y * y + z * z);
        if (!(length > Tolerance * Tolerance)) return null;
        double[] n = [x / length, y / length, z / length];
        double d = Dot(n, ring[0]);
        return ring.All(point => Math.Abs(Dot(n, point) - d) <= Tolerance) ? (n, d) : null;
    }

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static readonly double[][] IdentityBasis = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
    private static readonly double[] ZeroOrigin = [0, 0, 0];
}
