using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The faces of a sweep for solved variable values; the path and the profile have passed <see cref="Holds"/>. A point
/// of the profile has a coordinate A to the side of the path, and B along the normal of the plane of the path.</summary>
internal static class FamilySweepBuilder
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The key of every face of a sweep: they are all of one style.</summary>
    public static readonly FamilyFaceKey SideKey = new(FamilyFaceKind.Side);

    /// <summary>How far an arc of the path turns in a division when the file says nothing of its cut
    /// (<see cref="FamilySweep.RingsByRule"/>): 22.5 degrees, which makes four divisions of a quarter.</summary>
    internal const double DefaultStep = Math.PI / 8;

    // How far a chord of an edge that is an arc may be from it, in feet (1.5945 mm): the divisions of the edges of tubes Revit 2022
    // swept, of radii 15 to 1360 mm through 30 to 180 degrees, hold it between 1.5916 and 1.5973 mm.
    private const double ChordDeviation = 1.5945 / 304.8;

    // Each division produces a row of faces across the profile. Keep in sync with family_types.js.
    private const int MaxDivisions = 8192;

    /// <summary>The flat facets an arc of the path that turns through <paramref name="angle"/> (radians) is cut into when the file
    /// says nothing of it: as many as it takes of at most 22.5 degrees each.</summary>
    internal static int Divisions(double angle) => Math.Max(1, (int)Math.Ceiling(angle / DefaultStep - 1e-9));

    /// <summary>The equal divisions of an edge that is an arc of the radius <paramref name="radius"/> (feet) through
    /// <paramref name="angle"/> (radians): as many as keep each chord within 1.5945 mm of it, and two at least.</summary>
    internal static int ArcDivisions(double angle, double radius)
    {
        double count = Math.Ceiling(angle / (2 * Math.Acos(Math.Max(-1, 1 - ChordDeviation / radius))) - 1e-9);
        return count <= int.MaxValue ? (int)Math.Max(2, count) : int.MaxValue;
    }

    // The lines of both of two cuts of an arc, in order: by whole numbers over the product of the counts, so that a line of both is one.
    private static double[] Lines(double angle, int first, int second) =>
        first > MaxDivisions || second > MaxDivisions ? [] :
        [.. Enumerable.Range(0, first + 1).Select(i => (long)i * second).Union(Enumerable.Range(0, second + 1).Select(j => (long)j * first))
            .Order().Select(k => angle * k / ((long)first * second))];

    /// <summary>The model with the arcs of its sweeps cut as the stored faces cut them (see the sweep's own <c>Cut</c>); a sweep
    /// with no stored faces is as it was, and so is a model of which no sweep is cut.</summary>
    internal static (FamilyModel? Model, RvtFamilyRefusal? Refusal) Cut(FamilyModel model,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> stored)
    {
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var sweeps = new List<FamilySweep>();
        foreach (var sweep in model.Sweeps)
        {
            if (!stored.TryGetValue(sweep.ElementId, out var faces))
            {
                sweeps.Add(sweep);
                continue;
            }
            // A sweep that instances cut is stored cut: it says where the arc is divided, not how its ends are turned.
            bool cutBy = model.CutForms.ContainsKey(sweep.ElementId);
            var (cut, refusal) = Cut(sweep, positions, faces, cutBy);
            if (cut == null) return (null, refusal);
            sweeps.Add(cutBy ? cut : WithCaps(WithFacets(cut, positions, faces), positions, faces));
        }
        return (sweeps.Zip(model.Sweeps).All(pair => ReferenceEquals(pair.First, pair.Second)) ? model : model with { Sweeps = sweeps }, null);
    }

    /// <summary>The sweep with its arcs cut as the faces the file stores for it cut them, or why it is not cut. The file cuts each
    /// arc of the path on an arc of the profile between the lines of the divisions of both its edges (see
    /// <see cref="ArcDivisions"/>) and the circle of the profile in the same facets round every arc: the faces have corners on each of
    /// those lines, and each arc of the profile has as many faces on it as it has facets for every division. A sweep with no arc on
    /// its path is as it was. The faces of a sweep that voids cut (<paramref name="cutBy"/>) are split where the voids cut them, so
    /// neither their count nor their corners say where the arcs are divided: the sweep is read when its profile has no arc and every
    /// curved face of the file lies on the surface of a line of it.</summary>
    internal static (FamilySweep? Sweep, RvtFamilyRefusal? Refusal) Cut(FamilySweep sweep, IReadOnlyList<double> positions,
        IReadOnlyList<GeoFace> stored, bool cutBy = false)
    {
        // A path cut into segments has no arc: its legs are straight.
        if (sweep.MaxSegment > 0 && sweep.Turn != null) return (sweep, null);
        var rings = Rings(sweep, positions).ToList();
        if (rings.Count == 0) return (sweep, null);
        (FamilySweep?, RvtFamilyRefusal?) Refused() => (null, new("unsupported-construct", $"cut of an arc of sweep {sweep.ElementId}"));
        if (cutBy && sweep.Arcs != null) return Refused();
        var curved = stored.Where(face => face.Surface != null).ToList();
        var facets = new Dictionary<(int Loop, int Arc), int>();
        var rounds = Pieces(sweep, positions).Where(piece => piece.Ring >= 0).ToList();
        foreach (var piece in rounds)
        {
            if (piece.Lines is not { Length: > 1 } lines) return Refused();
            var faces = curved.Where(piece.Takes).ToList();
            // Two arcs of a path on one circle share its faces: each goes to the arc whose cut lines its corners are nearer to.
            faces.RemoveAll(face => rounds.Any(other => other.Ring != piece.Ring && other.Lines is { Length: > 1 } && other.Takes(face)
                && Off(rings, other, face) + 2 * Tolerance / rings[piece.Ring].Radius < Off(rings, piece, face)));
            if (faces.Count == 0) continue;
            // The voids split the faces of the file, so where it divides the arc is not seen in them: they lie on the surface of the
            // line, and that is the whole of what is read (checked below for every curved face).
            if (cutBy)
            {
                facets[(piece.Loop, piece.Arc)] = 1;
                continue;
            }
            var ring = rings[piece.Ring];
            var corners = faces.SelectMany(face => face.OuterVertices!).Select(ring.Locate).ToList();
            double slack = Tolerance / corners.Min(corner => corner.Radial);
            // At half a turn the angle of a point on the end may come out as minus that.
            double Wrap(double theta) => theta < -Math.PI + slack && ring.Angle >= Math.PI - slack ? theta + 2 * Math.PI : theta;

            if (!lines.All(line => corners.Any(corner => Math.Abs(Wrap(corner.Theta) - line) <= 2 * slack))) return Refused();
            // Each division has as many faces on an arc of the profile as it has facets, and every ring has the same.
            int divisions = lines.Length - 1, count = faces.Count / divisions;
            if (faces.Count % divisions != 0 || facets.GetValueOrDefault((piece.Loop, piece.Arc), count) != count) return Refused();
            facets[(piece.Loop, piece.Arc)] = count;
        }
        if (cutBy && curved.Any(face => !rounds.Any(piece => piece.Takes(face)))) return Refused();
        FamilyArcSegment? Faceted(int loop, int arc) => sweep.Arcs![loop][arc] is { } own && facets.TryGetValue((loop, arc), out int count)
            ? own with { Facets = count } : sweep.Arcs[loop][arc];
        return (sweep with
        {
            RingsByRule = facets.Count > 0,
            // A profile of straight lines only has no arcs to cut.
            Arcs = sweep.Arcs == null ? null
                : [.. sweep.Arcs.Select((loop, l) => (IReadOnlyList<FamilyArcSegment?>)[.. Enumerable.Range(0, loop.Count).Select(arc => Faceted(l, arc))])],
        }, null);
    }

    /// <summary>The sweep with each arc of its profile cut into as many facets as the faces along the segments of its path are,
    /// when its faces, the end faces cut as the sweep cuts them, are not the stored ones as it is, and are with that (the end faces
    /// then possibly cut coarser, see <see cref="Match"/>): no face tag names a curve of a loaded profile, and the faces of a
    /// segment alone may be cut finer than the ends are.</summary>
    internal static FamilySweep WithFacets(FamilySweep sweep, IReadOnlyList<double> positions, IReadOnlyList<GeoFace> stored)
    {
        bool Matches(FamilySweep own, bool ownEnds) =>
            Match(WithCaps(own, positions, stored), positions, stored, null, shapeOnly: true, ownEnds: ownEnds) != null;
        if (sweep.Arcs == null || Matches(sweep, ownEnds: true)) return sweep;
        var curved = stored.Where(face => face.Surface != null).ToList();
        var (legs, legged) = Legs(sweep, positions);
        var facets = Pieces(legs, legged).Where(piece => piece.Ring < 0)
            .GroupBy(piece => (piece.Loop, piece.Arc), piece => curved.Count(piece.Takes))
            .ToDictionary(arc => arc.Key, arc => arc.Distinct().ToList());
        var read = sweep with
        {
            Arcs = [.. sweep.Arcs.Select((loop, l) => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select((arc, a) =>
                arc is { } own && facets.TryGetValue((l, a), out var counts) && counts is [> 0 and var count]
                    ? own with { Facets = count } : arc)])],
        };
        return Matches(read, ownEnds: false) ? read : sweep;
    }

    /// <summary>The sweep with its end faces turned over (<see cref="FamilySweep.CapsTurned"/>) where the file stores them so: its
    /// faces at the stored positions are the stored ones with both end faces, or one of them, looking into the solid, and are not
    /// when both look out. How a file comes to that is not known, so it is read from the faces and not from the profile. A sweep
    /// whose faces are none of these is as it was: the comparison with the stored state refuses it.</summary>
    // shortcut: the ways read at the saved type are those of every type; upgrade when a family is met whose types store one end face
    // of a sweep both ways.
    internal static FamilySweep WithCaps(FamilySweep sweep, IReadOnlyList<double> positions, IReadOnlyList<GeoFace> stored)
    {
        if (sweep.Closed || sweep.CapsTurned != FamilyEnds.None || Match(sweep, positions, stored, null, shapeOnly: true) != null)
            return sweep;
        foreach (var ends in new[] { FamilyEnds.Both, FamilyEnds.Start, FamilyEnds.End })
        {
            var turned = sweep with { CapsTurned = ends };
            if (Match(turned, positions, stored, null, shapeOnly: true) != null) return turned;
        }
        return sweep;
    }

    /// <summary>The axis square to a segment of a path in the plane of the path, and the way along it of the normal of that
    /// plane crossed with the direction of the segment: the side of the path that A goes to.</summary>
    internal static (int Axis, int Way) Side(int normal, FamilyStep step) =>
        (3 - normal - step.Axis, step.Axis == (normal + 1) % 3 ? step.Way : -step.Way);

    // The line a leg lies on when it runs along no axis of the plane of the path (see FamilySweep.Slants), else null.
    private static FamilySlant? SlantOf(FamilySweep sweep, int segment)
    {
        if (sweep.Slants.Count == 0) return null;
        if (sweep.Closed) segment = (segment % sweep.Slants.Count + sweep.Slants.Count) % sweep.Slants.Count;
        return segment >= 0 && segment < sweep.Slants.Count ? sweep.Slants[segment] : null;
    }

    // Whether a corner of an open path has a leg next to it that runs along no axis (the arc that rounds it is then tangent to both).
    private static bool LeansAt(FamilySweep sweep, int corner) => SlantOf(sweep, corner - 1) != null || SlantOf(sweep, corner) != null;

    private static double[] Point(IReadOnlyList<double> positions, FamilyVertex vertex) =>
        [positions[vertex.X], positions[vertex.Y], positions[vertex.Z]];

    /// <summary>Two points of the line a slanted leg lies on. For a leg tangent to a circle (<see cref="FamilySlant.Tangent"/>) the
    /// second is where the tangent from the corner the leg starts at touches the circle, on the side the file draws it: from the corner
    /// <c>w</c> from the centre, the point is the centre plus <c>r²/|w|²</c> of <c>w</c> plus the side times <c>r·√(|w|²−r²)/|w|²</c> of
    /// <c>w</c> turned a quarter. It is not a number where the corner is not outside the circle (no tangent, and the checks refuse it).</summary>
    private static (double[] From, double[] To) LineOf(FamilySweep sweep, IReadOnlyList<double> positions, FamilySlant slant)
    {
        double[] from = Point(positions, slant.From);
        if (slant.Tangent is not { } tangent) return (from, Point(positions, slant.To));
        int u = (sweep.Normal + 1) % 3, v = (sweep.Normal + 2) % 3;
        double[] centre = Point(positions, tangent.Centre), to = [.. from];
        double radius = positions[tangent.Radius], wu = from[u] - centre[u], wv = from[v] - centre[v];
        double far = wu * wu + wv * wv, reach = far - radius * radius;
        double root = reach > Tolerance ? Math.Sqrt(reach) : double.NaN;
        to[u] = centre[u] + radius * radius / far * wu - tangent.Side * radius * root / far * wv;
        to[v] = centre[v] + radius * radius / far * wv + tangent.Side * radius * root / far * wu;
        return (from, to);
    }

    /// <summary>A corner of the path. Where a leg that runs along no axis starts or stops, one coordinate is the variable of the
    /// corner and the other is where the line of the leg is at it; the vertex has no variable for that one (-1).</summary>
    private static double[] Corner(FamilySweep sweep, IReadOnlyList<double> positions, int corner)
    {
        // The last leg of a closed path ends at its first corner.
        var vertex = sweep.Path[sweep.Closed ? (corner % sweep.Path.Count + sweep.Path.Count) % sweep.Path.Count : corner];
        if (sweep.Slants.Count == 0) return [positions[vertex.X], positions[vertex.Y], positions[vertex.Z]];
        double At(int variable) => variable < 0 ? 0 : positions[variable];
        double[] at = [At(vertex.X), At(vertex.Y), At(vertex.Z)];
        var (slant, held) = SlantOf(sweep, corner) is { } starting ? (starting, starting.HeldStart)
            : SlantOf(sweep, corner - 1) is { } ending ? (ending, ending.HeldEnd) : (null, -1);
        // The end of a leg a label turns has both its coordinates.
        if (slant == null || held < 0) return at;
        int free = 3 - sweep.Normal - held;
        var (from, to) = LineOf(sweep, positions, slant);
        at[free] = from[free] + (at[held] - from[held]) * (to[free] - from[free]) / (to[held] - from[held]);
        return at;
    }

    /// <summary>Where the profile stands across the leg it is drawn on: the corner of the path there, or, for a profile turned across
    /// a leg that an arc rounds (<see cref="FamilySweep.ProfileAt"/>), the place the leg starts.</summary>
    private static double ProfileAcross(FamilySweep sweep, IReadOnlyList<double> positions, int across) =>
        sweep.ProfileAt >= 0 ? positions[sweep.ProfileAt] : Corner(sweep, positions, sweep.On)[across];

    /// <summary>The unit vector a leg of the path runs along.</summary>
    private static double[] Run(FamilySweep sweep, IReadOnlyList<double> positions, int segment)
    {
        segment = (segment % sweep.Steps.Count + sweep.Steps.Count) % sweep.Steps.Count;
        double[] run = new double[3];
        if (SlantOf(sweep, segment) == null)
        {
            run[sweep.Steps[segment].Axis] = sweep.Steps[segment].Way;
            return run;
        }
        double[] from = Corner(sweep, positions, segment), to = Corner(sweep, positions, segment + 1);
        for (int axis = 0; axis < 3; axis++)
            run[axis] = axis == sweep.Normal ? 0 : to[axis] - from[axis];
        double length = Norm(run);
        return [.. run.Select(component => component / length)];
    }

    /// <summary>The unit vector across a leg of the path in the plane of the path, to the side that A of the profile goes to: the
    /// normal of the plane crossed with the way the leg runs (for a leg along an axis, the axis <see cref="Side"/> gives).</summary>
    private static double[] SideOf(FamilySweep sweep, IReadOnlyList<double> positions, int segment)
    {
        segment = (segment % sweep.Steps.Count + sweep.Steps.Count) % sweep.Steps.Count;
        double[] side = new double[3];
        if (SlantOf(sweep, segment) == null)
        {
            var (axis, way) = Side(sweep.Normal, sweep.Steps[segment]);
            side[axis] = way;
            return side;
        }
        double[] up = new double[3];
        up[sweep.Normal] = 1;
        return Cross(up, Run(sweep, positions, segment));
    }

    /// <summary>How far short of the corner of two legs that an arc rounds the arc starts and stops: its radius for a quarter turn,
    /// and for a turn between a leg that runs along no axis and another the radius times the tangent of half of it. Nothing where
    /// no arc rounds the corner.</summary>
    private static double Setback(FamilySweep sweep, IReadOnlyList<double> positions, int corner)
    {
        if (sweep.Bends.Count == 0 || sweep.Bends[corner] < 0) return 0;
        double radius = positions[sweep.Bends[corner]];
        if (!LeansAt(sweep, corner)) return radius;
        var (first, second) = (Run(sweep, positions, corner - 1), Run(sweep, positions, corner));
        return radius * Norm(Cross(first, second)) / (1 + Dot(first, second));
    }

    /// <summary>Whether the legs of the path that run along no axis are still what the model made them for these positions: each
    /// corner of one is on its line, the leg runs the way it runs in the saved type, and every corner it has an arc at turns the
    /// way it turns there, by less than half a turn, with both legs longer than the setbacks of their arcs (the generic checks of
    /// <see cref="Holds"/> see to the lengths). A corner of such a leg and another that no arc rounds is none the model makes.</summary>
    private static bool SlantsHold(FamilySweep sweep, IReadOnlyList<double> positions, double[] stored)
    {
        if (sweep.Turn != null || sweep.Slants.Count != sweep.Steps.Count) return false;
        // Where a leg that leans is not rounded by an arc it meets its neighbour at a mitre, which only an own leg may.
        bool Mitred(int corner) => sweep.Bends.Count == 0 || sweep.Bends[corner] < 0;
        for (int corner = sweep.Closed ? 0 : 1; corner < sweep.Steps.Count; corner++)
            if (LeansAt(sweep, corner) && Mitred(corner)
                && (SlantOf(sweep, corner - 1) is { Own: false, Tangent: null } || SlantOf(sweep, corner) is { Own: false, Tangent: null })) return false;
        for (int segment = 0; segment < sweep.Steps.Count; segment++)
        {
            if (SlantOf(sweep, segment) is not { } slant) continue;
            // Each corner is a place on the line from the one coordinate that holds it, so the line must not run along that one.
            var (from, to) = LineOf(sweep, positions, slant);
            foreach (int held in new[] { slant.HeldStart, slant.HeldEnd }.Where(held => held >= 0))
                if (!(Math.Abs(to[held] - from[held]) > Tolerance)) return false;
            var run = Run(sweep, positions, segment);
            if (!run.All(double.IsFinite) || !(Length(sweep, stored, segment) > Tolerance)) return false;
            // Two point-held ends give a labelled leg its direction; it need not point into the saved half-plane.
            if (!(slant.Own && slant.HeldStart == -1 && slant.HeldEnd == -1) && !(Dot(run, Run(sweep, stored, segment)) > Tolerance)) return false;
        }
        for (int corner = sweep.Closed ? 0 : 1; corner < sweep.Steps.Count; corner++)
        {
            if (!LeansAt(sweep, corner)) continue;
            var (first, second) = (Run(sweep, positions, corner - 1), Run(sweep, positions, corner));
            var (was, now) = (Cross(Run(sweep, stored, corner - 1), Run(sweep, stored, corner))[sweep.Normal], Cross(first, second)[sweep.Normal]);
            // The same way round as saved, and short of a half turn and of none.
            if (!(Math.Abs(now) > Tolerance && Math.Sign(now) == Math.Sign(was) && 1 + Dot(first, second) > Tolerance)) return false;
        }
        return true;
    }

    /// <summary>A flat face per end of an open path; along each segment a flat face per facet of an arc of the profile, and
    /// one for each plane that the lines of the profile sweep, whole across the mitres. Normals point out of the solid, except
    /// those of the end faces of a sweep that has them turned over (<see cref="FamilySweep.CapsTurned"/>). With
    /// <paramref name="facetsPerTurn"/> above 0 the arcs are cut into facets of a circle of that many (see
    /// <see cref="FamilyContourChecks.Between"/>).</summary>
    public static List<GeoFace> Faces(FamilySweep sweep, IReadOnlyList<double> positions, int facetsPerTurn = 0)
    {
        (sweep, positions) = Legs(sweep, positions);
        var (flat, curved) = Build(sweep, positions, facetsPerTurn);
        return Swung(sweep, positions, FamilyTurnedFrame.Back([.. flat, .. curved], sweep.Lean));
    }

    /// <summary>The faces of <see cref="Faces"/>, each with whether it is flat: an end face, or a face of a plane that lines of the
    /// profile sweep, and not a facet of a curved side.</summary>
    internal static (List<GeoFace> Faces, List<bool> Flat) FlatFaces(FamilySweep sweep, IReadOnlyList<double> positions, int facetsPerTurn = 0)
    {
        (sweep, positions) = Legs(sweep, positions);
        var (flat, curved) = Build(sweep, positions, facetsPerTurn);
        return (Swung(sweep, positions, FamilyTurnedFrame.Back([.. flat, .. curved], sweep.Lean)), [.. flat.Select(_ => true), .. curved.Select(_ => false)]);
    }

    /// <summary>The faces turned rigidly about the start of the path by what its <see cref="FamilySweep.Swing"/> asks, as they are
    /// where it has none. The sine and cosine are the page's too, so that the two turn alike.</summary>
    private static List<GeoFace> Swung(FamilySweep sweep, IReadOnlyList<double> positions, List<GeoFace> faces)
    {
        if (sweep.Swing is not { } swing) return faces;
        double angle = swing.Factor * (positions[swing.Angle] - swing.Stored);
        if (angle == 0) return faces;
        var (cos, sin) = FamilyContourChecks.CosSin(angle);
        double[] start = Corner(sweep, positions, 0);
        int u = (swing.Axis + 1) % 3, v = (swing.Axis + 2) % 3;
        double[] Turn(double[] p, double[] about)
        {
            double[] turned = [.. p];
            double a = p[u] - about[u], b = p[v] - about[v];
            (turned[u], turned[v]) = (about[u] + cos * a - sin * b, about[v] + sin * a + cos * b);
            return turned;
        }
        double[] origin = [0, 0, 0];
        return [.. faces.Select(face =>
        {
            var turned = face.Copy();
            turned.Origin = Turn(face.Origin, start);
            turned.Normal = Turn(face.Normal, origin);
            turned.OuterVertices = face.OuterVertices?.Select(p => Turn(p, start)).ToList();
            turned.InnerVertices = face.InnerVertices?.Select(hole => hole.Select(p => Turn(p, start)).ToList()).ToList();
            return turned;
        })];
    }

    /// <summary>Whether a point lies on a curved side of the sweep, or on the chord of a facet of it that the divisions of an arc
    /// of the path make: where a cut leaves a corner of a face of the file.</summary>
    internal static bool OnCurvedSide(FamilySweep sweep, IReadOnlyList<double> positions, double[] point)
    {
        (sweep, positions) = Legs(sweep, positions);
        return Pieces(sweep, positions).Any(piece => piece.Reaches(point));
    }

    /// <summary>The faces of <see cref="Faces"/>, each with what it comes from: the end it caps and the loop of the profile, or the
    /// loop and line of the profile it is swept from, the leg of the path (or, past the legs, the arc of the path) it is swept
    /// along. A plane that several lines and legs sweep is one face, which has the first of them. It names the same face in another
    /// type, where the faces before it may be other ones (see <see cref="FamilyFaceKey.Leg"/>).</summary>
    internal static (List<GeoFace> Faces, List<FamilyFaceKey> Keys) KeyedFaces(FamilySweep sweep, IReadOnlyList<double> positions,
        int facetsPerTurn = 0)
    {
        (sweep, positions) = Legs(sweep, positions);
        List<FamilyFaceKey> flatKeys = [], curvedKeys = [];
        var (flat, curved) = Build(sweep, positions, facetsPerTurn, flatKeys, curvedKeys);
        return (Swung(sweep, positions, FamilyTurnedFrame.Back([.. flat, .. curved], sweep.Lean)), [.. flatKeys, .. curvedKeys]);
    }

    /// <summary>Whether the sweep is still one for these positions: its profile as an extrusion keeps one, the corners no join
    /// closes together, every segment of the path of some length wherever the profile is on it, and no two segments that do
    /// not follow each other within reach of one another.</summary>
    internal static bool Holds(FamilySweep sweep, IReadOnlyList<double> positions, double[] stored)
    {
        if (sweep.MaxSegment > 0 && sweep.Turn is { } turn)
        {
            // The arc is cut into the two legs only up to the angle the file gives; where the corner is the middle of the arc, or
            // the angle is more, how the pieces lie is not known.
            if (turn.Mid || !(positions[turn.Angle] > Tolerance && positions[turn.Angle] <= sweep.MaxSegment + Tolerance)
                || !(positions[turn.Radius] > Tolerance && double.IsFinite(positions[turn.Radius]))) return false;
            var whole = sweep;
            (sweep, positions) = Legs(whole, positions);
            stored = [.. Legs(whole, stored).Positions];
        }
        foreach (var arc in (sweep.Arcs ?? []).SelectMany(loop => loop).OfType<FamilyArcSegment>())
            if (!(positions[arc.Radius] > Tolerance && double.IsFinite(positions[arc.Radius]))
                || arc.RadiusV is int other && !(positions[other] > Tolerance && double.IsFinite(positions[other]))) return false;
        // A swing turns a leg between none and a quarter, about a start that stays where the file has it.
        if (sweep.Swing is { } swing && !(positions[swing.Angle] >= -Tolerance && positions[swing.Angle] <= Math.PI / 2 + Tolerance
                && Corner(sweep, positions, 0).Zip(Corner(sweep, stored, 0)).All(pair => Math.Abs(pair.First - pair.Second) <= Tolerance)))
            return false;
        int along = sweep.Steps[sweep.On].Axis;
        if (sweep.Slants.Count > 0 && !SlantsHold(sweep, positions, stored)) return false;
        foreach (var gap in sweep.Gaps)
            for (int axis = 0; axis < 3; axis++)
                if (axis != along && !(Math.Abs(positions[Component(gap.First, axis)] - positions[Component(gap.Second, axis)]) <= Tolerance))
                    return false;
        var profile = Profile(sweep, positions, 0).Select(outline => outline.Points).ToList();
        if (!FamilyContourChecks.OutlinesHold(profile, [.. Profile(sweep, stored, 0).Select(outline => outline.Points)])) return false;

        // How far the profile reaches is read at its corners and at the quarter points of its arcs, where an arc goes furthest
        // along an axis: the facets it is cut into may stop short of that.
        var quartered = sweep.Arcs == null ? sweep : sweep with
        {
            Arcs = [.. sweep.Arcs.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc =>
                arc is { } own ? own with { Facets = own.Quarters } : arc)])],
        };
        var points = Profile(quartered, positions, 0).SelectMany(outline => outline.Points).Concat(Extremes(sweep, positions)).ToList();
        // An arc of the path has a radius, and no point of the profile is further from its centre than that. One that turns through
        // an angle of a type turns some, and no more than half a turn: past that the torus meets itself.
        foreach (var ring in Rings(sweep, positions))
            if (!(ring.Radius > Tolerance && double.IsFinite(ring.Radius))
                || !(ring.Angle > Tolerance && ring.Angle <= Math.PI + Tolerance)
                || points.Any(point => !(ring.Radius - ring.Q * point.U > Tolerance)
                    || sweep.RingsByRule && ArcDivisions(ring.Angle, ring.Radius - ring.Q * point.U) > MaxDivisions))
                return false;
        if (Rings(sweep, positions).Any() && !LineKinds(sweep, positions).SequenceEqual(LineKinds(sweep, stored))) return false;
        // The path of an arc that is all of it has no legs.
        if (sweep.Turn != null) return true;
        // The box each segment's profile sweeps, in the order of the axes of the plane of the path, the same for every segment; null
        // where a segment has no length or a point of the profile does not run forward along it.
        List<(int Segment, double[] Box)>? BoxesAt(IReadOnlyList<double> at, List<(double U, double V)> reach, List<(double U, double V)> savedReach)
        {
            var boxes = new List<(int Segment, double[] Box)>();
            for (int segment = 0; segment < sweep.Steps.Count; segment++)
            {
                var step = sweep.Steps[segment];
                var (side, _) = Side(sweep.Normal, step);
                bool leans = SlantOf(sweep, segment) != null;
                double[] run = leans ? Run(sweep, at, segment) : [];
                double[] savedRun = leans ? Run(sweep, stored, segment) : [];
                double Advance(double[] from, double[] to, double[] along) => leans
                    ? (to[0] - from[0]) * along[0] + (to[1] - from[1]) * along[1] + (to[2] - from[2]) * along[2]
                    : (to[step.Axis] - from[step.Axis]) * step.Way;
                // A leg that no line of the file is, the rest of the way to the corner of an arc, stays as long as the arc leaves it.
                double length = Length(sweep, at, segment);
                if (sweep.Bends.Count > 0 && Math.Abs(Length(sweep, stored, segment)) <= Tolerance)
                {
                    if (!(Math.Abs(length) <= Tolerance)) return null;
                    continue;
                }
                // The path itself too: past its mitres a profile to one side reaches forward along a segment turned round.
                if (!(length > Tolerance)) return null;
                double[] box = [double.MaxValue, double.MaxValue, double.MinValue, double.MinValue];
                for (int index = 0; index < reach.Count; index++)
                {
                    var point = reach[index];
                    var from = End(sweep, at, segment, true, point);
                    var to = End(sweep, at, segment, false, point);
                    double forward = Advance(from, to, run);
                    // A point that leaves the leg no length stays so where the saved type has it so: a profile that runs to the
                    // middle of a ring meets the mitres there, and past that the leg is turned round.
                    if (!(forward > Tolerance)
                        && !(Math.Abs(forward) <= Tolerance && index < savedReach.Count
                            && Math.Abs(Advance(End(sweep, stored, segment, true, savedReach[index]), End(sweep, stored, segment, false, savedReach[index]), savedRun)) <= Tolerance))
                        return null;
                    foreach (var end in new[] { from, to })
                    {
                        // A leg that leans has its box in the axes of the plane of the path themselves.
                        int first = leans ? (sweep.Normal + 1) % 3 : step.Axis, second = leans ? (sweep.Normal + 2) % 3 : side;
                        box = [Math.Min(box[0], end[first]), Math.Min(box[1], end[second]),
                            Math.Max(box[2], end[first]), Math.Max(box[3], end[second])];
                    }
                }
                boxes.Add((segment, leans || step.Axis == (sweep.Normal + 1) % 3 ? box : [box[1], box[0], box[3], box[2]]));
            }
            return boxes;
        }
        // Whether two boxes share a point, with <slack> as much room again round them: a negative one asks for a shared volume.
        static bool Meet(double[] a, double[] b, double slack) =>
            a[0] <= b[2] + slack && b[0] <= a[2] + slack && a[1] <= b[3] + slack && b[1] <= a[3] + slack;
        var savedPoints = Profile(quartered, stored, 0).SelectMany(outline => outline.Points).Concat(Extremes(sweep, stored)).ToList();
        if (BoxesAt(positions, points, savedPoints) is not { } boxes) return false;
        List<(int Segment, double[] Box)>? saved = null;
        // shortcut: the boxes of the segments, not their shapes, and none of the arcs between them; a path that winds within the
        // reach of its profile is refused where its legs come that close. Upgrade when a family whose arcs reach a leg is met.
        // Two legs are neighbours only when no leg lies between them, the ones of no length that arcs leave out not counting.
        for (int first = 0; first < boxes.Count; first++)
            for (int second = first + 1; second < boxes.Count; second++)
            {
                if (boxes[second].Segment - boxes[first].Segment < 2) continue;
                if (sweep.Closed && boxes[first].Segment == 0 && boxes[second].Segment == sweep.Steps.Count - 1) continue;
                var (a, b) = (boxes[first].Box, boxes[second].Box);
                if (!Meet(a, b, Tolerance)) continue;
                // Profiles that only touch share no volume, and may do so where the saved type has them touch the same way: a
                // profile that runs to the middle of a ring, from every leg.
                if (!Meet(a, b, -Tolerance))
                {
                    saved ??= BoxesAt(stored, savedPoints, savedPoints) ?? [];
                    var (was, then) = (saved.FindIndex(box => box.Segment == boxes[first].Segment), saved.FindIndex(box => box.Segment == boxes[second].Segment));
                    if (was >= 0 && then >= 0 && Meet(saved[was].Box, saved[then].Box, Tolerance) && !Meet(saved[was].Box, saved[then].Box, -Tolerance)) continue;
                }
                return false;
            }
        return true;
    }

    /// <summary>The stored face whose styles the faces of the sweep take, when the stored faces are those of the sweep at the
    /// stored positions: the flat ones one for one, the end faces with their arcs cut as the sides or as the end faces themselves
    /// have them (see <c>AsEndsCut</c>; the rows of faces of an arc are then as many along every segment), and the curved ones each
    /// on the cylinder of one arc of the profile along
    /// one segment, which they reach from end to end; all of one material, the one <paramref name="material"/> gives when a
    /// parameter does. Null otherwise. With <paramref name="shapeOnly"/> the styles are not compared, and with
    /// <paramref name="insideOut"/> the flat faces are compared turned over, and with <paramref name="ownEnds"/> the end faces
    /// only as the sweep itself cuts them.</summary>
    internal static GeoFace? Match(FamilySweep sweep, IReadOnlyList<double> positions, IReadOnlyList<GeoFace> stored, int? material,
        bool insideOut = false, bool shapeOnly = false, bool ownEnds = false)
    {
        if (stored.Count == 0) return null;
        (sweep, positions) = Legs(sweep, positions);
        // The faces are built in the frame of a leaning branch: the stored ones are turned into it to be compared.
        if (sweep.Lean != 0) stored = FamilyTurnedFrame.Back([.. stored], -sweep.Lean);
        // No material is stored as nothing or as an id that is not one.
        static int Material(int? style) => Math.Max(style ?? 0, 0);
        var one = stored[0];
        if (!shapeOnly && stored.Any(face => Material(face.RenderStyleId) != Material(material ?? one.RenderStyleId)
                || face.GeometryStyle != one.GeometryStyle || face.NestedRenderStyleId != one.NestedRenderStyleId)) return null;

        var flat = stored.Where(face => face.Surface == null).ToList();
        bool SameFlat(FamilySweep cut)
        {
            var left = flat.ToList();
            foreach (var face in Build(cut, positions, 0).Flat)
            {
                if (insideOut) FamilySavedState.TurnedOver(face);
                int found = left.FindIndex(candidate => FamilySavedState.SameShape(face, candidate));
                if (found < 0) return false;
                left.RemoveAt(found);
            }
            return left.Count == 0;
        }
        bool ownCut = SameFlat(sweep);
        if (!ownCut && (ownEnds || !SameFlat(AsEndsCut(sweep, positions, flat)))) return null;

        // Where the path has an arc the cut of it is the one the faces say (see Cut): they are the facets of the sweep one for one. A
        // form no type draws is looked at for its shape only.
        if (!shapeOnly && Rings(sweep, positions).Any())
        {
            var rest = stored.Where(face => face.Surface != null).ToList();
            foreach (var face in Build(sweep, positions, 0).Curved)
            {
                int found = rest.FindIndex(candidate => FamilySavedState.SameCorners(face, candidate));
                if (found >= 0)
                {
                    rest.RemoveAt(found);
                    continue;
                }
                // A facet of a leg that ends at a mitre across the leg is stored as strips of it (see Tiled).
                if (Tiled(face, rest) is not { } strips) return null;
                foreach (int strip in strips.OrderDescending()) rest.RemoveAt(strip);
            }
            if (rest.Count > 0) return null;
        }

        // The file stores a curved side as faces of its own on the surface, so each is placed on the piece of the sweep it is of.
        var pieces = Pieces(sweep, positions).ToList();
        var rounds = Rings(sweep, positions).ToList();
        var corners = pieces.Select(_ => new List<double[]>()).ToList();
        var taken = new int[pieces.Count];
        foreach (var face in stored.Where(face => face.Surface != null))
        {
            var fits = Enumerable.Range(0, pieces.Count).Where(piece => pieces[piece].TakesTurned(face, sweep.Lean)).ToList();
            // A face on a circle two arcs of the path share is of the one whose cut lines it is nearer to (see Cut).
            if (fits.Count > 1 && fits.All(piece => pieces[piece].Lines is { Length: > 1 }))
            {
                var near = fits.OrderBy(piece => Off(rounds, pieces[piece], face)).ToList();
                if (Off(rounds, pieces[near[0]], face) + 2 * Tolerance / rounds[pieces[near[0]].Ring].Radius < Off(rounds, pieces[near[1]], face))
                    fits = [near[0]];
            }
            if (fits is not [int only]) return null;
            corners[only].AddRange(face.OuterVertices!);
            taken[only]++;
        }
        // End faces of a cut of their own say nothing of the sides, so the sides have to be whole rows: as many faces of an arc
        // along every segment.
        if (!ownCut && Enumerable.Range(0, pieces.Count).Where(piece => pieces[piece].Ring < 0)
                .GroupBy(piece => (pieces[piece].Loop, pieces[piece].Arc), piece => taken[piece])
                .Any(row => row.Distinct().Count() > 1))
            return null;
        return Enumerable.Range(0, pieces.Count).All(piece => pieces[piece].Corners.All(corner =>
            corners[piece].Any(held => Close(held, corner)))) ? one : null;
    }

    /// <summary>The stored faces that are the pieces of one flat facet <paramref name="face"/> of the sweep: more than one, each in
    /// its plane and inside it, together as large as it, and every edge of one that is not on the boundary of the facet shared with
    /// another. They then tile it exactly. The file cuts a facet of a leg that ends at a mitre across the leg into strips; none of them
    /// is the facet. Null where they do not.</summary>
    internal static List<int>? Tiled(GeoFace face, List<GeoFace> rest)
    {
        if (face.OuterVertices is not { Count: >= 3 } outline || face.InnerVertices is { Count: > 0 } || face.Normal.Length != 3) return null;
        double[] normal = face.Normal;
        bool InPlane(double[] point) => Math.Abs(Dot(normal, Difference(point, outline[0]))) <= Tolerance;
        // Of a segment a point is on, to the distance of the tolerance.
        static double Away(double[] point, double[] a, double[] b)
        {
            double[] along = Difference(b, a), across = Difference(point, a);
            double at = Math.Clamp(Dot(across, along) / Math.Max(Dot(along, along), double.Epsilon), 0, 1);
            return Norm(Difference(across, [along[0] * at, along[1] * at, along[2] * at]));
        }
        bool OnBoundary(double[] point) => Enumerable.Range(0, outline.Count).Any(i => Away(point, outline[i], outline[(i + 1) % outline.Count]) <= Tolerance);
        // A point of the plane is inside the outline when it is on it, or the segments to it from a point crossing the outline an odd
        // number of times in the plane of the facet (the coordinates without the axis the normal runs most along).
        int drop = Enumerable.Range(0, 3).MaxBy(i => Math.Abs(normal[i]));
        int a = (drop + 1) % 3, b = (drop + 2) % 3;
        bool Inside(double[] point)
        {
            if (OnBoundary(point)) return true;
            bool inside = false;
            for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
                if ((outline[i][b] > point[b]) != (outline[j][b] > point[b])
                    && point[a] < (outline[j][a] - outline[i][a]) * (point[b] - outline[i][b]) / (outline[j][b] - outline[i][b]) + outline[i][a])
                    inside = !inside;
            return inside;
        }
        // The area of a ring along the normal of the facet: positive where the ring runs the way the facet does.
        double Signed(IReadOnlyList<double[]> ring)
        {
            double[] sum = [0, 0, 0];
            for (int i = 0; i < ring.Count; i++)
            {
                var cross = Cross(ring[i], ring[(i + 1) % ring.Count]);
                for (int axis = 0; axis < 3; axis++) sum[axis] += cross[axis];
            }
            return Dot(sum, normal) / 2;
        }
        double Area(IReadOnlyList<double[]> ring) => Math.Abs(Signed(ring));
        var tiles = new List<int>();
        for (int i = 0; i < rest.Count; i++)
            if (rest[i].OuterVertices is { Count: >= 3 } ring && rest[i].InnerVertices is not { Count: > 0 } && ring.All(point => point.Length == 3 && InPlane(point) && Inside(point)))
                tiles.Add(i);
        if (tiles.Count < 2) return null;
        double perimeter = Enumerable.Range(0, outline.Count).Sum(i => Norm(Difference(outline[(i + 1) % outline.Count], outline[i])));
        if (!(Math.Abs(tiles.Sum(i => Area(rest[i].OuterVertices!)) - Area(outline)) <= Tolerance * perimeter)) return null;
        // Every edge between two tiles is an edge of both, with the tiles on its two sides: two tiles on one side of an edge lie over
        // each other there (the same strip stored twice has all its edges in pairs and covers half of the facet).
        string Key(double[] point) => string.Join(",", point.Select(x => Math.Round(x / Tolerance).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        var edges = new Dictionary<(string, string), List<int>>();
        foreach (int tile in tiles)
        {
            var ring = rest[tile].OuterVertices!;
            // The interior of a simple ring is on the left of its edges where it runs the way of the normal.
            int turn = Math.Sign(Signed(ring));
            for (int i = 0; i < ring.Count; i++)
            {
                double[] from = ring[i], to = ring[(i + 1) % ring.Count];
                if (Enumerable.Range(0, outline.Count).Any(k => Away(from, outline[k], outline[(k + 1) % outline.Count]) <= Tolerance
                        && Away(to, outline[k], outline[(k + 1) % outline.Count]) <= Tolerance))
                    continue;
                var (first, second) = (Key(from), Key(to));
                bool forward = string.CompareOrdinal(first, second) <= 0;
                var edge = forward ? (first, second) : (second, first);
                if (!edges.TryGetValue(edge, out var sides)) edges[edge] = sides = [];
                sides.Add(forward ? turn : -turn);
            }
        }
        return edges.Values.All(sides => sides is [var one, var other] && one != 0 && one == -other) ? tiles : null;
    }

    // The sweep with each arc of its profile cut into fewer facets where the end faces the file stores cut it coarser than it is:
    // an end face has a corner on each arc for every facet of it and one more. An arc the two ends do not cut alike, or that neither
    // has two corners of, is as it was. Where the corners are is checked by building the faces so.
    private static FamilySweep AsEndsCut(FamilySweep sweep, IReadOnlyList<double> positions, IReadOnlyList<GeoFace> flat)
    {
        if (sweep.Arcs == null || sweep.Closed) return sweep;
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along, u = (along + 1) % 3, v = (along + 2) % 3;
        var (_, way) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = ProfileAcross(sweep, positions, across);
        var turned = TurnRing(sweep, positions);
        var counts = new Dictionary<(int Loop, int Arc), HashSet<int>>();
        foreach (int end in new[] { 0, sweep.Steps.Count })
        {
            double[] Place(double a, double b) => turned != null && end > 0
                ? turned.At(turned.Angle, (a, b)) : At(sweep, positions, end, (a, b));
            var zero = Place(0, 0);
            double[] side = Difference(Place(1, 0), zero), rise = Difference(Place(0, 1), zero), normal = Cross(side, rise);
            double Along(double[] point, double[] direction) => Enumerable.Range(0, 3).Sum(i => (point[i] - zero[i]) * direction[i]);
            // The corners of the end faces at this end, where the profile has them.
            var corners = flat.Select(face => (face.InnerVertices ?? []).Prepend(face.OuterVertices ?? []).SelectMany(ring => ring).ToList())
                .Where(points => points.All(point => point.Length == 3 && Math.Abs(Along(point, normal)) <= Tolerance))
                .SelectMany(points => points.Select(point =>
                {
                    double m = origin + way * Along(point, side), b = Along(point, rise);
                    return (along + 1) % 3 == across ? (U: m, V: b) : (U: b, V: m);
                })).ToList();
            for (int l = 0; l < sweep.Loops.Count; l++)
                for (int i = 0; i < sweep.Loops[l].Count; i++)
                {
                    if (sweep.Arcs[l][i] is not { RadiusV: null } arc) continue;
                    var (centreU, centreV, radius) = (positions[arc.CenterU], positions[arc.CenterV], positions[arc.Radius]);
                    double Angle(double atU, double atV) => Math.Atan2(atV - centreV, atU - centreU);
                    double Turned(double angle) => angle - 2 * Math.PI * Math.Floor(angle / (2 * Math.PI));
                    var (from, to) = (sweep.Loops[l][i], sweep.Loops[l][(i + 1) % sweep.Loops[l].Count]);
                    double start = Angle(positions[Component(from, u)], positions[Component(from, v)]);
                    double turn = Turned(arc.Way * (Angle(positions[Component(to, u)], positions[Component(to, v)]) - start));
                    double slack = Tolerance / radius;
                    int on = corners.Count(corner =>
                    {
                        double away = Math.Sqrt((corner.U - centreU) * (corner.U - centreU) + (corner.V - centreV) * (corner.V - centreV));
                        if (!(Math.Abs(away - radius) <= Tolerance)) return false;
                        double reached = Turned(arc.Way * (Angle(corner.U, corner.V) - start));
                        return reached <= turn + slack || reached >= 2 * Math.PI - slack;
                    });
                    if (on < 2) continue;
                    if (!counts.TryGetValue((l, i), out var taken)) counts[(l, i)] = taken = [];
                    taken.Add(on - 1);
                }
        }
        return sweep with
        {
            Arcs = [.. sweep.Arcs.Select((loop, l) => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select((arc, i) =>
                arc is { } own && counts.TryGetValue((l, i), out var taken) && taken.Count == 1 && taken.Single() < own.Facets
                    ? own with { Facets = taken.Single() } : arc)])],
        };
    }

    // How far the corners of a face are from the cut lines of a piece round an arc, the furthest of them.
    private static double Off(IReadOnlyList<Ring> rings, Piece piece, GeoFace face) =>
        face.OuterVertices!.Max(corner => piece.Lines!.Min(line => Math.Abs(rings[piece.Ring].Locate(corner).Theta - line)));

    // An arc of the profile (the arc Arc of the loop Loop) along a segment, or round the arc of the path that is Ring in the order of
    // Rings (-1 for a segment): the points that pin its surface, its corners among them, and whether a point of that surface lies on
    // this part of it. Round an arc, Lines are the angles the file cuts it at.
    private sealed record Piece(double[][] Corners, double[][] Samples, Func<double[], bool> Reaches, int Loop, int Arc, int Ring = -1,
        double[]? Lines = null)
    {
        // The surface of a face is in the frame of the family; with a lean, the samples are in the turned frame of the branch.
        public bool Takes(GeoFace face) => TakesTurned(face, 0);

        public bool TakesTurned(GeoFace face, double lean) => face.OuterVertices is { Count: >= 3 } corners
            && corners.All(corner => corner.Length == 3 && Reaches(corner))
            && Samples.All(sample => FamilyTurnedFrame.Back(sample, lean) is var back
                && face.Surface!.TryLocate(back, out var nearest, out _, out _, out _) && Close(nearest, back));
    }

    /// <summary>The angle an arc of no whole quarters starts at and how far it turns: it runs from the corner of its loop before it
    /// to the one after it (see <see cref="FamilyContourChecks.Between"/>).</summary>
    private static (double Start, double Turn) TurnOf(FamilySweep sweep, IReadOnlyList<double> positions, int loop, int i,
        FamilyArcSegment arc)
    {
        int along = sweep.Steps[sweep.On].Axis, u = (along + 1) % 3, v = (along + 2) % 3;
        double At(FamilyVertex corner) => Math.Atan2(positions[Component(corner, v)] - positions[arc.CenterV],
            positions[Component(corner, u)] - positions[arc.CenterU]);
        double start = At(sweep.Loops[loop][i]);
        double turn = arc.Way * (At(sweep.Loops[loop][(i + 1) % sweep.Loops[loop].Count]) - start);
        return (start, turn - 2 * Math.PI * Math.Floor(turn / (2 * Math.PI)));
    }

    /// <summary>The points where the arcs of no whole quarters of the profile go furthest along an axis, between their ends, in A
    /// and B as <see cref="Profile"/> gives them.</summary>
    private static IEnumerable<(double U, double V)> Extremes(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        if (sweep.Arcs == null) yield break;
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along;
        var (_, way) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = ProfileAcross(sweep, positions, across);
        for (int loop = 0; loop < sweep.Loops.Count; loop++)
            for (int i = 0; i < sweep.Loops[loop].Count; i++)
            {
                if (sweep.Arcs[loop][i] is not { Quarters: 0 } arc) continue;
                var (start, turn) = TurnOf(sweep, positions, loop, i, arc);
                double radius = positions[arc.Radius];
                foreach (var (quarter, u, v) in new[] { (0, 1, 0), (1, 0, 1), (2, -1, 0), (3, 0, -1) })
                {
                    double from = arc.Way * (Math.PI / 2 * quarter - start);
                    if (!(from - 2 * Math.PI * Math.Floor(from / (2 * Math.PI)) <= turn)) continue;
                    var point = (U: positions[arc.CenterU] + u * radius, V: positions[arc.CenterV] + v * radius);
                    var (m, b) = (along + 1) % 3 == across ? point : (point.V, point.U);
                    yield return (way * (m - origin), b);
                }
            }
    }

    /// <summary>The ends of the line of the profile that runs from corner <paramref name="i"/> of the loop to the next, in A and B.</summary>
    private static ((double A, double B) First, (double A, double B) Last) Ends(FamilySweep sweep, IReadOnlyList<double> positions, int loop, int i)
    {
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along, u = (along + 1) % 3, v = (along + 2) % 3;
        var (_, way) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = ProfileAcross(sweep, positions, across);
        (double A, double B) At(FamilyVertex corner)
        {
            var (m, b) = (along + 1) % 3 == across ? (positions[Component(corner, u)], positions[Component(corner, v)])
                : (positions[Component(corner, v)], positions[Component(corner, u)]);
            return (way * (m - origin), b);
        }
        return (At(sweep.Loops[loop][i]), At(sweep.Loops[loop][(i + 1) % sweep.Loops[loop].Count]));
    }

    /// <summary>Where each line of the profile that is carried round an arc is: square to the axis of the arc (0, a ring in a plane),
    /// parallel to it (1, a cylinder) or neither (2, a cone). A type that gives a line another kind than the saved one changes
    /// which faces the sweep has, so it is not a type of this sweep.</summary>
    private static IEnumerable<int> LineKinds(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        for (int loop = 0; loop < sweep.Loops.Count; loop++)
            for (int i = 0; i < sweep.Loops[loop].Count; i++)
            {
                if (sweep.Arcs?[loop][i] != null) continue;
                var (first, last) = Ends(sweep, positions, loop, i);
                yield return Math.Abs(last.B - first.B) <= Tolerance ? 0 : Math.Abs(last.A - first.A) <= Tolerance ? 1 : 2;
            }
    }

    private static IEnumerable<Piece> Pieces(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along;
        bool sideFirst = (along + 1) % 3 == across;
        var (_, onWay) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = ProfileAcross(sweep, positions, across);
        for (int loop = 0; loop < sweep.Loops.Count; loop++)
            for (int i = 0; i < sweep.Loops[loop].Count; i++)
            {
                // An ellipse stores no surface its faces are on: its facets are among the flat faces.
                if (sweep.Arcs?[loop][i] is { RadiusV: not null }) continue;
                FamilyArcSegment arc = sweep.Arcs?[loop][i] ?? default;
                bool isArc = sweep.Arcs?[loop][i] != null;
                var (first, last) = !isArc ? Ends(sweep, positions, loop, i) : default;
                // A line square to the axis of the arc sweeps a ring in a plane, which is a face of the plane of the legs.
                if (!isArc && Math.Abs(last.B - first.B) <= Tolerance) continue;
                double centreU = !isArc ? 0 : positions[arc.CenterU], centreV = !isArc ? 0 : positions[arc.CenterV];
                double radius = !isArc ? 0 : positions[arc.Radius];
                var (start, turn) = !isArc ? (0.0, 0.0) : arc.Quarters == 0 ? TurnOf(sweep, positions, loop, i, arc)
                    : (Math.PI / 2 * arc.StartQuarter, Math.PI / 2 * arc.Quarters);
                (double A, double B) Point(double part)
                {
                    if (!isArc) return (first.A + (last.A - first.A) * part, first.B + (last.B - first.B) * part);
                    double angle = start + arc.Way * turn * part;
                    double pu = centreU + radius * Math.Cos(angle), pv = centreV + radius * Math.Sin(angle);
                    var (m, b) = sideFirst ? (pu, pv) : (pv, pu);
                    return (onWay * (m - origin), b);
                }
                // Whether the point of the profile (a to the side, b along the normal) is on this arc, or on this line.
                bool OnArc(double a, double b)
                {
                    if (!isArc)
                    {
                        double a0 = last.A - first.A, b0 = last.B - first.B, size = a0 * a0 + b0 * b0;
                        double at = Math.Clamp(((a - first.A) * a0 + (b - first.B) * b0) / size, 0, 1);
                        return Math.Sqrt(Math.Pow(a - first.A - at * a0, 2) + Math.Pow(b - first.B - at * b0, 2)) <= Tolerance;
                    }
                    var (m, n) = (origin + onWay * a, b);
                    var (pu, pv) = sideFirst ? (m, n) : (n, m);
                    // On the circle, or inside it as far as the middle of one of three chords to the quarter.
                    double distance = Math.Sqrt((pu - centreU) * (pu - centreU) + (pv - centreV) * (pv - centreV));
                    if (!(distance >= radius * Math.Cos(Math.PI / 12) - Tolerance && distance <= radius + Tolerance)) return false;
                    double angle = (arc.Way * (Math.Atan2(pv - centreV, pu - centreU) - start)) % (2 * Math.PI);
                    if (angle < 0) angle += 2 * Math.PI;
                    double slack = Tolerance / radius;
                    return angle <= turn + slack || angle >= 2 * Math.PI - slack;
                }
                // Along the legs only an arc of the profile is a face of its own: a line is a face of a plane.
                for (int segment = 0; isArc && segment < sweep.Steps.Count; segment++)
                {
                    if (Empty(sweep, positions, segment)) continue;
                    int leg = segment;
                    var step = sweep.Steps[leg];
                    var (side, way) = Side(sweep.Normal, step);
                    double[] corner = Corner(sweep, positions, leg);
                    double[][] ends = [End(sweep, positions, leg, true, Point(0)), End(sweep, positions, leg, true, Point(1)),
                        End(sweep, positions, leg, false, Point(0)), End(sweep, positions, leg, false, Point(1))];
                    // A leg that leans is measured along its own direction and across it, not along the axes.
                    bool leans = SlantOf(sweep, leg) != null;
                    double[] run = leans ? Run(sweep, positions, leg) : [], sideways = leans ? SideOf(sweep, positions, leg) : [];
                    yield return new(ends, [.. ends, End(sweep, positions, leg, true, Point(0.5)),
                        End(sweep, positions, leg, false, Point(0.5))], point =>
                    {
                        var at = leans ? (A: Dot(sideways, Difference(point, corner)), B: point[sweep.Normal])
                            : (A: way * (point[side] - corner[side]), B: point[sweep.Normal]);
                        if (!OnArc(at.A, at.B)) return false;
                        if (leans)
                        {
                            double along = Dot(run, point);
                            return along >= Dot(run, End(sweep, positions, leg, true, at)) - Tolerance
                                && along <= Dot(run, End(sweep, positions, leg, false, at)) + Tolerance;
                        }
                        double reached = point[step.Axis] * step.Way;
                        return reached >= End(sweep, positions, leg, true, at)[step.Axis] * step.Way - Tolerance
                            && reached <= End(sweep, positions, leg, false, at)[step.Axis] * step.Way + Tolerance;
                    }, loop, i);
                }
                // Round each corner an arc of the path rounds the arc of the profile lies on a torus, from where the arc starts to
                // where it stops, and a line on a cylinder or a cone.
                foreach (var (ring, index) in Rings(sweep, positions).Select((ring, index) => (ring, index)))
                {
                    double[][] ends = [ring.At(0, Point(0)), ring.At(0, Point(1)),
                        ring.At(ring.Angle, Point(0)), ring.At(ring.Angle, Point(1))];
                    // The ends of the arc of the profile are swept into its edges, whose chords the corners of its faces may be on.
                    (double A, double B)[] edges = [Point(0), Point(1)];
                    int Cut((double A, double B) edge) => ArcDivisions(ring.Angle, ring.Radius - ring.Q * edge.A);
                    yield return new(ends, [.. ends, ring.At(0, Point(0.5)), ring.At(ring.Angle / 2, Point(0)), ring.At(ring.Angle / 2, Point(0.5)),
                        ring.At(ring.Angle / 2, Point(1)), ring.At(ring.Angle, Point(0.5))], point =>
                    {
                        var (radial, turned) = ring.Locate(point);
                        double slack = Tolerance / ring.Radius;
                        // At half a turn the angle of a point on the end may come out as minus that.
                        if (turned < -Math.PI + slack && ring.Angle >= Math.PI - slack) turned += 2 * Math.PI;
                        // A chord is inside its edge by as much as its middle is.
                        bool OnChord((double A, double B) edge)
                        {
                            double chord = ring.Radius - ring.Q * edge.A;
                            return Math.Abs(point[sweep.Normal] - edge.B) <= Tolerance && radial <= chord + Tolerance
                                && radial >= chord * Math.Cos(ring.Angle / (2.0 * Cut(edge))) - Tolerance;
                        }
                        return radial > Tolerance && turned >= -slack && turned <= ring.Angle + slack
                            && (OnArc(ring.Q * (ring.Radius - radial), point[sweep.Normal]) || edges.Any(OnChord));
                    }, loop, i, index, Lines(ring.Angle, Cut(edges[0]), Cut(edges[1])));
                }
            }
    }

    /// <summary>The sweep a path cut into segments makes of an arc that is the whole of it (<see cref="FamilySweep.MaxSegment"/>), as
    /// its legs and the positions they are at; any other sweep as it is. An arc that turns no more than the largest angle is cut
    /// once, where the tangents at its ends meet: the profile stands where the arc starts and the leg it stands on runs on to that
    /// corner, a mitre, from which the leg to the end of the arc runs (as long as the first, for the tangents are). The corner and
    /// the end are appended to <paramref name="positions"/>, which are then those of the legs. Proven on the two types of a family
    /// Revit cut so (corners, rings and volume of the dumps); a larger angle is not known and is refused by <see cref="Holds"/>.</summary>
    private static (FamilySweep Sweep, IReadOnlyList<double> Positions) Legs(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        if (!(sweep.MaxSegment > 0) || sweep.Turn is null || TurnRing(sweep, positions) is not { } ring) return (sweep, positions);
        double[] Radial(double theta) => [.. Enumerable.Range(0, 3).Select(axis => Math.Cos(theta) * ring.Start[axis] + Math.Sin(theta) * ring.Stop[axis])];
        double[] Place(double theta, double scale) => [.. Radial(theta).Select((component, axis) => ring.Centre[axis] + scale * component)];
        double half = ring.Angle / 2;
        double[] corner = Place(half, ring.Radius / Math.Cos(half)), end = Place(ring.Angle, ring.Radius), run = ring.Tangent(ring.Angle);
        // The first axis the run goes furthest along; a tie (an arc of 45 degrees) is read the same by the page.
        double furthest = Enumerable.Range(0, 3).Where(axis => axis != sweep.Normal).Max(axis => Math.Abs(run[axis]));
        int axisOf = Enumerable.Range(0, 3).First(axis => axis != sweep.Normal && Math.Abs(run[axis]) >= furthest - 1e-9);
        int at = positions.Count;
        var legs = sweep with
        {
            Turn = null,
            Path = [sweep.Path[0], new(at, at + 1, at + 2), new(at + 3, at + 4, at + 5)],
            Steps = [sweep.Steps[0], new(axisOf, Math.Sign(run[axisOf]))],
            Slants = [null, new FamilySlant(new(at, at + 1, at + 2), new(at + 3, at + 4, at + 5), axisOf, axisOf, Own: true)],
        };
        return (legs, [.. positions, .. corner, .. end]);
    }

    /// <summary>The arc of the path of a sweep, as the circle its centre line is on: a quarter that rounds a corner, where the legs
    /// would meet, or the arc that is the whole path, through <c>Angle</c> (a quarter turn for the first). Its centre <c>Centre</c>
    /// and its radius <c>Radius</c>; the unit vectors <c>Start</c> and <c>Stop</c> run from the centre to where it starts and
    /// along the arc from there (to where a quarter stops). A point of the profile at A to the side of the path is <c>Radius</c> -
    /// <c>Q</c>·A from the centre.</summary>
    private sealed record Ring(int Normal, double[] Centre, double Radius, double[] Start, double[] Stop, double Q, double Angle)
    {
        /// <summary>The flat facets the arc is cut into when the file says nothing of its cut.</summary>
        public int Divisions => FamilySweepBuilder.Divisions(Angle);

        /// <summary>The corner of a facet at the angle <paramref name="theta"/> for a point of the profile: on an edge cut in
        /// <paramref name="divisions"/> of its own (0 for no edge) it is on the chord of the division the angle is in.</summary>
        public double[] Corner(double theta, (double A, double B) point, int divisions)
        {
            if (divisions == 0) return At(theta, point);
            double at = theta / Angle * divisions, whole = Math.Round(at);
            if (Math.Abs(at - whole) <= 1e-9) return At(Angle * whole / divisions, point);
            double below = Math.Floor(at);
            double[] from = At(Angle * below / divisions, point), to = At(Angle * (below + 1) / divisions, point);
            return [.. from.Select((c, axis) => c + (at - below) * (to[axis] - c))];
        }

        /// <summary>The direction the arc runs in at the angle <paramref name="theta"/>.</summary>
        public double[] Tangent(double theta) => [.. Enumerable.Range(0, 3).Select(axis =>
            -Math.Sin(theta) * Start[axis] + Math.Cos(theta) * Stop[axis])];

        /// <summary>The point of the profile at the angle <paramref name="theta"/> (0 where the arc starts, <c>Angle</c> where it stops).</summary>
        public double[] At(double theta, (double A, double B) point)
        {
            double radial = Radius - Q * point.A;
            double[] at = [.. Enumerable.Range(0, 3).Select(axis => Centre[axis]
                + radial * (Math.Cos(theta) * Start[axis] + Math.Sin(theta) * Stop[axis]))];
            at[Normal] = point.B;
            return at;
        }

        /// <summary>The direction out of the solid at the angle <paramref name="theta"/> of a side of the profile whose outward normal
        /// in the plane of the profile is (<paramref name="a"/>, <paramref name="b"/>): out to the side where A grows is nearer the
        /// centre by <c>Q</c>.</summary>
        public double[] Outward(double theta, double a, double b)
        {
            double[] outward = [.. Enumerable.Range(0, 3).Select(axis => -Q * a * (Math.Cos(theta) * Start[axis] + Math.Sin(theta) * Stop[axis]))];
            outward[Normal] += b;
            return outward;
        }

        /// <summary>How far a point is from the centre in the plane of the arc, and the angle it is at from where the arc starts.</summary>
        public (double Radial, double Theta) Locate(double[] point)
        {
            double[] d = [.. Enumerable.Range(0, 3).Select(axis => axis == Normal ? 0 : point[axis] - Centre[axis])];
            double along = d[0] * Start[0] + d[1] * Start[1] + d[2] * Start[2], to = d[0] * Stop[0] + d[1] * Stop[1] + d[2] * Stop[2];
            return (Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]), Math.Atan2(to, along));
        }
    }

    private static Ring? RingAt(FamilySweep sweep, IReadOnlyList<double> positions, int corner)
    {
        if (sweep.Bends.Count == 0 || sweep.Bends[corner] < 0) return null;
        var vertex = sweep.Path[corner];
        double radius = positions[sweep.Bends[corner]];
        if (LeansAt(sweep, corner))
        {
            // An arc of any turn tangent to both legs: its centre is the radius from each, on the side the path turns to, and it
            // starts and stops the setback short of the corner.
            var (first, second) = (Run(sweep, positions, corner - 1), Run(sweep, positions, corner));
            double dot = Dot(first, second);
            double[] cross = Cross(first, second);
            double turning = cross[sweep.Normal], size = Norm(cross);
            double setback = Setback(sweep, positions, corner);
            // Across the first leg, to where the path turns: the way the normal crossed with the leg points when it turns that way.
            var toward = SideOf(sweep, positions, corner - 1).Select(component => Math.Sign(turning) * component).ToArray();
            var meet = Corner(sweep, positions, corner);
            double[] middle = [.. Enumerable.Range(0, 3).Select(axis => meet[axis] - first[axis] * setback + toward[axis] * radius)];
            return new(sweep.Normal, middle, radius, [.. toward.Select(component => -component)], first, Math.Sign(turning), Math.Atan2(size, dot));
        }
        var (before, after) = (sweep.Steps[(corner + sweep.Steps.Count - 1) % sweep.Steps.Count], sweep.Steps[corner]);
        double[] centre = [positions[vertex.X], positions[vertex.Y], positions[vertex.Z]], start = new double[3], stop = new double[3];
        centre[before.Axis] -= before.Way * radius;
        centre[after.Axis] += after.Way * radius;
        start[after.Axis] = -after.Way;
        stop[before.Axis] = before.Way;
        return new(sweep.Normal, centre, radius, start, stop, Side(sweep.Normal, before).Way * after.Way, Math.PI / 2);
    }

    /// <summary>The arc that is the whole path, when it is: it starts where the profile stands, the centre is across the path from
    /// there as <see cref="FamilyTurn.Centre"/> says, and it turns through the angle the model gives.</summary>
    private static Ring? TurnRing(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        if (sweep.Turn is not { } turn) return null;
        var (leaves, vertex) = (sweep.Steps[0], sweep.Path[0]);
        double radius = positions[turn.Radius];
        double[] centre = [positions[vertex.X], positions[vertex.Y], positions[vertex.Z]], start = new double[3], stop = new double[3];
        centre[turn.Centre.Axis] += turn.Centre.Way * radius;
        start[turn.Centre.Axis] = -turn.Centre.Way;
        stop[leaves.Axis] = leaves.Way;
        if (turn.Mid)
        {
            // The corner is the middle of the arc: it starts half the angle back, which turns both directions by that much.
            double half = positions[turn.Angle] / 2, cos = Math.Cos(half), sin = Math.Sin(half);
            (start, stop) = ([.. start.Select((m, axis) => cos * m - sin * stop[axis])], [.. start.Select((m, axis) => sin * m + cos * stop[axis])]);
        }
        return new(sweep.Normal, centre, radius, start, stop, Side(sweep.Normal, leaves).Way * turn.Centre.Way, positions[turn.Angle]);
    }

    /// <summary>The arcs of the path whose profile is carried round: one for each corner a quarter arc rounds, or the one that is
    /// the whole path.</summary>
    private static IEnumerable<Ring> Rings(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        var rings = new List<Ring>();
        if (TurnRing(sweep, positions) is { } turned) rings.Add(turned);
        for (int corner = 0; corner < sweep.Bends.Count; corner++)
            if (RingAt(sweep, positions, corner) is { } ring) rings.Add(ring);
        return rings;
    }

    /// <summary>How far a leg of the path runs between the arcs that round its ends, or the corners it meets at.</summary>
    private static double Length(FamilySweep sweep, IReadOnlyList<double> positions, int segment)
    {
        var step = sweep.Steps[segment];
        int next = (segment + 1) % sweep.Path.Count;
        double[] from = Corner(sweep, positions, segment), to = Corner(sweep, positions, next);
        double length;
        if (SlantOf(sweep, segment) != null)
        {
            var run = Run(sweep, positions, segment);
            length = Enumerable.Range(0, 3).Sum(axis => (to[axis] - from[axis]) * run[axis]);
        }
        else length = (to[step.Axis] - from[step.Axis]) * step.Way;
        if (sweep.Bends.Count == 0) return length;
        return length - Setback(sweep, positions, segment) - Setback(sweep, positions, next);
    }

    // A leg between two arcs that meet, or the one before an arc that starts the path: it has no length and no faces. Nor has the
    // one step of a path that is an arc and nothing else.
    private static bool Empty(FamilySweep sweep, IReadOnlyList<double> positions, int segment) =>
        sweep.Turn != null || sweep.Bends.Count > 0 && Math.Abs(Length(sweep, positions, segment)) <= Tolerance;

    private static (List<GeoFace> Flat, List<GeoFace> Curved) Build(FamilySweep sweep, IReadOnlyList<double> positions, int facetsPerTurn,
        List<FamilyFaceKey>? flatKeys = null, List<FamilyFaceKey>? curvedKeys = null)
    {
        var outlines = Profile(sweep, positions, facetsPerTurn);
        var inside = FamilyContourChecks.Nesting([.. outlines.Select(outline => outline.Points)]);
        var depth = Enumerable.Range(0, outlines.Count)
            .Select(loop => Enumerable.Range(0, outlines.Count).Count(other => inside[other, loop])).ToArray();
        // Outer loops run counter-clockwise and holes clockwise, seen along the segment the profile is drawn on.
        for (int loop = 0; loop < outlines.Count; loop++)
        {
            var (points, segments) = outlines[loop];
            int count = points.Length;
            int turn = Math.Sign(Enumerable.Range(0, count)
                .Sum(i => points[i].U * points[(i + 1) % count].V - points[(i + 1) % count].U * points[i].V));
            if (turn == (depth[loop] % 2 == 0 ? 1 : -1)) continue;
            outlines[loop] = ([.. points.AsEnumerable().Reverse()], [.. Enumerable.Range(0, count).Select(i => segments[(2 * count - 2 - i) % count])]);
        }

        var flat = new List<GeoFace>();
        var curved = new List<GeoFace>();
        int steps = sweep.Steps.Count;
        // The end of the path that is an arc and nothing else is where the arc stops, across it.
        var turned = TurnRing(sweep, positions);
        if (!sweep.Closed)
            foreach (var (segment, corner, way) in new[] { (0, 0, -1), (steps - 1, steps, 1) })
            {
                var normal = new double[3];
                if (SlantOf(sweep, segment) != null) normal = [.. Run(sweep, positions, segment).Select(component => way * component)];
                else normal[sweep.Steps[segment].Axis] = way * sweep.Steps[segment].Way;
                // The cap at the stop of the ring; at its start too where the corner is the middle of the arc.
                bool ringed = turned != null && (way > 0 || sweep.Turn!.Value.Mid);
                if (ringed && way > 0) normal = turned!.Tangent(turned.Angle);
                else if (ringed) normal = [.. turned!.Tangent(0).Select(component => -component)];
                for (int loop = 0; loop < outlines.Count; loop++)
                {
                    if (depth[loop] % 2 != 0) continue;
                    List<double[]> Ring(int of)
                    {
                        var ring = outlines[of].Points.Select(point => ringed
                            ? turned!.At(way > 0 ? turned.Angle : 0, point) : At(sweep, positions, corner, point)).ToList();
                        if (way < 0) ring.Reverse();
                        return ring;
                    }
                    var holes = Enumerable.Range(0, outlines.Count)
                        .Where(hole => inside[loop, hole] && depth[hole] == depth[loop] + 1).Select(Ring).ToList();
                    var outer = Ring(loop);
                    flatKeys?.Add(new(way < 0 ? FamilyFaceKind.StartCap : FamilyFaceKind.EndCap, loop));
                    if (!sweep.CapsTurned.HasFlag(way < 0 ? FamilyEnds.Start : FamilyEnds.End))
                        flat.Add(Face(outer, (double[])normal.Clone(), holes));
                    else
                    {
                        // As the file stores them, looking into the solid: the normal and the way the rings run are the other way round.
                        outer.Reverse();
                        foreach (var hole in holes) hole.Reverse();
                        flat.Add(Face(outer, [.. normal.Select(component => -component)], holes));
                    }
                }
            }

        var planes = new List<(double[] Normal, double At, List<List<double[]>> Pieces, List<FamilyFaceKey> Keys)>();
        for (int segment = 0; segment < steps; segment++)
        {
            var (side, way) = Side(sweep.Normal, sweep.Steps[segment]);
            if (Empty(sweep, positions, segment)) continue;
            bool leans = SlantOf(sweep, segment) != null;
            double[] across = leans ? SideOf(sweep, positions, segment) : [];
            for (int loop = 0; loop < outlines.Count; loop++)
            {
                var (points, segments) = outlines[loop];
                for (int i = 0; i < points.Length; i++)
                {
                    var (p, q) = (points[i], points[(i + 1) % points.Length]);
                    double a = q.U - p.U, b = q.V - p.V, length = Math.Sqrt(a * a + b * b);
                    List<double[]> quad = [End(sweep, positions, segment, true, p), End(sweep, positions, segment, true, q),
                        End(sweep, positions, segment, false, q), End(sweep, positions, segment, false, p)];
                    var normal = new double[3];
                    // Across a side along an axis the part of the normal stays +0, not -0.
                    if (leans)
                    {
                        if (b != 0) for (int axis = 0; axis < 3; axis++) normal[axis] = across[axis] * b / length;
                    }
                    else if (b != 0) normal[side] = way * b / length;
                    if (a != 0) normal[sweep.Normal] = -a / length;
                    var origin = new FamilyFaceKey(FamilyFaceKind.Side, loop, segments[i], segment);
                    if (sweep.Arcs?[loop][segments[i]] is { } arcSide)
                    {
                        // The file stores the facets of an ellipse as flat faces, with no surface they lie on.
                        (arcSide.RadiusV == null ? curved : flat).Add(Face(quad, normal, []));
                        (arcSide.RadiusV == null ? curvedKeys : flatKeys)?.Add(origin);
                        continue;
                    }
                    // A line of the profile sweeps a plane along each leg: the one it sweeps level with the plane of the path is
                    // the same along all of them.
                    double at = normal[0] * quad[0][0] + normal[1] * quad[0][1] + normal[2] * quad[0][2];
                    int found = planes.FindIndex(plane => Close(plane.Normal, normal) && Math.Abs(plane.At - at) <= Tolerance);
                    if (found < 0)
                    {
                        found = planes.Count;
                        planes.Add((normal, at, [], []));
                    }
                    planes[found].Pieces.Add(quad);
                    planes[found].Keys.Add(origin);
                }
            }
        }
        // Round each corner an arc of the path rounds the profile is carried on a quarter turn, in flat facets; along an arc that is
        // the whole path, as far as it turns. Cut as the file cuts it, each arc of the profile has its own divisions. Cut smooth,
        // every corner is on the surface and all the arcs have the divisions of the finest edge: corners on chords beside them
        // would show as grooves along the edges. Shown, no division turns more than the faces of the file are smoothed to.
        bool chords = sweep.RingsByRule && facetsPerTurn == 0;
        int ringAt = steps - 1;
        foreach (var ring in Rings(sweep, positions))
        {
            ringAt++;
            // The edge swept from a corner of the profile is cut by its radius.
            int Edge((double U, double V) point) => ArcDivisions(ring.Angle, ring.Radius - ring.Q * point.U);
            int divisions = sweep.RingsByRule && !chords ? SmoothDivisions(ring.Angle, [.. outlines.SelectMany(outline =>
                    Joints(outline.Segments).Select(corner => Edge(outline.Points[corner]))).Distinct()]) : ring.Divisions;
            if (divisions > MaxDivisions) return ([], []);
            var even = Enumerable.Range(0, divisions + 1).Select(division => ring.Angle * division / divisions).ToArray();
            for (int loop = 0; loop < outlines.Count; loop++)
            {
                var (points, segments) = outlines[loop];
                int count = points.Length;
                var starts = chords ? Joints(segments).ToArray() : [];
                var own = new int[count];
                foreach (int corner in starts) own[corner] = Edge(points[corner]);
                if (starts.Any(corner => own[corner] > MaxDivisions)) return ([], []);
                var cuts = starts.Select((corner, at) => (Arc: segments[corner], Lines: Lines(ring.Angle, own[corner], own[starts[(at + 1) % starts.Length]])))
                    .ToDictionary(cut => cut.Arc, cut => cut.Lines);
                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count;
                    var (p, q) = (points[i], points[next]);
                    double a = q.U - p.U, b = q.V - p.V, length = Math.Sqrt(a * a + b * b);
                    // A line of the profile carried round an arc sweeps a ring in a plane (it is square to the axis of the arc), a
                    // cylinder (parallel to it) or a cone; the ring is a face of the plane its legs sweep, the others are facets.
                    bool ringed = sweep.Arcs?[loop][segments[i]] == null && a != 0 && Math.Abs(b) <= Tolerance;
                    var lines = chords ? cuts[segments[i]] : even;
                    for (int division = 0; division + 1 < lines.Length; division++)
                    {
                        double from = lines[division], to = lines[division + 1];
                        List<double[]> quad = [ring.Corner(from, p, own[i]), ring.Corner(from, q, own[next]),
                            ring.Corner(to, q, own[next]), ring.Corner(to, p, own[i])];
                        // The normal is the one across the diagonals (on chords of two divisions a facet is not quite flat), turned out of the solid.
                        double[] across = Cross(Difference(quad[2], quad[0]), Difference(quad[3], quad[1]));
                        var outward = ring.Outward((from + to) / 2, b / length, -a / length);
                        double sign = Math.Sign(across[0] * outward[0] + across[1] * outward[1] + across[2] * outward[2]);
                        double size = Math.Sqrt(across[0] * across[0] + across[1] * across[1] + across[2] * across[2]);
                        double[] facing = [.. across.Select(component => sign * component / size)];
                        var origin = new FamilyFaceKey(FamilyFaceKind.Side, loop, segments[i], ringAt);
                        if (!ringed)
                        {
                            curved.Add(Face(quad, facing, []));
                            curvedKeys?.Add(origin);
                            continue;
                        }
                        // Square to the axis, the normal is the axis exactly.
                        facing = new double[3];
                        facing[sweep.Normal] = Math.Sign(across[sweep.Normal]) * sign;
                        double at = facing[sweep.Normal] * quad[0][sweep.Normal];
                        int found = planes.FindIndex(plane => Close(plane.Normal, facing) && Math.Abs(plane.At - at) <= Tolerance);
                        if (found < 0)
                        {
                            found = planes.Count;
                            planes.Add((facing, at, [], []));
                        }
                        planes[found].Pieces.Add(quad);
                        planes[found].Keys.Add(origin);
                    }
                }
            }
        }
        foreach (var (normal, _, pieces, keys) in planes)
        {
            var made = Joined(pieces, normal).ToList();
            flat.AddRange(made);
            flatKeys?.AddRange(made.Select(_ => keys[0]));
        }
        return (flat, curved);
    }

    // The divisions of a ring cut smooth, no division turning more than the faces of the file are smoothed to. Where every edge is
    // cut in the same number of divisions, the corners of the file stay corners: the divisions are a multiple of that number, so
    // that no corner of the file is off the surface between two of ours. Edges cut differently have no division in common that
    // is worth its faces (the least common multiple is a multiple of the finest), so the finest edge's divisions are refined alone.
    private static int SmoothDivisions(double angle, IReadOnlyList<int> edges)
    {
        int needed = (int)Math.Ceiling(angle / SurfaceRefinement.MaxAngle - 1e-9);
        if (edges.Count != 1) return Math.Max(needed, edges.Max());
        int own = edges[0], multiple = (needed + own - 1) / own * own;
        return multiple <= MaxDivisions ? multiple : Math.Max(needed, own);
    }

    // The corners of a loop where one arc of the profile ends and the next starts, which are swept into edges.
    private static IEnumerable<int> Joints(int[] segments) => Enumerable.Range(0, segments.Length)
        .Where(i => segments[i] != segments[(i + segments.Length - 1) % segments.Length]);

    private static double[] Difference(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];

    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double Norm(double[] a) => Math.Sqrt(Dot(a, a));

    /// <summary>The faces that pieces of one plane make: the sides two of them share, run both ways, go, and what is left runs
    /// round the faces and their holes.</summary>
    private static IEnumerable<GeoFace> Joined(List<List<double[]>> pieces, double[] normal)
    {
        var sides = new List<(double[] From, double[] To)>();
        foreach (var piece in pieces)
            for (int i = 0; i < piece.Count; i++)
            {
                var (from, to) = (piece[i], piece[(i + 1) % piece.Count]);
                // A side of no length is no side: a piece squeezed to a line (a profile that runs to where the legs meet) has two.
                if (Close(from, to)) continue;
                int back = sides.FindIndex(side => Close(side.From, to) && Close(side.To, from));
                if (back >= 0) sides.RemoveAt(back);
                else sides.Add((from, to));
            }
        var rings = new List<List<double[]>>();
        while (sides.Count > 0)
        {
            var (from, to) = sides[0];
            sides.RemoveAt(0);
            List<double[]> ring = [from];
            while (!Close(to, ring[0]))
            {
                int next = sides.FindIndex(side => Close(side.From, to));
                ring.Add(to);
                to = sides[next].To;
                sides.RemoveAt(next);
            }
            rings.Add(ring);
        }
        // Seen along the largest part of the normal the plane is flattened, not folded.
        int axis = Enumerable.Range(0, 3).MaxBy(i => Math.Abs(normal[i]));
        int u = (axis + 1) % 3, v = (axis + 2) % 3, way = Math.Sign(normal[axis]);
        var flat = rings.Select(ring => ring.Select(point => (U: point[u], V: point[v])).ToArray()).ToList();
        var area = flat.Select(ring => Enumerable.Range(0, ring.Length)
            .Sum(i => ring[i].U * ring[(i + 1) % ring.Length].V - ring[(i + 1) % ring.Length].U * ring[i].V)).ToList();
        var inside = FamilyContourChecks.Nesting(flat);
        var outer = Enumerable.Range(0, rings.Count).Where(ring => area[ring] * way > 0).ToList();
        // A hole is of the smallest face round it.
        var holeOf = Enumerable.Range(0, rings.Count).Except(outer).ToDictionary(hole => hole,
            hole => outer.Where(ring => inside[ring, hole]).OrderBy(ring => Math.Abs(area[ring])).First());
        return outer.Select(ring => Face(rings[ring], (double[])normal.Clone(),
            holeOf.Where(hole => hole.Value == ring).Select(hole => rings[hole.Key]).ToList()));
    }

    private static GeoFace Face(List<double[]> outer, double[] normal, List<List<double[]>> holes)
    {
        var face = new GeoFace((double[])outer[0].Clone(), normal) { OuterVertices = outer };
        if (holes.Count > 0) face.InnerVertices = holes;
        return face;
    }

    /// <summary>The outlines of the loops of the profile, cut as <see cref="FamilyContourChecks.Between"/> says, in A, which is
    /// U here, and B, which is V.</summary>
    private static List<((double U, double V)[] Points, int[] Segments)> Profile(FamilySweep sweep, IReadOnlyList<double> positions,
        int facetsPerTurn)
    {
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along;
        bool sideFirst = (along + 1) % 3 == across;
        var (_, way) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = ProfileAcross(sweep, positions, across);
        return [.. FamilyContourChecks.Outlines(sweep.Loops, sweep.Arcs, along, positions, facetsPerTurn).Select(outline =>
            (outline.Points.Select(point =>
            {
                var (m, b) = sideFirst ? (point.U, point.V) : (point.V, point.U);
                return (U: way * (m - origin), V: b);
            }).ToArray(), outline.Segments))];
    }

    /// <summary>The point of the profile at <paramref name="corner"/> of the path: as far to the side of each segment that meets
    /// there as the profile has it, so that at a mitre it is on both.</summary>
    private static double[] At(FamilySweep sweep, IReadOnlyList<double> positions, int corner, (double A, double B) point)
    {
        double[] at = Corner(sweep, positions, corner);
        at[sweep.Normal] = point.B;
        int count = sweep.Steps.Count;
        // Segment corner - 1 ends there and segment corner starts there.
        var meeting = new[] { corner - 1, corner }.Where(segment => sweep.Closed || segment >= 0 && segment < count).ToList();
        if (meeting.Any(segment => SlantOf(sweep, segment) != null))
        {
            // A leg along no axis ends the path here, or meets the next at a mitre: the point is point.A from both, so it is on
            // the sum of the two sides over one more than the cosine between them (the sides turn as the legs do).
            if (meeting.Count == 2 && meeting.All(segment => SlantOf(sweep, (segment + count) % count) is not { Own: false, Tangent: null }))
            {
                var (one, other) = (SideOf(sweep, positions, meeting[0]), SideOf(sweep, positions, meeting[1]));
                double scale = point.A / (1 + Dot(one, other));
                for (int axis = 0; axis < 3; axis++) at[axis] += scale * (one[axis] + other[axis]);
                return at;
            }
            if (meeting.Count != 1) throw new InvalidOperationException("A mitre of a leg along no axis.");
            var side = SideOf(sweep, positions, meeting[0]);
            for (int axis = 0; axis < 3; axis++) at[axis] += point.A * side[axis];
            return at;
        }
        foreach (int segment in meeting)
        {
            var (side, way) = Side(sweep.Normal, sweep.Steps[(segment + count) % count]);
            at[side] += way * point.A;
        }
        return at;
    }

    /// <summary>The point of the profile where a leg of the path starts or stops. At a corner an arc rounds the leg stops (and the
    /// next starts) the radius of the arc short of the corner, square across, and only this leg puts the profile to its side; at
    /// any other it is <see cref="At"/>.</summary>
    private static double[] End(FamilySweep sweep, IReadOnlyList<double> positions, int segment, bool start, (double A, double B) point)
    {
        int corner = (start ? segment : segment + 1) % sweep.Path.Count;
        if (sweep.Bends.Count == 0 || sweep.Bends[corner] < 0) return At(sweep, positions, corner, point);
        var step = sweep.Steps[segment];
        double[] at = Corner(sweep, positions, corner);
        if (LeansAt(sweep, corner))
        {
            // Where the arc of any turn starts or stops on this leg, short of the corner by its setback.
            var run = Run(sweep, positions, segment);
            double setback = Setback(sweep, positions, corner);
            for (int axis = 0; axis < 3; axis++) at[axis] += (start ? 1 : -1) * run[axis] * setback;
            at[sweep.Normal] = point.B;
            var across = SideOf(sweep, positions, segment);
            for (int axis = 0; axis < 3; axis++) at[axis] += across[axis] * point.A;
            return at;
        }
        at[step.Axis] += (start ? 1 : -1) * step.Way * positions[sweep.Bends[corner]];
        at[sweep.Normal] = point.B;
        var (side, way) = Side(sweep.Normal, step);
        at[side] += way * point.A;
        return at;
    }

    private static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;

    private static bool Close(double[] a, double[] b) =>
        Math.Abs(a[0] - b[0]) <= Tolerance && Math.Abs(a[1] - b[1]) <= Tolerance && Math.Abs(a[2] - b[2]) <= Tolerance;
}
