using RvtIO.Geometry;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The faces of one void of a cutter, placed in the frame of the host: its faces looking out of it, and for each whether
/// it is flat (a cap, or a side along a straight edge of the profile) and not a facet of a curved side.</summary>
internal sealed record CutterVoid(IReadOnlyList<GeoFace> Faces, IReadOnlyList<bool> Flat);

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
            if (model.Extrusions.FirstOrDefault(extrusion => extrusion.ElementId == form) is not { } extrusion)
                return new("unsupported-construct", $"cut form {form}");
            if (!stored.TryGetValue(form, out var held) || held.Count == 0) return new("saved-state-mismatch", $"element {form}");
            var first = held[0];
            var mismatch = new RvtFamilyRefusal("saved-state-mismatch", $"materials of the cut faces of element {form}");
            if (held.Any(face => face.RenderStyleId != first.RenderStyleId || face.GeometryStyle != first.GeometryStyle
                    || face.NestedRenderStyleId != first.NestedRenderStyleId))
                return mismatch;
            var keys = new List<FamilyFaceKey>();
            var built = FamilyExtrusionBuilder.Faces(extrusion, model.Variables.Select(variable => variable.Stored).ToArray(), key =>
            {
                keys.Add(key);
                return material(extrusion, key);
            });
            // As a face of a form that is not cut: the same material, or none where the style of the stored face gives that one.
            int stores = Math.Max(first.RenderStyleId ?? 0, 0);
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
            if (!array.Cutter || array.LastHeld || array.Stored < 2 || count > FamilyArrayPlace.MaxCutterMembers) return No($"count of array {array.ArrayId}");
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
            [.. keys.Select(key => IsFlat(form, key))]);
    }

    // A cap, or a side along a straight edge of the profile, at both ends of a blend.
    private static bool IsFlat(FamilyExtrusion form, FamilyFaceKey key) =>
        key.Kind != FamilyFaceKind.Side
        || form.Arcs?.ElementAtOrDefault(key.Loop)?.ElementAtOrDefault(key.Segment) == null
            && form.Blend?.Arcs?.ElementAtOrDefault(key.Segment) == null;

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
            if (model.Extrusions.FirstOrDefault(extrusion => extrusion.ElementId == form) is not { } plate
                || !stored.TryGetValue(form, out var held)) return mismatch;
            var (voids, refusal) = VoidsOf(prepared, records, form, saved, positions, 0);
            if (voids == null) return refusal;
            var keys = new List<FamilyFaceKey>();
            var own = FamilyExtrusionBuilder.Faces(plate, positions, key =>
            {
                keys.Add(key);
                return 0;
            }, 0, allOut: true);
            if (FamilyCombine.Join([own], [.. voids.Select(cut => cut.Faces)], _ => 0) is not { } cut
                || !FamilySavedState.SameCut(cut, held)
                || !SamePlanes(cut, held, own.Zip(keys, (face, key) => (face, IsFlat(plate, key)))
                    .Concat(voids.SelectMany(placed => placed.Faces.Zip(placed.Flat)))))
                return mismatch;
            // A void that cuts nothing leaves no face in the stored cut to be told by: nothing proves it is the size it is.
            for (int blind = 0; blind < voids.Count; blind++)
                if (FamilyCombine.Join([own], [.. voids.Where((_, index) => index != blind).Select(other => other.Faces)], _ => 0)
                        is not { } without || FamilySavedState.SameCut(without, cut))
                    return mismatch;
        }
        return null;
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
}
