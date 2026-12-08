using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>Whether the relations and the builder reproduce what the file stores for the type it was saved at: every
/// relation holds at the stored positions, and the faces built there are one for one the stored ones.</summary>
internal static class FamilySavedState
{
    private const double Tolerance = 1e-6; // feet

    public static RvtFamilyRefusal? Check(FamilyModel model, IReadOnlyDictionary<long, double> values,
        Func<FamilyExtrusion, FamilyFaceKey, int> material, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored) =>
        Match(model, values, material, stored).Refusal;

    /// <summary>The model with the arcs of the paths of its sweeps cut as the stored faces cut them (see
    /// <see cref="FamilySweepBuilder.Cut(FamilyModel, IReadOnlyDictionary{int, IReadOnlyList{GeoFace}})"/>), and the stored face
    /// that each face it builds at the stored positions is (see <see cref="Match"/>); or why the stored state is not reproduced.</summary>
    internal static (FamilyModel? Model, Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal) Reproduce(
        FamilyModel model, IReadOnlyDictionary<long, double> values, Func<FamilyExtrusion, FamilyFaceKey, int> material,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored)
    {
        var (cut, refusal) = FamilySweepBuilder.Cut(model, stored);
        if (cut == null) return (null, null, refusal);
        var (faces, mismatch) = Match(cut, values, material, stored);
        return faces == null ? (null, null, mismatch) : (cut, faces, null);
    }

    /// <summary>The stored face that each face built at the stored positions is, by the element and the face of the model;
    /// or why the stored state is not reproduced. <paramref name="values"/> are those of the saved type, and
    /// <paramref name="material"/> gives the material of a face in it.</summary>
    internal static (Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal) Match(
        FamilyModel model, IReadOnlyDictionary<long, double> values, Func<FamilyExtrusion, FamilyFaceKey, int> material,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored)
    {
        static (Dictionary<(int, FamilyFaceKey), GeoFace>?, RvtFamilyRefusal?) Mismatch(string detail) =>
            (null, new("saved-state-mismatch", detail));

        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        foreach (var equation in model.Equations)
        {
            double target = equation.ParameterId is not long parameter ? equation.Constant
                : values.TryGetValue(parameter, out double value) ? equation.Sign * value : double.NaN;
            if (!(Math.Abs(equation.Terms.Sum(term => term.Coefficient * positions[term.Variable]) - target) <= Tolerance))
                return Mismatch($"relation of {equation.SourceElementId}");
        }
        if (FamilyContourChecks.Check(model, positions, values) is { } contour) return Mismatch($"profile of {contour.Detail}");

        var matched = new Dictionary<(int, FamilyFaceKey), GeoFace>();
        foreach (var extrusion in model.Extrusions)
        {
            if (!stored.TryGetValue(extrusion.ElementId, out var faces)) return Mismatch($"element {extrusion.ElementId}");
            // The builder asks for the material of each face as it makes it, in the order of the faces.
            var keys = new List<FamilyFaceKey>();
            var built = FamilyExtrusionBuilder.Faces(extrusion, positions, key =>
            {
                keys.Add(key);
                return material(extrusion, key);
            });
            var left = faces.ToList();
            foreach (var (face, key) in built.Zip(keys))
            {
                int found = left.FindIndex(candidate => Same(face, candidate));
                if (found < 0) return Mismatch($"element {extrusion.ElementId}");
                // The flat faces of one curved side share a key: each is compared for its material above, and the first gives
                // the style the faces computed for the key take.
                matched.TryAdd((extrusion.ElementId, key), left[found]);
                left.RemoveAt(found);
            }
            if (left.Count > 0) return Mismatch($"element {extrusion.ElementId}");
        }
        foreach (var revolution in model.Revolutions)
        {
            // A parameter that gives the material gives it to every face; its value in the saved type must be a value it has.
            int? finish = null;
            if (revolution.MaterialParameterId is long parameter)
            {
                if (!values.TryGetValue(parameter, out double chosen)) return Mismatch($"element {revolution.ElementId}");
                finish = (int)chosen;
            }
            if (!stored.TryGetValue(revolution.ElementId, out var faces)
                || FamilyRevolutionBuilder.Match(revolution, positions, faces, finish) is not { } surfaces)
                return Mismatch($"element {revolution.ElementId}");
            foreach (var (key, face) in surfaces) matched.Add((revolution.ElementId, key), face);
        }
        foreach (var sweep in model.Sweeps)
        {
            int? finish = null;
            if (sweep.MaterialParameterId is long parameter)
            {
                if (!values.TryGetValue(parameter, out double chosen)) return Mismatch($"element {sweep.ElementId}");
                finish = (int)chosen;
            }
            if (!stored.TryGetValue(sweep.ElementId, out var faces)
                || FamilySweepBuilder.Match(sweep, positions, faces, finish) is not { } style)
                return Mismatch($"element {sweep.ElementId}");
            matched.Add((sweep.ElementId, FamilySweepBuilder.SideKey), style);
        }
        // Nothing of a form no type draws is looked at but its shape: the styles of its faces are not compared, and the file
        // stores a void inside out.
        foreach (var extrusion in model.UnseenExtrusions)
        {
            List<GeoFace> Built() => FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0);
            if (!stored.TryGetValue(extrusion.ElementId, out var faces)
                || !OneForOne(Built(), faces) && !OneForOne(Built().ConvertAll(TurnedOver), faces))
                return Mismatch($"element {extrusion.ElementId}");
        }
        // The faces of a revolution are compared by their corners, whichever way they look.
        foreach (var revolution in model.UnseenRevolutions)
            if (!stored.TryGetValue(revolution.ElementId, out var faces)
                || FamilyRevolutionBuilder.Match(revolution, positions, faces, shapeOnly: true) == null)
                return Mismatch($"element {revolution.ElementId}");
        foreach (var sweep in model.UnseenSweeps)
            if (!stored.TryGetValue(sweep.ElementId, out var faces)
                || FamilySweepBuilder.Match(sweep, positions, faces, null, shapeOnly: true) == null
                && FamilySweepBuilder.Match(sweep, positions, faces, null, insideOut: true, shapeOnly: true) == null)
                return Mismatch($"element {sweep.ElementId}");
        // Revit stores the joined shape trimmed where its members overlap, and cuts a curved face of it again into facets of its
        // own: its faces are not those of the members. What is compared is the box of the shape, with the box of the members.
        foreach (var combination in model.Combinations)
            if (!stored.TryGetValue(combination.ElementId, out var joined)
                || !SameBox(joined, combination.Members.SelectMany(member => stored[member])))
                return Mismatch($"element {combination.ElementId}");
        return (matched, null);
    }

    /// <summary>The face, built for a comparison, as the other side of it: its normal turned and its loops run the other
    /// way.</summary>
    internal static GeoFace TurnedOver(GeoFace face)
    {
        face.Normal = [.. face.Normal.Select(value => -value)];
        face.OuterVertices?.Reverse();
        foreach (var hole in face.InnerVertices ?? []) hole.Reverse();
        return face;
    }

    private static bool OneForOne(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored)
    {
        var left = stored.ToList();
        foreach (var face in built)
        {
            int found = left.FindIndex(candidate => SameShape(face, candidate));
            if (found < 0) return false;
            left.RemoveAt(found);
        }
        return left.Count == 0;
    }

    /// <summary>Whether two sets of faces have the same box, within the tolerance; no box is the same as any.</summary>
    private static bool SameBox(IEnumerable<GeoFace> a, IEnumerable<GeoFace> b)
    {
        static double[]? Box(IEnumerable<GeoFace> faces)
        {
            double[]? box = null;
            foreach (var corner in faces.SelectMany(face => face.OuterVertices ?? []))
            {
                if (corner.Length != 3) return null;
                box ??= [.. corner, .. corner];
                for (int axis = 0; axis < 3; axis++)
                {
                    box[axis] = Math.Min(box[axis], corner[axis]);
                    box[3 + axis] = Math.Max(box[3 + axis], corner[axis]);
                }
            }
            return box;
        }

        var (first, second) = (Box(a), Box(b));
        return first != null && second != null && first.Zip(second).All(pair => Math.Abs(pair.First - pair.Second) <= Tolerance);
    }

    // No material is stored as nothing or as an id that is not one.
    private static bool Same(GeoFace built, GeoFace stored) =>
        Math.Max(built.RenderStyleId ?? 0, 0) == Math.Max(stored.RenderStyleId ?? 0, 0) && SameShape(built, stored);

    /// <summary>Whether two faces have the same normal and the same corners, with the same holes; their styles are not compared.</summary>
    internal static bool SameShape(GeoFace built, GeoFace stored)
    {
        if (!Close(built.Normal, stored.Normal) || !SameLoop(built.OuterVertices, stored.OuterVertices)) return false;
        var holes = stored.InnerVertices?.ToList() ?? [];
        foreach (var hole in built.InnerVertices ?? [])
        {
            int found = holes.FindIndex(candidate => SameLoop(hole, candidate));
            if (found < 0) return false;
            holes.RemoveAt(found);
        }
        return holes.Count == 0;
    }

    /// <summary>Whether two faces have the same corners in the same order, from any of them; neither their normals nor their styles
    /// are compared (the normal a curved face of the file holds is that of no one point of it).</summary>
    internal static bool SameCorners(GeoFace built, GeoFace stored) => SameLoop(built.OuterVertices, stored.OuterVertices);

    private static bool Close(double[] a, double[] b) =>
        a.Length == 3 && b.Length == 3 && Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - b[i]) <= Tolerance);

    /// <summary>The same corners in the same order, from any of them; points in the middle of a side do not count.</summary>
    private static bool SameLoop(List<double[]>? built, List<double[]>? stored)
    {
        if (built == null || stored == null || stored.Any(point => point.Length != 3)) return false;
        // The same points are the same loop, also for a sliver that has all of them on one line.
        if (InTurn(built, stored)) return true;
        var (a, b) = (Corners(built), Corners(stored));
        return InTurn(a, b);
    }

    private static bool InTurn(List<double[]> a, List<double[]> b) => a.Count == b.Count && a.Count >= 3 && Enumerable.Range(0, a.Count)
        .Any(shift => Enumerable.Range(0, a.Count).All(i => Close(a[i], b[(i + shift) % b.Count])));

    private static List<double[]> Corners(List<double[]> loop)
    {
        var corners = loop.ToList();
        for (int i = 0; i < corners.Count && corners.Count > 2;)
        {
            var (previous, point, next) = (corners[(i + corners.Count - 1) % corners.Count], corners[i],
                corners[(i + 1) % corners.Count]);
            if (OnSide(point, previous, next))
            {
                corners.RemoveAt(i);
                i = 0;
            }
            else i++;
        }
        return corners;
    }

    private static bool OnSide(double[] point, double[] start, double[] end)
    {
        double[] side = [end[0] - start[0], end[1] - start[1], end[2] - start[2]];
        double length = side[0] * side[0] + side[1] * side[1] + side[2] * side[2];
        double along = length > 0 ? Math.Clamp(Enumerable.Range(0, 3).Sum(i => (point[i] - start[i]) * side[i]) / length, 0, 1) : 0;
        return Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(point[i] - start[i] - along * side[i], 2))) <= Tolerance;
    }
}
