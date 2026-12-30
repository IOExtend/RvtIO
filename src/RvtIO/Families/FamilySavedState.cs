using RvtIO.Geometry;
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>Whether the relations and the builder reproduce what the file stores for the type it was saved at: every
/// relation holds at the stored positions, and the faces built there are one for one the stored ones.</summary>
internal static class FamilySavedState
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>How wide a face may be and still be a sliver (<see cref="Farthest"/>), in feet: 3 micrometres, the gap of a seam that
    /// closes a turn.</summary>
    private const double SliverWidth = 1e-5;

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
        List<(int ElementId, FamilyFaceKey Key, GeoFace Face)>? patches = null, bool loaded = false)
    {
        var (cut, refusal) = FamilySweepBuilder.Cut(model, stored);
        if (cut == null) return (null, null, refusal);
        var (faces, mismatch, read) = Match(cut, values, material, stored, styled, patches, loaded);
        return faces == null ? (null, null, mismatch) : (read, faces, null);
    }

    /// <summary>The stored face that each face built at the stored positions is, by the element and the face of the model, and
    /// the model; or why the stored state is not reproduced. <paramref name="values"/> are
    /// those of the saved type, and <paramref name="material"/> gives the material of a face in it. A face that a form gives no
    /// material (a parameter that holds none) is drawn with the material its graphics style gives (<paramref name="styled"/>),
    /// which is then what the stored face must have; without <paramref name="styled"/>, none. For nested forms,
    /// <paramref name="patches"/> collects every match before a shared key is reduced to one face. In the document of a
    /// <paramref name="loaded"/> family a face whose parameter holds no material may store any: an instance is drawn with what its
    /// host gives the parameter, which is checked against the faces the host stores for it.</summary>
    internal static (Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal, FamilyModel Model) Match(
        FamilyModel model, IReadOnlyDictionary<long, double> values, Func<FamilyExtrusion, FamilyFaceKey, int> material,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored, Func<GeoFace, int>? styled = null,
        List<(int ElementId, FamilyFaceKey Key, GeoFace Face)>? patches = null, bool loaded = false)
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
            double target = equation.TargetIn(values).Target ?? double.NaN;
            // A slope that a label gives is the tangent of the label the saved type has, not the one the file draws: a label that
            // gives no slope, or another one, is no stored state the relations reproduce.
            double? tangent = null;
            if (equation.SlopeParameterId is long slope)
            {
                if (!values.TryGetValue(slope, out double angle) || FamilySolver.SlopeScale(equation, angle) is not double scale)
                    return Mismatch($"relation of {equation.SourceElementId}");
                tangent = scale;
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
                if (found < 0 && loaded && extrusion.MaterialParameterId != null && face.RenderStyleId is null or <= 0)
                    found = left.FindIndex(candidate => SameShape(face, candidate));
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
                // Without an explicit material each surface falls back to its own style, but for one of a loaded family.
                if (chosen > 0) finish = (int)chosen;
                else if (!loaded && faces.Any(face => face.RenderStyleId is > 0 && face.RenderStyleId != styled?.Invoke(face)))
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
        foreach (var sweep in model.Sweeps.Where(form => !cuts.Contains(form.ElementId) && !model.CutForms.ContainsKey(form.ElementId)))
        {
            int? finish = null;
            if (sweep.MaterialParameterId is long parameter)
            {
                if (!values.TryGetValue(parameter, out double chosen)) return Mismatch($"element {sweep.ElementId}");
                if (!loaded || chosen > 0) finish = Chosen((int)chosen, sweep.ElementId);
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
            // Where Revit cuts the rounds of the union coarser than its members, the stored box lies inside that of the members: the
            // union is then the shape the file stores when it has its planes and its corners are on the union cut finely (as an
            // instance of it is checked, see ElementMeshes).
            bool Unites()
            {
                var finely = solids.ConvertAll(form => FamilyCombine.KeyedShape(model, form, positions, RvtIO.Meshes.ElementMeshes.SmoothFacets));
                return FamilyCombine.Join([.. solids.Select(form => FamilyCombine.Shape(model, form, positions, 0))], [], _ => 0) is { } coarse
                    && FamilyCombine.Join([.. finely.Select(faces => faces.ConvertAll(item => item.Face))], [], _ => 0) is { } fine
                    && SameCut(coarse, joined)
                    && Farthest(fine, joined, seams: true,
                        new FamilyFormSeam(finely.SelectMany((faces, form) => faces.Select(item => (solids[form], item.Key, item.Face))))) <= CornerSlack
                    && FarthestBeyond(fine, joined) <= CornerSlack;
            }
            if (combination.Voids.Count == 0
                    ? !SameBox(joined, combination.Members.SelectMany(member => stored[member])) && !Unites()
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
    internal static bool SameCut(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored, Func<GeoFace, int>? materialOf = null,
        bool refaceted = false)
    {
        // With <paramref name="refaceted"/>, a flat face of the file that no face of the built shape lies in its plane with is a
        // facet of a curve the file cut as it likes (it stores no surface for it); the caller then checks the corners of both.
        bool skipped = false;
        static double Covered(IEnumerable<GeoFace> faces) =>
            faces.Sum(face => Size(Across(face.OuterVertices!)) - (face.InnerVertices ?? []).Sum(hole => Size(Across(hole))));
        // How far an area may be off with each corner off by the tolerance.
        static double Slack(IEnumerable<GeoFace> faces) => Tolerance * faces.SelectMany(Rings)
            .Sum(ring => ring.Select((a, i) => Size([.. a.Zip(ring[(i + 1) % ring.Count], (p, q) => p - q)])).Sum());

        if (stored.Any(face => face.OuterVertices is not { Count: >= 3 } outline || outline.Exists(corner => corner.Length != 3)))
            return false;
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
            if (ours.Count == 0)
            {
                if (!refaceted) return false;
                skipped = true;
                left.RemoveAll(face => InPlane(face) || ReferenceEquals(face, left[0]));
                continue;
            }
            if (materialOf != null && !theirs.Select(materialOf).ToHashSet().SetEquals(ours.Select(materialOf))) return false;
            // The middle of a hole that its own faces leave open is open in the other too: a cut one of the two has and the other
            // has not shows here, however finely its walls are cut.
            int axis = Projection(across);
            if (!OpenInBoth(theirs, ours, axis) || !OpenInBoth(ours, theirs, axis)) return false;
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
        // A face that is out of its plane by no more than a corner may be off is flat but for the numbers of the file, or a facet of a
        // curve. Where the shape has faces in its plane, the two leave the same holes open there and cover one area, as above.
        foreach (var face in stored.Where(NearlyFlat))
        {
            var (across, mean) = (Across(face.OuterVertices!), Mean(face));
            // A plane through three corners of a quad passes the fourth on the other side of its mean plane, three times as far as it is.
            double size = Size(across), reach = Tolerance + 3 * Warp(face);
            bool Lies(double[] corner) => Math.Abs(Height(corner, mean, across)) <= reach * size;
            bool InPlane(GeoFace other) => other.OuterVertices!.TrueForAll(Lies);
            var ours = built.Where(InPlane).ToList();
            if (ours.Count == 0) continue;
            var theirs = stored.Where(InPlane).ToList();
            int axis = Projection(across);
            if (!OpenInBoth(theirs, ours, axis) || !OpenInBoth(ours, theirs, axis)) return false;
            if (!curved.Exists(other => !theirs.Contains(other) && other.OuterVertices!.Count(Lies) >= 2)
                && Math.Abs(Covered(ours) - Covered(theirs)) > Slack(theirs) / Tolerance * reach)
                return false;
        }
        if (materialOf != null && !stored.Select(materialOf).ToHashSet().SetEquals(built.Select(materialOf))) return false;
        return curved.Count > 0 || skipped || Math.Abs(Covered(built) - Covered(stored)) <= Slack(stored);
    }

    // Whether the middle of each hole of the faces that they leave open is open in the others too, seen along an axis.
    private static bool OpenInBoth(List<GeoFace> holed, List<GeoFace> other, int axis)
    {
        bool Covers(List<GeoFace> faces, (double X, double Y) at) =>
            faces.Exists(face => GeTess.InsideEvenOdd(at, [.. Rings(face).Select(ring => Flat(ring, axis))]));
        return holed.SelectMany(face => face.InnerVertices ?? []).All(hole =>
        {
            var loop = Flat(hole, axis);
            if (GeTess.SignedArea(loop) < 0) loop.Reverse();
            return FamilyCombine.Inner([loop]) is not { } at || Covers(holed, at) || !Covers(other, at);
        });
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
    internal static double Farthest(IReadOnlyList<GeoFace> built, IReadOnlyList<GeoFace> stored, bool seams = false,
        FamilyFormSeam? forms = null)
    {
        var planes = Planes(built);
        // A corner where the file cuts a facet of a curved face is on the facet, not on the curve: it is as far off the cut as the
        // facet is (see FarthestBeyond). So a corner is as near as its nearest face makes it.
        var apart = new Dictionary<(long, long, long), (double[] Corner, double Slack)>();
        var curved = new Dictionary<(long, long, long), List<GeoFace>>();
        var runs = Runs(stored);
        // A corner is off the curve of its face by more than the file's numbers only where a chord puts it: between the ends of a
        // straight run of edges. One that no run goes through is a dent in the face, which the cut has not.
        var inside = new Dictionary<(long, long, long), List<(List<double[]> Run, int At)>>();
        foreach (var run in runs)
            for (int i = 1; i < run.Count - 1; i++)
            {
                if (!inside.TryGetValue(Key(run[i]), out var held)) inside[Key(run[i])] = held = [];
                held.Add((run, i));
            }
        // A sliver the width of a seam gap draws nothing, and where the cut closes the seam over the other form the file keeps its
        // remnant inside the shape: its corners say nothing of where the cut is.
        foreach (var face in stored.Where(face => face.OuterVertices is { Count: >= 3 } && !Sliver(face)))
        {
            foreach (var corner in Rings(face).SelectMany(ring => ring))
            {
                // Only a face whose curve the file stores says how far off it a corner may be, and it says so of each corner: as far
                // as that corner is off the curve (none for a corner on it); one measured against the cut would hide it.
                double slack = face.Surface is { } curve ? Sag(curve, corner, Through(inside, corner)) : 0;
                var key = Key(corner);
                apart[key] = apart.TryGetValue(key, out var held) && held.Slack >= slack ? held : (corner, slack);
                if (face.Surface != null)
                {
                    if (!curved.TryGetValue(key, out var list)) curved[key] = list = [];
                    list.Add(face);
                }
            }
        }
        var off = apart.Select(item => (item.Key, item.Value.Corner, Off: Math.Max(0, Nearest(item.Value.Corner, planes) - item.Value.Slack))).ToList();
        if (!seams || !off.Exists(item => item.Off > CornerSlack)) return off.Select(item => item.Off).DefaultIfEmpty().Max();
        var near = off.Where(item => item.Off <= CornerSlack).Select(item => item.Key).ToHashSet();
        var raw = new Dictionary<(long, long, long), double>();
        double Raw(double[] point) => raw.TryGetValue(Key(point), out double known) ? known : raw[Key(point)] = Nearest(point, planes);
        var edges = Edges(stored);
        // The runs that go through each corner, and those that have an edge between two faces, by the face, with the place of the edge:
        // a corner asks for its own only, as a shape that is refused has many that are off.
        var through = runs.SelectMany(run => Enumerable.Range(1, run.Count - 2).Select(at => (Key: Key(run[at]), Run: run, At: at)))
            .ToLookup(item => item.Key, item => (item.Run, item.At));
        var along = new Dictionary<GeoFace, List<(List<double[]> Run, int At)>>(ReferenceEqualityComparer.Instance);
        foreach (var run in runs)
            for (int at = 0; at + 1 < run.Count; at++)
                if (edges.TryGetValue(Edge(run[at], run[at + 1]), out var sides) && sides.Count >= 2)
                    foreach (var side in sides.Where(side => side.Surface != null))
                    {
                        if (!along.TryGetValue(side, out var held)) along[side] = held = [];
                        held.Add((run, at));
                    }
        var chords = new Dictionary<GeoFace, List<SeamChord>>(ReferenceEqualityComparer.Instance);
        List<SeamChord> ChordsOf(GeoFace face)
        {
            if (!chords.TryGetValue(face, out var found))
                chords[face] = found = [.. (along.GetValueOrDefault(face) ?? []).Select(edge => ChordOf(face.Surface!, edge.Run, edge.At, near))];
            return found;
        }
        // A corner of a chord that the fine facets of the forms explain: the chord is off the seam of two of them by as much as the
        // corner is off the cut.
        bool OnChord((long, long, long) key, double[] corner)
        {
            if (forms == null) return false;
            foreach (var (run, at) in through[key])
            {
                // The ends of the chord are on the seam, so on the cut; the nodes between are off it.
                bool OnCut(double[] point) => Raw(point) <= FamilyFormSeam.Reach;
                int before = run.FindLastIndex(at - 1, at, OnCut);
                int after = run.FindIndex(at + 1, OnCut);
                if (before >= 0 && after > at && forms.Explains(corner, run[before], run[after], Raw(corner), point => Nearest(point, planes))) return true;
            }
            return false;
        }
        // The farthest corner that neither rule explains is the answer: no nearer one is looked at.
        foreach (var item in off.Where(item => !(item.Off <= CornerSlack)).OrderByDescending(item => item.Off))
            if (!OnSeam(item.Corner, curved.GetValueOrDefault(item.Key) ?? [], ChordsOf) && !OnChord(item.Key, item.Corner)) return item.Off;
        return off.Where(item => item.Off <= CornerSlack).Select(item => item.Off).DefaultIfEmpty().Max();
    }

    // The runs that go through a corner: through a node of it, which is the corner to the file's numbers where it lies in the next cell
    // of the grid of keys.
    private static IEnumerable<(List<double[]> Run, int At)> Through(Dictionary<(long, long, long), List<(List<double[]> Run, int At)>> inside,
        double[] corner)
    {
        var (x, y, z) = Key(corner);
        for (long i = -1; i <= 1; i++)
            for (long j = -1; j <= 1; j++)
                for (long k = -1; k <= 1; k++)
                    if (inside.TryGetValue((x + i, y + j, z + k), out var nodes))
                        foreach (var node in nodes)
                            if ((i, j, k) == (0, 0, 0) || Size([node.Run[node.At][0] - corner[0], node.Run[node.At][1] - corner[1], node.Run[node.At][2] - corner[2]]) <= Tolerance)
                                yield return node;
    }

    // How far a corner is off the curve of its face, where a chord of that curve through the corner puts it there: the runs hold a
    // corner before it and one after it that are on the curve, at least four times as far apart as the corner is off it (see
    // FamilyFormSeam). None otherwise: a curve that its own face does not follow says nothing.
    private static double Sag(ExactSurface curve, double[] corner, IEnumerable<(List<double[]> Run, int At)> through)
    {
        double Off(double[] point) => curve.TryLocate(point, out var on, out _, out _, out _)
            ? Size([on[0] - point[0], on[1] - point[1], on[2] - point[2]]) : double.PositiveInfinity;
        double off = Off(corner);
        foreach (var (run, at) in through)
        {
            int before = run.FindLastIndex(at - 1, at, point => Off(point) <= FamilyFormSeam.Reach);
            int after = run.FindIndex(at + 1, point => Off(point) <= FamilyFormSeam.Reach);
            if (before < 0 || after < 0) continue;
            var (from, to) = (run[before], run[after]);
            if (off <= FamilyFormSeam.SagOfLength * Size([to[0] - from[0], to[1] - from[1], to[2] - from[2]])) return off;
        }
        return 0;
    }

    /// <summary>A face with no hole whose corners all lie within <see cref="SliverWidth"/> of the line through its two farthest
    /// apart.</summary>
    private static bool Sliver(GeoFace face)
    {
        if (face.InnerVertices is { Count: > 0 } || face.OuterVertices is not { } ring) return false;
        double length = 0;
        double[] from = ring[0], to = ring[0];
        foreach (var a in ring)
            foreach (var b in ring)
                if (Size([a[0] - b[0], a[1] - b[1], a[2] - b[2]]) is var apart && apart > length) (length, from, to) = (apart, a, b);
        if (!(length > 0)) return false;
        double[] along = [(to[0] - from[0]) / length, (to[1] - from[1]) / length, (to[2] - from[2]) / length];
        return ring.TrueForAll(corner =>
        {
            double[] side = [corner[0] - from[0], corner[1] - from[1], corner[2] - from[2]];
            double dot = side[0] * along[0] + side[1] * along[1] + side[2] * along[2];
            return Size([side[0] - dot * along[0], side[1] - dot * along[1], side[2] - dot * along[2]]) <= SliverWidth;
        });
    }

    // A face that is curved, or whose corners lie in no plane: the file cuts a curved face into facets of its own, and where it
    // meets another form the facet is a quad between corners that are on the curve but in no one plane.
    private static bool Bent(GeoFace face)
    {
        if (face.CurvedSurface || face.Surface != null) return true;
        if (face.OuterVertices is not { Count: >= 4 } ring) return false;
        double[] across = Across(ring);
        double size = Size(across);
        return size > Tolerance * Tolerance
            && ring.Exists(corner => Math.Abs((corner[0] - ring[0][0]) * across[0] + (corner[1] - ring[0][1]) * across[1]
                + (corner[2] - ring[0][2]) * across[2]) > Tolerance * size);
    }

    // A face bent only by its corners, by no more than a corner of the file may be off.
    private static bool NearlyFlat(GeoFace face) => !face.CurvedSurface && face.Surface == null && Bent(face) && Warp(face) <= CornerSlack;

    // How far the corners of a face are from the plane through their middle, square to its area.
    private static double Warp(GeoFace face)
    {
        var (across, mean) = (Across(face.OuterVertices!), Mean(face));
        double size = Size(across);
        return size > 0 ? Rings(face).SelectMany(ring => ring).Max(corner => Math.Abs(Height(corner, mean, across))) / size : 0;
    }

    private static double[] Mean(GeoFace face) => [.. Enumerable.Range(0, 3).Select(i => face.OuterVertices!.Average(corner => corner[i]))];
    private static double Height(double[] point, double[] origin, double[] across) =>
        (point[0] - origin[0]) * across[0] + (point[1] - origin[1]) * across[1] + (point[2] - origin[2]) * across[2];

    private static (long, long, long) Key(double[] corner) =>
        ((long)Math.Round(corner[0] / Tolerance), (long)Math.Round(corner[1] / Tolerance), (long)Math.Round(corner[2] / Tolerance));

    // The straight runs of the edges of the faces: the corners one after another along a line, from the first to the last that goes on.
    private static List<List<double[]>> Runs(IReadOnlyList<GeoFace> faces)
    {
        var at = new Dictionary<(long, long, long), double[]>();
        var next = new Dictionary<(long, long, long), List<(long, long, long)>>();
        foreach (var ring in faces.Where(face => face.OuterVertices != null).SelectMany(Rings).Where(ring => ring.Count >= 2))
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (Key(ring[i]), Key(ring[(i + 1) % ring.Count]));
                if (a == b) continue;
                at[a] = ring[i];
                at[b] = ring[(i + 1) % ring.Count];
                if (!next.TryGetValue(a, out var ofA)) next[a] = ofA = [];
                if (!next.TryGetValue(b, out var ofB)) next[b] = ofB = [];
                if (!ofA.Contains(b)) ofA.Add(b);
                if (!ofB.Contains(a)) ofB.Add(a);
            }
        // The corner after <paramref name="to"/> on the line from <paramref name="from"/> through it.
        (long, long, long)? Onward((long, long, long) from, (long, long, long) to)
        {
            double[] side = [at[to][0] - at[from][0], at[to][1] - at[from][1], at[to][2] - at[from][2]];
            double length = Size(side);
            foreach (var other in next[to])
            {
                if (other == from) continue;
                double[] go = [at[other][0] - at[to][0], at[other][1] - at[to][1], at[other][2] - at[to][2]];
                double along = (go[0] * side[0] + go[1] * side[1] + go[2] * side[2]) / length;
                if (along > 0 && Size([go[0] - along * side[0] / length, go[1] - along * side[1] / length, go[2] - along * side[2] / length]) <= Tolerance)
                    return other;
            }
            return null;
        }
        var runs = new List<List<double[]>>();
        var used = new HashSet<((long, long, long), (long, long, long))>();
        foreach (var (start, ends) in next)
            foreach (var end in ends)
            {
                if (!used.Add((start, end))) continue;
                used.Add((end, start));
                var run = new List<(long, long, long)> { start, end };
                while (Onward(run[^2], run[^1]) is { } more && used.Add((run[^1], more)))
                {
                    used.Add((more, run[^1]));
                    run.Add(more);
                }
                while (Onward(run[1], run[0]) is { } before && used.Add((run[0], before)))
                {
                    used.Add((before, run[0]));
                    run.Insert(0, before);
                }
                runs.Add([.. run.Select(key => at[key])]);
            }
        return runs;
    }

    /// <summary>Whether a corner is a node of the grid that Revit cuts a curved face of a seam in. The seam is cut into chords,
    /// straight runs of edges of the file between corners that are on the cut, and the grid of the face has nodes beside a chord
    /// that lie on the face but off the cut: a corner of the face on its curve, in the box that two corners of the chord make on
    /// that curve (turn and place along the profile). The chord must be an edge between two faces of the file, the curved one among
    /// them, and its corners on the cut (the shape cut elsewhere than the file has it leaves them off); a corner of a face that no
    /// chord runs along is no node of such a seam.</summary>
    private static bool OnSeam(double[] corner, List<GeoFace> faces, Func<GeoFace, List<SeamChord>> chordsOf)
    {
        foreach (var face in faces)
        {
            var curve = face.Surface!;
            if (!Lies(curve, corner) || !curve.TryParameters(corner, out double turn, out double along)) continue;
            foreach (var (before, after) in chordsOf(face))
                foreach (var one in before)
                    foreach (var other in after)
                        if (InBox(curve.ProfileIsCircle, (turn, along), one, other)) return true;
        }
        return false;
    }

    // An edge of a curved face on a straight run: the corners of the run before it and after it that are on the cut and on the curve of
    // the face, in the coordinates of the curve. A chord that holds the edge goes from one of the first to one of the second.
    private readonly record struct SeamChord(List<(double Turn, double Along)> Before, List<(double Turn, double Along)> After);

    private static SeamChord ChordOf(ExactSurface curve, List<double[]> run, int edge, HashSet<(long, long, long)> near)
    {
        var chord = new SeamChord([], []);
        for (int i = 0; i < run.Count; i++)
            if (near.Contains(Key(run[i])) && Lies(curve, run[i]) && curve.TryParameters(run[i], out double turn, out double along))
                (i <= edge ? chord.Before : chord.After).Add((turn, along));
        return chord;
    }

    // The faces on each edge of the file.
    private static Dictionary<((long, long, long), (long, long, long)), List<GeoFace>> Edges(IReadOnlyList<GeoFace> stored)
    {
        var edges = new Dictionary<((long, long, long), (long, long, long)), List<GeoFace>>();
        foreach (var face in stored.Where(face => face.OuterVertices is { Count: >= 3 }))
            foreach (var ring in Rings(face))
                for (int i = 0; i < ring.Count; i++)
                    if (Key(ring[i]) != Key(ring[(i + 1) % ring.Count]))
                    {
                        var edge = Edge(ring[i], ring[(i + 1) % ring.Count]);
                        if (!edges.TryGetValue(edge, out var sides)) edges[edge] = sides = [];
                        if (!sides.Contains(face)) sides.Add(face);
                    }
        return edges;
    }

    private static ((long, long, long), (long, long, long)) Edge(double[] a, double[] b) =>
        Key(a).CompareTo(Key(b)) <= 0 ? (Key(a), Key(b)) : (Key(b), Key(a));

    private static bool Lies(ExactSurface curve, double[] point, double within = Tolerance) => curve.TryLocate(point, out var on, out _, out _, out _)
        && Size([on[0] - point[0], on[1] - point[1], on[2] - point[2]]) <= within;

    // Whether a point of a curve is in the box, in the coordinates of the curve, of two other points of it.
    private static bool InBox(bool circle, (double Turn, double Along) point, (double Turn, double Along) one, (double Turn, double Along) other)
    {
        // The turn goes round, and so does the angle on a circle of the profile: the short way between two ends is the box. A chord
        // is shorter than half of either.
        double Between(double from, double to, bool round) => round ? Math.IEEERemainder(to - from, 2 * Math.PI) : to - from;
        bool Inside(double across, double from) => from >= Math.Min(0, across) - Tolerance && from <= Math.Max(0, across) + Tolerance;
        double acrossTurn = Between(one.Turn, other.Turn, true), acrossAlong = Between(one.Along, other.Along, circle);
        return Math.Abs(acrossTurn) < Math.PI - 1e-6 && !(circle && Math.Abs(acrossAlong) >= Math.PI - 1e-6)
            && Inside(acrossTurn, Between(one.Turn, point.Turn, true)) && Inside(acrossAlong, Between(one.Along, point.Along, circle));
    }

    // How far a facet of a curved face of the file is off the curve it is cut from: the corners of a facet are on the curve but for
    // those where it is cut, and the facet is off it most inside. Where the file stores the surface, that is how far the points of
    // the facet (a grid in each triangle of it) are off it; else how far the middles of its edges and a point inside it are off the
    // faces <paramref name="drawn"/>. That measures the difference looked for too, so a face the file does not say is curved is let off by
    // no more than its own corners are out of a plane, and a corner of the file, unless it is a facet of a curve of the cut.
    private static double BentSlack(GeoFace face, List<FacePlane> drawn, Lazy<List<FacePlane>> flat, Lazy<HashSet<GeoFace>> facets)
    {
        if (!Bent(face)) return 0;
        if (face.Surface is not { } surface)
        {
            double apart = Rings(face).SelectMany(ring => ring.Select((corner, i) => Middle(corner, ring[(i + 1) % ring.Count])))
                .Append(Mean(face)).Max(point => Nearest(point, drawn));
            // A face that is flat but for a hair of warp is no curve: what its warp explains is how far off its plane it may be.
            return face.CurvedSurface || apart <= Warp(face) + CornerSlack || (facets.Value.Contains(face) && OnCurve(face, drawn, flat.Value, apart)) ? apart : Warp(face) + CornerSlack;
        }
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

    // Whether a face is a facet of a curve of the shape drawn: what lies nearest to it, in its middle and beside each of its corners,
    // is a curve, and beside some corner the cut is off the face by a share of what it is off at most (a chord is off its curve at nine
    // tenths of the way by about a fifth of its sag). Beside a pocket, a hole or a dent in a flat face there is a flat rim, which is not
    // off it at all.
    // shortcut: a ridge of less than 3 degrees, or a dish that leaves no rim, passes for a curve; compare the turns of the facets of the
    // cut with one another when a file needs it.
    private static bool OnCurve(GeoFace face, List<FacePlane> drawn, List<FacePlane> flat, double reach)
    {
        double[] centre = Mean(face);
        var beside = Rings(face).SelectMany(ring => ring).Select(corner => (double[])[.. corner.Zip(centre, (at, middle) => middle + 0.9 * (at - middle))]).ToList();
        return beside.Append(centre).All(point => Nearest(point, flat) > Nearest(point, drawn))
            && beside.Exists(point => Nearest(point, drawn) > 0.05 * reach);
    }

    // The faces that are no facet of a curve: a facet of one meets the next at a corner, turned by a step of the fine cut (half a degree
    // of a circle, a few times that at the point of an ellipse).
    private static List<FacePlane> Flats(List<FacePlane> planes)
    {
        const double Least = 1e-3, Most = 0.05;
        var at = planes.SelectMany(plane => plane.Face.OuterVertices!.Select(corner => (Key: Key(corner), plane.Unit)))
            .ToLookup(pair => pair.Key, pair => pair.Unit);
        return [.. planes.Where(plane => !plane.Face.OuterVertices!.Exists(corner => at[Key(corner)].Any(other =>
            plane.Unit[0] * other[0] + plane.Unit[1] * other[1] + plane.Unit[2] * other[2] > 0
            && Size([plane.Unit[1] * other[2] - plane.Unit[2] * other[1], plane.Unit[2] * other[0] - plane.Unit[0] * other[2],
                plane.Unit[0] * other[1] - plane.Unit[1] * other[0]]) is > Least and < Most)))];
    }

    // The faces of the file that are facets of a curve of the file: one meets another at a corner, turned from it by less than about
    // a quarter turn of a curve cut in a dozen or so. A lone face has no curve to be a facet of, and a pocket wall is turned by a right angle.
    private static HashSet<GeoFace> Facets(IReadOnlyList<GeoFace> stored)
    {
        const double Least = 1e-3, Most = 0.5;
        var planes = Planes(stored);
        var at = planes.SelectMany(plane => plane.Face.OuterVertices!.Select(corner => (Key: Key(corner), plane)))
            .ToLookup(pair => pair.Key, pair => pair.plane);
        return [.. planes.Where(plane => plane.Face.OuterVertices!.Exists(corner => at[Key(corner)].Any(other => other.Face != plane.Face
            && Size([plane.Unit[1] * other.Unit[2] - plane.Unit[2] * other.Unit[1], plane.Unit[2] * other.Unit[0] - plane.Unit[0] * other.Unit[2],
                plane.Unit[0] * other.Unit[1] - plane.Unit[1] * other.Unit[0]]) is > Least and < Most))).Select(plane => plane.Face)];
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
        var flat = new Lazy<List<FacePlane>>(() => Flats(drawn));
        var facets = new Lazy<HashSet<GeoFace>>(() => Facets(stored));
        var planes = Planes(stored, face => BentSlack(face, drawn, flat, facets));
        var points = built.SelectMany(face => Rings(face).SelectMany(ring => ring).Concat(Middles(face)))
            .Concat(drawn.Select(Inside).OfType<double[]>()).Select(point => (Point: point, Off: Nearest(point, planes))).ToList();
        if (!points.Exists(item => item.Off > CornerSlack)) return points.Select(item => item.Off).DefaultIfEmpty().Max();
        var lunes = Lunes(stored);
        return points.Select(item => item.Off > CornerSlack && InLune(item.Point, lunes, planes) ? 0 : item.Off).Max();
    }

    /// <summary>A chord of the file cutting off a lune of a curved face: the face, the chord's ends and the place along the profile
    /// of the circle of the face they are both on.</summary>
    private readonly record struct Lune(ExactSurface Curve, double[] From, double[] To, double Along);

    // Revit cuts the seam of a curved face and its neighbour into chords, and a chord is a straight run of edges of the file between
    // two corners that are on the seam. Where the curved face rises from the seam, its stored facets end on the chord and the
    // neighbour reaches over the lune between chord and seam, so the curve the file stores stands above it there. A chord is a lune
    // of a face when an edge of it is shared by that face and another, and both its ends are on the face at one place along its
    // profile, a circle about its axis.
    private static List<Lune> Lunes(IReadOnlyList<GeoFace> stored)
    {
        var lunes = new List<Lune>();
        var edges = Edges(stored);
        foreach (var run in Runs(stored))
            foreach (var face in stored.Where(face => face.Surface != null && face.OuterVertices is { Count: >= 3 }))
            {
                var curve = face.Surface!;
                var held = Enumerable.Range(0, run.Count).Where(i => Lies(curve, run[i])).ToList();
                for (int i = 0; i < held.Count; i++)
                    for (int j = i + 1; j < held.Count; j++)
                    {
                        var (from, to) = (run[held[i]], run[held[j]]);
                        if (!curve.TryParameters(from, out double turnFrom, out double alongFrom) || !curve.TryParameters(to, out double turnTo, out double alongTo)
                            || !(Math.Abs(Math.IEEERemainder(turnTo - turnFrom, 2 * Math.PI)) is > Tolerance and < Math.PI - 1e-6)
                            || Size(Sub(curve.PointAt(turnTo, alongFrom), to)) > FamilyFormSeam.Reach)
                            continue;
                        bool shared = Enumerable.Range(held[i], held[j] - held[i]).Any(t => edges.TryGetValue(Edge(run[t], run[t + 1]), out var sides)
                            && sides.Contains(face) && sides.Count >= 2);
                        if (shared) lunes.Add(new(curve, from, to, alongFrom));
                    }
            }
        return lunes;
    }

    // Whether a point stands over a lune: it is on the curve of the face, at a turn between the ends of the chord, and between the
    // chord and the seam in the half plane through the axis there, where the stored shape closes the way from the seam to the chord.
    private static bool InLune(double[] point, List<Lune> lunes, List<FacePlane> planes)
    {
        foreach (var (curve, from, to, along) in lunes)
        {
            if (!Lies(curve, point, FamilyFormSeam.Reach) || !curve.TryParameters(point, out double turn, out _)
                || !curve.TryParameters(from, out double turnFrom, out _) || !curve.TryParameters(to, out double turnTo, out _))
                continue;
            double across = Math.IEEERemainder(turnTo - turnFrom, 2 * Math.PI), at = Math.IEEERemainder(turn - turnFrom, 2 * Math.PI);
            if (!(at >= Math.Min(0, across) && at <= Math.Max(0, across))) continue;
            // The chord point in the half plane of the point: the turn of the points of a chord goes one way along it.
            double low = 0, high = 1;
            for (int step = 0; step < 60; step++)
            {
                double mid = (low + high) / 2;
                if (!curve.TryParameters(Along(from, to, mid), out double turned, out _)) break;
                bool before = Math.Abs(Math.IEEERemainder(turned - turnFrom, 2 * Math.PI)) < Math.Abs(at);
                if (before) low = mid; else high = mid;
            }
            var chord = Along(from, to, (low + high) / 2);
            var seam = curve.PointAt(turn, along);
            var way = Sub(seam, chord);
            double wide = Dot(way, way), part = Dot(Sub(point, chord), way) / wide;
            // A point on the seam itself is at the end of the way, which rounding may put a hair beyond it.
            if (!(wide > 0) || part < 0 || part > 1 + 1e-9) continue;
            // The lune is the strip of the surface between the seam and where it passes over the chord: a point of the same surface
            // at another place along the profile (the far side of a tube, higher up a cylinder) is over no chord of the file.
            if (!curve.TryLocate(chord, out var under, out _, out _, out _) || !curve.TryParameters(under, out _, out double alongChord)
                || !curve.TryParameters(point, out _, out double alongPoint))
                continue;
            double Relative(double place) => curve.ProfileIsCircle ? Math.IEEERemainder(place - along, 2 * Math.PI) : place - along;
            double reach = Relative(alongChord), where = Relative(alongPoint);
            if (!(where >= Math.Min(0, reach) - FamilyFormSeam.Reach && where <= Math.Max(0, reach) + FamilyFormSeam.Reach)) continue;
            var foot = Along(chord, seam, Math.Min(part, 1));
            if (Nearest(seam, planes) <= FamilyFormSeam.Reach && Nearest(foot, planes) <= FamilyFormSeam.Reach) return true;
        }
        return false;
    }

    private static double[] Along(double[] from, double[] to, double part) => [.. from.Zip(to, (a, b) => a + part * (b - a))];
    private static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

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
                warped ? TrianglesOf(face) : null));
        }
        return planes;
    }

    // A point inside a face, on it: for a face whose corners are not in one plane, which is a fan of triangles, the middle of
    // the largest of them, as the plane through its corners can stand off the face by as much as the corners are off it.
    private static double[]? Inside(FacePlane plane)
    {
        if (plane.Triangles is { Count: > 0 } fan)
        {
            var (a, b, c) = fan.MaxBy(triangle => Size(Across([triangle.A, triangle.B, triangle.C])));
            return [.. Enumerable.Range(0, 3).Select(i => (a[i] + b[i] + c[i]) / 3)];
        }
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
                best = Math.Min(best, Math.Max(0, triangles.Min(triangle => DistanceToTriangle(point, triangle.A, triangle.B, triangle.C)) - slack));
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
    internal static List<(double[] A, double[] B, double[] C)> TrianglesOf(GeoFace face)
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
    internal static double DistanceToTriangle(double[] point, double[] a, double[] b, double[] c)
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
        if (!SameLoop(built.OuterVertices, stored.OuterVertices) || !(Close(built.Normal, stored.Normal) || NormalsFitCorners(built, stored)))
            return false;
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

    /// <summary>Whether the normals differ by no more than the corners can tell. The corners of the two faces lie within a gap of
    /// one another (stored positions are rounded, and the built ones are solved from them), so a plane through the one is turned from
    /// a plane through the other by at most twice the gap over the shortest side. A face whose corners agree that closely and whose
    /// normals differ by more is a different face.</summary>
    private static bool NormalsFitCorners(GeoFace built, GeoFace stored)
    {
        if (built.Normal.Length != 3 || stored.Normal.Length != 3 || built.OuterVertices is not { } a || stored.OuterVertices is not { } b) return false;
        var (gap, side) = LoopGap(a, b);
        if (!(gap <= Tolerance)) (gap, side) = LoopGap(Corners(a), Corners(b));
        return gap <= Tolerance && side > 0
            && Enumerable.Range(0, 3).All(i => Math.Abs(built.Normal[i] - stored.Normal[i]) <= Tolerance + 2 * gap / side);
    }

    /// <summary>The largest distance, along an axis, between the corners of two loops taken from the best of their starting points,
    /// and the shortest side of the second that is longer than twice the gap; no gap (infinity) for loops of different lengths.</summary>
    private static (double Gap, double Side) LoopGap(List<double[]> a, List<double[]> b)
    {
        if (a.Count != b.Count || a.Count < 3 || a.Concat(b).Any(point => point.Length != 3)) return (double.PositiveInfinity, 0);
        double gap = Enumerable.Range(0, a.Count).Min(shift => Enumerable.Range(0, a.Count)
            .Max(i => Enumerable.Range(0, 3).Max(k => Math.Abs(a[i][k] - b[(i + shift) % b.Count][k]))));
        // A side no longer than the gap joins corners that are the same point: it turns no plane (and would allow every normal).
        var sides = Enumerable.Range(0, b.Count).Select(i => Size([.. b[i].Zip(b[(i + 1) % b.Count], (p, q) => p - q)])).Where(size => size > 2 * gap).ToList();
        return (gap, sides.Count > 0 ? sides.Min() : 0);
    }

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
