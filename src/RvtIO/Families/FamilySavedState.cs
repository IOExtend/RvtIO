using RvtIO.Geometry;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>Whether the relations and the builder reproduce what the file stores for the type it was saved at: every
/// relation holds at the stored positions, and the faces built there are one for one the stored ones.</summary>
internal static class FamilySavedState
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>How far a corner of the file may lie from a cut drawn at the fine facets (<see cref="Farthest"/>), in feet, about
    /// 0.09 mm: below the 0.1 mm at which a shape is held to differ from Revit's, and above what a correct cut leaves (0.06 mm
    /// measured, from the facets and the edges Revit rounds), where a chamfer the file does not cut leaves 0.8 mm.</summary>
    internal const double CornerSlack = 3e-4;

    public static RvtFamilyRefusal? Check(FamilyModel model, IReadOnlyDictionary<long, double> values,
        Func<FamilyExtrusion, FamilyFaceKey, int> material, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored) =>
        Match(model, values, material, stored).Refusal;

    /// <summary>The model with the arcs of the paths of its sweeps cut as the stored faces cut them (see
    /// <see cref="FamilySweepBuilder.Cut(FamilyModel, IReadOnlyDictionary{int, IReadOnlyList{GeoFace}})"/>), and the stored face
    /// that each face it builds at the stored positions is; or why the stored state is not reproduced.</summary>
    internal static (FamilyModel? Model, Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal) Reproduce(
        FamilyModel model, IReadOnlyDictionary<long, double> values, Func<FamilyExtrusion, FamilyFaceKey, int> material,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored, Func<GeoFace, int>? styled = null,
        List<(int ElementId, FamilyFaceKey Key, GeoFace Face)>? patches = null)
    {
        var (cut, refusal) = FamilySweepBuilder.Cut(model, stored);
        if (cut == null) return (null, null, refusal);
        var (faces, mismatch, read) = Match(cut, values, material, stored, styled, patches);
        return faces == null ? (null, null, mismatch) : (read, faces, null);
    }

    /// <summary>The stored face that each face built at the stored positions is, by the element and the face of the model, and
    /// the model; or why the stored state is not reproduced. <paramref name="values"/> are
    /// those of the saved type, and <paramref name="material"/> gives the material of a face in it. A face that a form gives no
    /// material (a parameter that holds none) is drawn with the material its graphics style gives (<paramref name="styled"/>),
    /// which is then what the stored face must have; without <paramref name="styled"/>, none. For nested forms,
    /// <paramref name="patches"/> collects every match before a shared key is reduced to one face.</summary>
    internal static (Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal, FamilyModel Model) Match(
        FamilyModel model, IReadOnlyDictionary<long, double> values, Func<FamilyExtrusion, FamilyFaceKey, int> material,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored, Func<GeoFace, int>? styled = null,
        List<(int ElementId, FamilyFaceKey Key, GeoFace Face)>? patches = null)
    {
        (Dictionary<(int, FamilyFaceKey), GeoFace>?, RvtFamilyRefusal?, FamilyModel) Mismatch(string detail) =>
            (null, new("saved-state-mismatch", detail), model);
        // The material a parameter gives the faces of a form; where it holds none, faces that store none keep the value, and
        // faces that store a material must hold the one their graphics style gives.
        int Chosen(int value, int element) => value > 0 || styled == null || !stored.TryGetValue(element, out var held) || held.Count == 0
            || held.All(face => Math.Max(face.RenderStyleId ?? 0, 0) == 0) ? value : styled(held[0]);

        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        foreach (var equation in model.Equations.Concat(model.Guides))
        {
            double target = equation.ParameterId is not long parameter ? equation.Constant
                : values.TryGetValue(parameter, out double value) ? equation.Sign * value : double.NaN;
            // A slope that a label gives is the tangent of the label the saved type has, not the one the file draws: a label that
            // gives no slope, or another one, is no stored state the relations reproduce.
            double? tangent = null;
            if (equation.SlopeParameterId is long slope)
            {
                if (!values.TryGetValue(slope, out double angle) || !FamilySolver.GivesSlope(angle, equation.SlopeObtuse))
                    return Mismatch($"relation of {equation.SourceElementId}");
                tangent = Math.Abs(Math.Tan(angle));
            }
            if (!(Math.Abs(equation.Terms.Select((term, t) => FamilySolver.Coefficient(term, t, tangent) * positions[term.Variable]).Sum()
                    - target) <= Tolerance))
                return Mismatch($"relation of {equation.SourceElementId}");
        }
        // The saved type gives a revolution the angles the file stores it at.
        foreach (var revolution in model.Revolutions.Concat(model.UnseenRevolutions))
            if (revolution.TurnedBy(values).Turned is not { } turned || !(Math.Abs(turned.StartAngle - revolution.StartAngle) <= Tolerance
                    && Math.Abs(turned.EndAngle - revolution.EndAngle) <= Tolerance))
                return Mismatch($"relation of {revolution.ElementId}");
        if (FamilyContourChecks.Check(model, positions, values) is { } contour) return Mismatch($"profile of {contour.Detail}");

        var matched = new Dictionary<(int, FamilyFaceKey), GeoFace>();
        // The voids of a combination are compared as the forms no type draws are, below.
        var cuts = model.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        // A form cut by instances is stored cut: it is compared with them once they are placed (FamilyCutForms).
        foreach (var extrusion in model.Extrusions.Where(form => !cuts.Contains(form.ElementId) && !model.CutForms.ContainsKey(form.ElementId)))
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
                int found = left.FindIndex(candidate => Same(face, candidate, styled));
                if (found < 0) return Mismatch($"element {extrusion.ElementId}");
                // A curved side keeps one style. A type can also clear a material set by the saved type.
                var side = (extrusion.ElementId, key);
                patches?.Add((extrusion.ElementId, key, left[found]));
                if (!matched.TryAdd(side, left[found]) && styled != null
                    && (face.RenderStyleId is null or <= 0 || extrusion.MaterialParameterId != null)
                    && styled(matched[side]) != styled(left[found]))
                    return Mismatch($"element {extrusion.ElementId}");
                left.RemoveAt(found);
            }
            if (left.Count > 0) return Mismatch($"element {extrusion.ElementId}");
        }
        foreach (var revolution in model.Revolutions.Where(form => !cuts.Contains(form.ElementId)))
        {
            if (!stored.TryGetValue(revolution.ElementId, out var faces)) return Mismatch($"element {revolution.ElementId}");
            int? finish = null;
            if (revolution.MaterialParameterId is long parameter)
            {
                if (!values.TryGetValue(parameter, out double chosen)) return Mismatch($"element {revolution.ElementId}");
                // Without an explicit material each surface falls back to its own style.
                if (chosen > 0) finish = (int)chosen;
                else if (faces.Any(face => face.RenderStyleId is > 0 && face.RenderStyleId != styled?.Invoke(face)))
                    return Mismatch($"element {revolution.ElementId}");
            }
            bool Collect(FamilyFaceKey key, GeoFace face, bool flat)
            {
                patches!.Add((revolution.ElementId, key, face));
                return true;
            }
            if (FamilyRevolutionBuilder.Match(revolution, positions, faces, finish, styled: styled,
                    patch: patches == null ? null : Collect) is not { } surfaces)
                return Mismatch($"element {revolution.ElementId}");
            foreach (var (key, face) in surfaces) matched.Add((revolution.ElementId, key), face);
        }
        foreach (var sweep in model.Sweeps.Where(form => !cuts.Contains(form.ElementId)))
        {
            int? finish = null;
            if (sweep.MaterialParameterId is long parameter)
            {
                if (!values.TryGetValue(parameter, out double chosen)) return Mismatch($"element {sweep.ElementId}");
                finish = Chosen((int)chosen, sweep.ElementId);
            }
            if (!stored.TryGetValue(sweep.ElementId, out var faces)
                || FamilySweepBuilder.Match(sweep, positions, faces, finish) is not { } style)
                return Mismatch($"element {sweep.ElementId}");
            matched.Add((sweep.ElementId, FamilySweepBuilder.SideKey), style);
            if (patches != null)
                foreach (var face in faces) patches.Add((sweep.ElementId, FamilySweepBuilder.SideKey, face));
        }
        // Nothing of a form no type draws, nor of a void, is looked at but its shape: the styles of its faces are not compared,
        // and the file stores a void inside out.
        foreach (var extrusion in model.UnseenExtrusions.Concat(model.Extrusions.Where(form => cuts.Contains(form.ElementId))))
        {
            List<GeoFace> Built() => FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0);
            if (!stored.TryGetValue(extrusion.ElementId, out var faces)
                || !OneForOne(Built(), faces) && !OneForOne(Built().ConvertAll(TurnedOver), faces))
                return Mismatch($"element {extrusion.ElementId}");
        }
        // The faces of a revolution are compared by their corners, whichever way they look.
        foreach (var revolution in model.UnseenRevolutions.Concat(model.Revolutions.Where(form => cuts.Contains(form.ElementId))))
            if (!stored.TryGetValue(revolution.ElementId, out var faces)
                || FamilyRevolutionBuilder.Match(revolution, positions, faces, shapeOnly: true) == null)
                return Mismatch($"element {revolution.ElementId}");
        foreach (var sweep in model.UnseenSweeps.Concat(model.Sweeps.Where(form => cuts.Contains(form.ElementId))))
            if (!stored.TryGetValue(sweep.ElementId, out var faces)
                || FamilySweepBuilder.Match(sweep, positions, faces, null, shapeOnly: true) == null
                && FamilySweepBuilder.Match(sweep, positions, faces, null, insideOut: true, shapeOnly: true) == null)
                return Mismatch($"element {sweep.ElementId}");
        // Revit stores the joined shape trimmed where its members overlap, and cuts a curved face of it again into facets of its
        // own: its faces are not those of the members. What is compared is the box of the shape, with the box of the members.
        // A disabled void must leave no unmatched boundary, even when another void still cuts.
        foreach (var combination in model.Combinations)
        {
            if (!stored.TryGetValue(combination.ElementId, out var joined)) return Mismatch($"element {combination.ElementId}");
            List<GeoFace> Member(int form) => FamilyCombine.Shape(model, form, positions, 0);
            // A void that the saved type does not let cut is no part of the shape.
            var cutting = combination.Voids.Where(form => !model.VoidCutParameters.TryGetValue(form, out long parameter)
                || values.TryGetValue(parameter, out double cuts) && cuts != 0).ToList();
            var solids = combination.Members.Except(combination.Voids).ToList();
            if (combination.Voids.Count == 0
                    ? !SameBox(joined, combination.Members.SelectMany(member => stored[member]))
                    : FamilyCombine.Join(solids.ConvertAll(Member), cutting.ConvertAll(Member), _ => 0,
                        combination.SparedIn(solids, cutting)) is not { } cut
                        || (cutting.Count != combination.Voids.Count ? !SameFacetCoverage(cut, joined) : !SameCut(cut, joined)))
                return Mismatch($"element {combination.ElementId}");
        }
        return (matched, null, model);
    }

    /// <summary>Whether the shape computed for a combination with voids is the one the file stores. Revit may cut the curved faces
    /// of it into facets of its own, so what is compared is the flat faces: the plane of each one the file stores is a plane of the
    /// shape, the two leave the same holes open in it, and they cover one area in it unless a curved face of the file comes to that
    /// plane; where the file stores no curved face, the two cover one area in all. With <paramref name="materialOf"/>,
    /// the two must also have the same materials: in each plane of a flat face of the file, and in all.</summary>
    internal static bool SameCut(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored, Func<GeoFace, int>? materialOf = null)
    {
        static double Covered(IEnumerable<GeoFace> faces) =>
            faces.Sum(face => Size(Across(face.OuterVertices!)) - (face.InnerVertices ?? []).Sum(hole => Size(Across(hole))));
        // How far an area may be off with each corner off by the tolerance.
        static double Slack(IEnumerable<GeoFace> faces) => Tolerance * faces.SelectMany(Rings)
            .Sum(ring => ring.Select((a, i) => Size([.. a.Zip(ring[(i + 1) % ring.Count], (p, q) => p - q)])).Sum());

        if (stored.Any(face => face.OuterVertices is not { Count: >= 3 } outline || outline.Exists(corner => corner.Length != 3)))
            return false;
        static bool Bent(GeoFace face) => face.CurvedSurface || face.Surface != null;
        var curved = stored.Where(Bent).ToList();
        var left = stored.Where(face => !Bent(face) && Size(Across(face.OuterVertices!)) > Tolerance * Tolerance).ToList();
        while (left.Count > 0)
        {
            var (across, origin) = (Across(left[0].OuterVertices!), left[0].OuterVertices![0]);
            double size = Size(across);
            bool Lies(double[] corner) =>
                Math.Abs((corner[0] - origin[0]) * across[0] + (corner[1] - origin[1]) * across[1]
                    + (corner[2] - origin[2]) * across[2]) <= Tolerance * size;
            bool InPlane(GeoFace face) => face.OuterVertices!.TrueForAll(Lies);
            var theirs = left.Where(InPlane).ToList();
            var ours = built.Where(InPlane).ToList();
            if (ours.Count == 0) return false;
            if (materialOf != null && !theirs.Select(materialOf).ToHashSet().SetEquals(ours.Select(materialOf))) return false;
            // The middle of a hole that its own faces leave open is open in the other too: a cut one of the two has and the other
            // has not shows here, however finely its walls are cut.
            int axis = Projection(across);
            bool Covers(List<GeoFace> faces, (double X, double Y) at) =>
                faces.Exists(face => GeTess.InsideEvenOdd(at, [.. Rings(face).Select(ring => Flat(ring, axis))]));
            bool OpenInBoth(List<GeoFace> holed, List<GeoFace> other) => holed.SelectMany(face => face.InnerVertices ?? []).All(hole =>
            {
                var loop = Flat(hole, axis);
                if (GeTess.SignedArea(loop) < 0) loop.Reverse();
                return FamilyCombine.Inner([loop]) is not { } at || Covers(holed, at) || !Covers(other, at);
            });
            if (!OpenInBoth(theirs, ours) || !OpenInBoth(ours, theirs)) return false;
            // A curved face that comes to the plane bounds faces in it, which then have the facets of whoever cut them.
            bool facets = curved.Exists(face => face.OuterVertices!.Count(Lies) >= 2);
            if (!facets && Math.Abs(Covered(ours) - Covered(theirs)) > Slack(theirs)) return false;
            // Each material covers the same extent of the plane: a material that is in both is not enough where it is not in the same
            // places, and no facets of a curved face blur that where none comes to the plane.
            if (materialOf != null && !facets && theirs.Select(materialOf).Concat(ours.Select(materialOf)).Distinct().Any(material =>
                    Math.Abs(Covered(ours.Where(face => materialOf(face) == material)) - Covered(theirs.Where(face => materialOf(face) == material)))
                        > Slack(theirs)))
                return false;
            left.RemoveAll(InPlane);
        }
        if (materialOf != null && !stored.Select(materialOf).ToHashSet().SetEquals(built.Select(materialOf))) return false;
        return curved.Count > 0 || Math.Abs(Covered(built) - Covered(stored)) <= Slack(stored);
    }

    // A differently faceted curve is not proof of the same boundary when a void is disabled. Require the same
    // planar coverage in both directions, but let coplanar facets be split or joined.
    private static bool SameFacetCoverage(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored)
    {
        if (built.Concat(stored).Any(face => face.OuterVertices == null || Rings(face).Any(ring =>
                ring.Count < 3 || ring.Any(point => point.Length != 3 || !point.All(double.IsFinite))))) return false;
        var faces = built.Select(face => (Face: face, Sign: 1)).Concat(stored.Select(face => (Face: face, Sign: -1)))
            .Select(face => (face.Face, face.Sign, Across: Across(face.Face.OuterVertices!))).ToList();
        if (faces.Exists(face => !double.IsFinite(Size(face.Across)))) return false;
        faces.RemoveAll(face => Size(face.Across) <= Tolerance * Tolerance);
        while (faces.Count > 0)
        {
            // The facet geometry gives its plane, not the normal of the curved surface it approximates.
            var (face, _, across) = faces[0];
            var origin = face.OuterVertices![0];
            double distance = Size(across) * Tolerance;
            bool InPlane(GeoFace candidate) => Rings(candidate).All(ring => ring.All(point =>
                Math.Abs((point[0] - origin[0]) * across[0] + (point[1] - origin[1]) * across[1]
                    + (point[2] - origin[2]) * across[2]) <= distance));
            if (!InPlane(face)) return false;
            int axis = Projection(across);
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            List<(double X, double Y)> Project(List<double[]> ring) =>
                ring.ConvertAll(point => (point[u] - origin[u], point[v] - origin[v]));
            var outlines = new List<(List<(double X, double Y)> Loop, int Sign)>();
            faces.RemoveAll(candidate =>
            {
                if (!InPlane(candidate.Face)) return false;
                outlines.Add((Project(candidate.Face.OuterVertices!), candidate.Sign));
                foreach (var hole in candidate.Face.InnerVertices ?? []) outlines.Add((Project(hole), -candidate.Sign));
                return true;
            });
            if (!PlanarBoundary.Cancels(outlines, Tolerance)) return false;
        }
        return true;
    }

    /// <summary>How far the corners of the stored faces of a cut lie from the faces <paramref name="built"/> cut. The file draws
    /// a curve as chords whose ends are on the curve, so where <paramref name="built"/> is cut finely enough that its chords stay
    /// within the tolerance of the curve, a corner of the file is on the cut or at its edge. The planes of <see cref="SameCut"/> do
    /// not see a curved face that the cut shapes otherwise, such as a chamfer one form cuts and the file does not have: its
    /// corners are off the cut.</summary>
    internal static double Farthest(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored)
    {
        var planes = Planes(built);
        // A corner where the file cuts a facet of a curved face is on the facet, not on the curve: it is as far off the cut as the
        // facet is (see FarthestBeyond). So a corner is as near as its nearest face makes it.
        var apart = new Dictionary<(long, long, long), (double[] Corner, double Slack)>();
        foreach (var face in stored.Where(face => face.OuterVertices is { Count: >= 3 }))
        {
            foreach (var corner in Rings(face).SelectMany(ring => ring))
            {
                // Only a face whose curve the file stores says how far off it a corner may be, and it says so of each corner: as far
                // as that corner is off the curve (none for a corner on it); one measured against the cut would hide it.
                double slack = face.Surface is { } curve && curve.TryLocate(corner, out var on, out _, out _, out _)
                    ? Size([on[0] - corner[0], on[1] - corner[1], on[2] - corner[2]]) : 0;
                var key = ((long)Math.Round(corner[0] / Tolerance), (long)Math.Round(corner[1] / Tolerance), (long)Math.Round(corner[2] / Tolerance));
                apart[key] = apart.TryGetValue(key, out var held) && held.Slack >= slack ? held : (corner, slack);
            }
        }
        return apart.Values.Select(item => Math.Max(0, Nearest(item.Corner, planes) - item.Slack)).DefaultIfEmpty().Max();
    }

    // How far a facet of a curved face of the file is off the curve it is cut from: the corners of a facet are on the curve but for
    // those where it is cut, and the facet is off it most inside. Where the file stores the surface, that is how far the points of
    // the facet (a grid in each triangle of it) are off it; else how far the middles of its edges and a point inside it are off the
    // faces <paramref name="drawn"/>.
    private static double BentSlack(GeoFace face, List<FacePlane> drawn)
    {
        if (!(face.CurvedSurface || face.Surface != null)) return 0;
        if (face.Surface is not { } surface)
            return Rings(face).SelectMany(ring => ring.Select((corner, i) => Middle(corner, ring[(i + 1) % ring.Count])))
                .Append([.. Enumerable.Range(0, 3).Select(i => face.OuterVertices!.Average(corner => corner[i]))]).Max(point => Nearest(point, drawn));
        var corners = Rings(face).SelectMany(ring => ring).ToList();
        var points = new List<(double X, double Y)>();
        var numbers = new List<int[]>();
        foreach (var ring in Rings(face))
        {
            numbers.Add([.. Enumerable.Range(points.Count, ring.Count)]);
            points.AddRange(Flat(ring, Projection(Across(face.OuterVertices!))));
        }
        var samples = new List<double[]>(corners);
        samples.AddRange(Rings(face).SelectMany(ring => ring.Select((corner, i) => Middle(corner, ring[(i + 1) % ring.Count]))));
        samples.Add([.. Enumerable.Range(0, 3).Select(i => face.OuterVertices!.Average(corner => corner[i]))]);
        samples.AddRange(Planes([face]).Select(Inside).OfType<double[]>());
        const int Grid = 24;
        foreach (var (a, b, c) in GeTess.TriangulateFace([.. points], numbers))
            for (int i = 0; i <= Grid; i++)
                for (int j = 0; i + j <= Grid; j++)
                {
                    double u = (double)i / Grid, v = (double)j / Grid, w = 1 - u - v;
                    samples.Add([.. Enumerable.Range(0, 3).Select(k => u * corners[a][k] + v * corners[b][k] + w * corners[c][k])]);
                }
        return samples.Max(point => surface.TryLocate(point, out var near, out _, out _, out _)
            ? Size([near[0] - point[0], near[1] - point[1], near[2] - point[2]]) : 0);
    }

    private static double[] Middle(double[] a, double[] b) => [.. a.Zip(b, (p, q) => (p + q) / 2)];

    /// <summary>How far <paramref name="built"/>, cut as finely as <see cref="Farthest"/> asks, goes off the stored faces: by its
    /// corners, the middles of its edges and a point inside each face, a slot or a hole that lies between the corners of the file
    /// shows, which no corner of the file is near. A curved face of the file is flat between its corners, which are on the curve: the cut may be as far
    /// from it as its middle, or that of one of its edges, is from the cut.</summary>
    internal static double FarthestBeyond(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored)
    {
        static IEnumerable<double[]> Middles(GeoFace face) =>
            Rings(face).SelectMany(ring => ring.Select((corner, i) => Middle(corner, ring[(i + 1) % ring.Count])));
        var drawn = Planes(built);
        var planes = Planes(stored, face => BentSlack(face, drawn));
        return built.SelectMany(face => Rings(face).SelectMany(ring => ring).Concat(Middles(face)))
            .Concat(drawn.Select(Inside).OfType<double[]>()).Select(point => Nearest(point, planes)).DefaultIfEmpty().Max();
    }

    /// <summary>A face with its unit normal, the axis it is projected along, its box and how far off it a point may be.</summary>
    private readonly record struct FacePlane(GeoFace Face, double[] Unit, int Axis, double[] Low, double[] High, double Slack,
        List<(double[] A, double[] B, double[] C)>? Triangles = null);

    private static List<FacePlane> Planes(IReadOnlyList<GeoFace> faces, Func<GeoFace, double>? slack = null)
    {
        var planes = new List<FacePlane>();
        foreach (var face in faces.Where(face => face.OuterVertices is { Count: >= 3 }))
        {
            var across = Across(face.OuterVertices!);
            double size = Size(across);
            if (!(size > 0)) continue;
            double[] Bound(Func<IEnumerable<double>, double> of) => [.. Enumerable.Range(0, 3).Select(i => of(face.OuterVertices!.Select(p => p[i])))];
            double[] unit = [.. across.Select(value => value / size)];
            var origin = face.OuterVertices![0];
            // A face of the file whose corners do not lie in a plane is a fan of triangles: the plane through them says little of where it is.
            bool warped = Rings(face).SelectMany(ring => ring).Any(corner =>
                Math.Abs(Enumerable.Range(0, 3).Sum(i => (corner[i] - origin[i]) * unit[i])) > Tolerance);
            planes.Add(new(face, unit, Projection(across), Bound(Enumerable.Min), Bound(Enumerable.Max), slack?.Invoke(face) ?? 0,
                warped ? Triangles(face) : null));
        }
        return planes;
    }

    // A point inside a face, on its plane.
    private static double[]? Inside(FacePlane plane)
    {
        var (face, unit, axis) = (plane.Face, plane.Unit, plane.Axis);
        var loops = Rings(face).Select(ring => Flat(ring, axis)).ToArray();
        if (GeTess.SignedArea(loops[0]) < 0) foreach (var loop in loops) loop.Reverse();
        if (FamilyCombine.Inner(loops) is not { } at) return null;
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        var origin = face.OuterVertices![0];
        var point = new double[3];
        (point[u], point[v]) = at;
        point[axis] = origin[axis] - ((at.X - origin[u]) * unit[u] + (at.Y - origin[v]) * unit[v]) / unit[axis];
        return point;
    }

    // How far a point is from the nearest of the faces, less what each may be off.
    private static double Nearest(double[] point, List<FacePlane> planes)
    {
        double best = double.PositiveInfinity;
        foreach (var (face, unit, axis, low, high, bend, triangles) in planes)
        {
            // The box of a face is no farther than the face, and is all that is asked of most of them.
            double limit = best + bend, apart = 0;
            for (int i = 0; i < 3; i++)
            {
                double off = Math.Max(0, Math.Max(low[i] - point[i], point[i] - high[i]));
                apart += off * off;
            }
            if (apart >= limit * limit) continue;
            // A facet of a curved face of the file is off its curve by its slack; a point is let that far from it only where it is on
            // the curve, which is what lies over the facet: a point that is off the curve is off the shape, however near a facet.
            double slack = bend > 0 && face.Surface is { } curve
                && !(curve.TryLocate(point, out var on, out _, out _, out _) && Size([on[0] - point[0], on[1] - point[1], on[2] - point[2]]) <= CornerSlack)
                ? 0 : bend;
            limit = best + slack;
            if (triangles is { Count: > 0 })
            {
                best = Math.Min(best, Math.Max(0, triangles.Min(triangle => ToTriangle(point, triangle.A, triangle.B, triangle.C)) - slack));
                if (best == 0) break;
                continue;
            }
            var origin = face.OuterVertices![0];
            double height = (point[0] - origin[0]) * unit[0] + (point[1] - origin[1]) * unit[1] + (point[2] - origin[2]) * unit[2];
            double distance = Math.Abs(height);
            if (distance >= limit) continue;
            // The foot of the point on the plane: the loops are laid along an axis, which moves a point off a leaning plane aside.
            double Foot(int i) => point[i] - height * unit[i];
            if (!GeTess.InsideEvenOdd((Foot((axis + 1) % 3), Foot((axis + 2) % 3)), [.. Rings(face).Select(ring => Flat(ring, axis))]))
                distance = Rings(face).Min(ring => Enumerable.Range(0, ring.Count).Min(i => ToSegment(point, ring[i], ring[(i + 1) % ring.Count])));
            best = Math.Min(best, Math.Max(0, distance - slack));
            if (best == 0) break;
        }
        return best;
    }

    // The triangles of a face, with its holes, as the corners.
    private static List<(double[] A, double[] B, double[] C)> Triangles(GeoFace face)
    {
        var corners = Rings(face).SelectMany(ring => ring).ToList();
        var points = new List<(double X, double Y)>();
        var numbers = new List<int[]>();
        int axis = Projection(Across(face.OuterVertices!));
        foreach (var ring in Rings(face))
        {
            numbers.Add([.. Enumerable.Range(points.Count, ring.Count)]);
            points.AddRange(Flat(ring, axis));
        }
        return [.. GeTess.TriangulateFace([.. points], numbers).Select(triangle => (corners[triangle.A], corners[triangle.B], corners[triangle.C]))];
    }

    // How far a point is from a triangle.
    private static double ToTriangle(double[] point, double[] a, double[] b, double[] c)
    {
        double[] ab = [b[0] - a[0], b[1] - a[1], b[2] - a[2]], ac = [c[0] - a[0], c[1] - a[1], c[2] - a[2]];
        double[] normal = [ab[1] * ac[2] - ab[2] * ac[1], ab[2] * ac[0] - ab[0] * ac[2], ab[0] * ac[1] - ab[1] * ac[0]];
        double length = Size(normal);
        if (!(length > 0)) return Math.Min(ToSegment(point, a, b), Math.Min(ToSegment(point, b, c), ToSegment(point, c, a)));
        double height = ((point[0] - a[0]) * normal[0] + (point[1] - a[1]) * normal[1] + (point[2] - a[2]) * normal[2]) / length;
        double[] foot = [point[0] - height * normal[0] / length, point[1] - height * normal[1] / length, point[2] - height * normal[2] / length];
        // The foot is in the triangle when it is on the inner side of all three sides.
        bool Inside(double[] from, double[] to)
        {
            double[] side = [to[0] - from[0], to[1] - from[1], to[2] - from[2]], at = [foot[0] - from[0], foot[1] - from[1], foot[2] - from[2]];
            double[] turn = [side[1] * at[2] - side[2] * at[1], side[2] * at[0] - side[0] * at[2], side[0] * at[1] - side[1] * at[0]];
            return turn[0] * normal[0] + turn[1] * normal[1] + turn[2] * normal[2] >= 0;
        }
        return Inside(a, b) && Inside(b, c) && Inside(c, a)
            ? Math.Abs(height) : Math.Min(ToSegment(point, a, b), Math.Min(ToSegment(point, b, c), ToSegment(point, c, a)));
    }

    private static double ToSegment(double[] point, double[] a, double[] b)
    {
        double[] edge = [b[0] - a[0], b[1] - a[1], b[2] - a[2]], from = [point[0] - a[0], point[1] - a[1], point[2] - a[2]];
        double length = edge[0] * edge[0] + edge[1] * edge[1] + edge[2] * edge[2];
        double along = length == 0 ? 0 : Math.Clamp((from[0] * edge[0] + from[1] * edge[1] + from[2] * edge[2]) / length, 0, 1);
        return Size([from[0] - along * edge[0], from[1] - along * edge[1], from[2] - along * edge[2]]);
    }

    private static double[] Across(List<double[]> ring)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 1; i + 1 < ring.Count; i++)
        {
            double[] a = ring[i], b = ring[i + 1], o = ring[0];
            x += (a[1] - o[1]) * (b[2] - o[2]) - (a[2] - o[2]) * (b[1] - o[1]);
            y += (a[2] - o[2]) * (b[0] - o[0]) - (a[0] - o[0]) * (b[2] - o[2]);
            z += (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
        }
        return [x / 2, y / 2, z / 2];
    }

    private static double Size(double[] vector) => Math.Sqrt(vector.Sum(value => value * value));
    private static IEnumerable<List<double[]>> Rings(GeoFace face) => new[] { face.OuterVertices! }.Concat(face.InnerVertices ?? []);
    private static int Projection(double[] across) => Math.Abs(across[0]) >= Math.Max(Math.Abs(across[1]), Math.Abs(across[2])) ? 0
        : Math.Abs(across[1]) >= Math.Abs(across[2]) ? 1 : 2;
    private static List<(double X, double Y)> Flat(List<double[]> ring, int axis) =>
        ring.ConvertAll(corner => (corner[(axis + 1) % 3], corner[(axis + 2) % 3]));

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
    private static bool Same(GeoFace built, GeoFace stored, Func<GeoFace, int>? styled) =>
        (Math.Max(built.RenderStyleId ?? 0, 0) == Math.Max(stored.RenderStyleId ?? 0, 0)
            // A built face with no material is drawn with the one its graphics style gives, which the stored face may hold itself.
            || built.RenderStyleId is null or <= 0 && styled != null && styled(stored) == Math.Max(stored.RenderStyleId ?? 0, 0))
        && SameShape(built, stored);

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
