using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>Reads the <see cref="FamilyRecords"/> of a family document: what places its forms, as the records of its
/// elements and of the family say it. A record that is not read as expected is named in
/// <see cref="FamilyRecords.UnsupportedContent"/>.</summary>
internal static class FamilyRelationReader
{
    /// <summary>The parameters that the associations of one element give nothing but materials and, where it is one that
    /// <paramref name="draws"/>, its visibility.</summary>
    internal static HashSet<long> DrawnOnly(IEnumerable<FamilyAssociation> associations, bool draws) => associations
        .GroupBy(association => association.FamilyParameterId)
        .Where(group => group.All(association => association.ElementPropertyId == (long)BuiltInParameter.MATERIAL_ID_PARAM
            || draws && association.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM))
        .Select(group => group.Key).ToHashSet();

    /// <summary>By geometry tag, the faces (<c>[5, face, number]</c>, the face tag not 0) and the edges (<c>[3, edge, number]</c>)
    /// of forms among the histories of a symbol. A tag given two of them is given none.</summary>
    internal static Dictionary<int, FamilyFormPart> FormParts(IEnumerable<(int Tag, bool Edge, IReadOnlyList<long> Keys)> history)
    {
        var parts = new Dictionary<int, FamilyFormPart>();
        var twice = new HashSet<int>();
        foreach (var (tag, edge, keys) in history)
        {
            if (keys.Count != 3 || (edge ? keys[0] != 3 : keys[0] != 5 || keys[1] == 0)) continue;
            var part = new FamilyFormPart(keys[2], (int)keys[1], edge);
            if (!parts.TryAdd(tag, part) && parts[tag] != part) twice.Add(tag);
        }
        foreach (int tag in twice) parts.Remove(tag);
        return parts;
    }

    /// <summary>The records of the family <paramref name="ownerId"/> (its id in the file) among
    /// <paramref name="elements"/>; null when the records of the file cannot be read.</summary>
    internal static FamilyRecords? Read(RootStorage root, IReadOnlyDictionary<int, Element> elements, ElementIdMap? ids,
        long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, IReadOnlyList<FamilyElementFacts> facts, int block = 0)
    {
        try
        {
            return new Reader(root, elements, ids, ownerId, currentCopies, block).Read(facts) is { } records
                ? WithoutMeasuring(records, root, ids, ownerId, currentCopies, block) : null;
        }
        catch (Exception ex) when (ex is RvtWriteRefusedException or Unread || MalformedInput.Is(ex)) { return null; }
    }

    /// <summary>The records without the dimensions that only measure: those labelled with reporting parameters. Such a dimension
    /// holds nothing, and the number a type stores for its parameter is whatever was measured last. Kept where a formula or an
    /// association reads the parameter, as that number then matters.</summary>
    private static FamilyRecords WithoutMeasuring(FamilyRecords records, RootStorage root, ElementIdMap? ids, long ownerId,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block)
    {
        bool labelled = records.Dimensions.Any(dimension => dimension.ParameterIds.Any(id => id != -1))
            || records.RadialDimensions?.Any(radial => radial.ParameterId != -1) == true
            || records.AngularDimensions?.Any(angular => angular.ParameterId != -1) == true;
        if (!labelled) return records;
        return FamilyFormulas.Read(root, ownerId, ids, currentCopies, block).Formulas is { } formulas
            ? WithoutMeasuring(records, formulas, id => LocalKey(ids, id)) : records;
    }

    // The document-local key of a parameter id, as the labels and associations of the records hold it; null for an id
    // with no key. Mirrors the key of a parameter in the reader (ParameterKey), but keeps unresolved ids apart.
    private static long? LocalKey(ElementIdMap? ids, long id)
    {
        if (id <= 0) return id;
        if (ids != null) return ids.TryGetKey(id, out int key) ? key : null;
        return id <= int.MaxValue ? id : null;
    }

    /// <param name="keyOf">The local key of a source parameter id, null when it has none. The reporting parameters and the
    /// formula references are source ids, while the labels and associations hold local keys.</param>
    internal static FamilyRecords WithoutMeasuring(FamilyRecords records, FamilyFormulas formulas, Func<long, long?>? keyOf = null)
    {
        keyOf ??= id => id;
        var given = records.Associations.Concat(records.Symbols?.SelectMany(symbol => symbol.Associations) ?? [])
            .Select(association => association.FamilyParameterId).ToHashSet();
        // Formulas are checked on source ids; the labels that are dropped are matched by their local keys.
        var measured = formulas.Reporting.Where(id => !formulas.Reads(id))
            .Select(id => keyOf(id)).OfType<long>().Where(key => !given.Contains(key)).ToHashSet();
        if (measured.Count == 0) return records;
        static bool Unlocked(long flags) => flags == FamilyRules.UnlockedSegmentFlag;
        var dropped = records.Dimensions.Where(dimension => dimension.ParameterIds.Count > 0
                && dimension.ParameterIds.All(measured.Contains) && dimension.SegmentFlags.All(Unlocked))
            .Select(dimension => dimension.Id)
            .Concat((records.RadialDimensions ?? []).Where(radial => measured.Contains(radial.ParameterId) && Unlocked(radial.SegmentFlags))
                .Select(radial => radial.Id))
            // A dimension of several segments is one record for each segment, all with its id: it is dropped whole.
            .Concat((records.AngularDimensions ?? []).GroupBy(angular => angular.Id)
                .Where(group => group.All(angular => measured.Contains(angular.ParameterId) && Unlocked(angular.SegmentFlags)))
                .Select(group => group.Key))
            .ToHashSet();
        return records with
        {
            Dimensions = [.. records.Dimensions.Where(dimension => !dropped.Contains(dimension.Id))],
            RadialDimensions = records.RadialDimensions?.Where(radial => !dropped.Contains(radial.Id)).ToList(),
            AngularDimensions = records.AngularDimensions?.Where(angular => !dropped.Contains(angular.Id)).ToList(),
            // What a dropped dimension refers to is no relation either. Its family stays named: a group tells what its members
            // are by the records that refer from them.
            Referrers = [.. records.Referrers.Where(referrer => !dropped.Contains(referrer.RecordId) || referrer.Field == "Element.m_famId")],
        };
    }

    private sealed class Unread(string detail) : Exception(detail);

    private const double OnCurveFit = 1e-5;

    // Whether a point lies on a straight line or an arc of a sketch.
    internal static bool OnCurve(FamilySketchLine line, double[] point)
    {
        if (line.IsStraight && line.Arc == null && line.Ellipse == null)
        {
            double[] run = [.. Enumerable.Range(0, 3).Select(i => line.End[i] - line.Start[i])];
            double length = run.Sum(x => x * x);
            double at = length > 0 ? Math.Clamp(Enumerable.Range(0, 3).Sum(i => (point[i] - line.Start[i]) * run[i]) / length, 0, 1) : 0;
            return Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(point[i] - (line.Start[i] + at * run[i]), 2))) <= OnCurveFit;
        }
        if (line.Arc is not { } arc || !double.IsFinite(arc.Radius) || arc.Radius <= 0) return false;
        double sweep = arc.EndAngle - arc.StartAngle;
        if (!double.IsFinite(sweep)) return false;
        double[] from = [.. Enumerable.Range(0, 3).Select(i => point[i] - arc.Center[i])];
        double[] across = [arc.XAxis[1] * arc.YAxis[2] - arc.XAxis[2] * arc.YAxis[1], arc.XAxis[2] * arc.YAxis[0] - arc.XAxis[0] * arc.YAxis[2],
            arc.XAxis[0] * arc.YAxis[1] - arc.XAxis[1] * arc.YAxis[0]];
        if (Math.Abs(from.Zip(across, (a, b) => a * b).Sum()) > OnCurveFit || Math.Abs(Math.Sqrt(from.Sum(x => x * x)) - arc.Radius) > OnCurveFit) return false;
        double angle = Math.Atan2(from.Zip(arc.YAxis, (a, b) => a * b).Sum(), from.Zip(arc.XAxis, (a, b) => a * b).Sum());
        double turned = ((Math.Sign(sweep) * (angle - arc.StartAngle)) % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI);
        return turned <= Math.Abs(sweep) + OnCurveFit / arc.Radius || 2 * Math.PI - turned <= OnCurveFit / arc.Radius;
    }

    /// <summary>The only profile curve on whose turned surface all corners of a stored face tag lie, if there is one.</summary>
    internal static int? TurnedProfileCurve(IReadOnlyList<double[]> corners, IReadOnlyList<FamilySketchLine> profile,
        double[] origin, double[] along, double[] across)
    {
        if (corners.Count == 0) return null;
        // Each corner may come from either side of the axis in the sketch plane.
        var places = corners.Select(corner =>
        {
            double at = Enumerable.Range(0, 3).Sum(i => (corner[i] - origin[i]) * along[i]);
            double[] rest = [.. Enumerable.Range(0, 3).Select(i => corner[i] - origin[i] - at * along[i])];
            double radius = Math.Sqrt(rest.Sum(x => x * x));
            return new[] { 1.0, -1 }.Select(side => Enumerable.Range(0, 3).Select(i => origin[i] + at * along[i] + side * radius * across[i]).ToArray()).ToList();
        }).ToList();
        return profile.Where(line => places.All(options => options.Any(place => OnCurve(line, place)))).ToList() is [var only] ? only.Id : null;
    }

    // The faces of an element that have a tag: a node the element does not take its shape from holds none of them.
    private static IEnumerable<GeoFace> TaggedFaces(IReadOnlyList<GeoFace> faces)
    {
        bool dropUntaken = faces.Any(face => face.GeometryNode > 0);
        return faces.Where(face => face.GInfoFlags != null && (!dropUntaken || face.GeometryNode >= 0));
    }

    /// <summary>How many facets each face tag has. Where other geometry meets a flat facet the file stores it as several faces in
    /// one plane, which count once: a facet is a plane of its tag, as it is for the one that is cut whole.</summary>
    internal static Dictionary<int, int> FacetCounts(IEnumerable<GeoFace> faces) =>
        faces.GroupBy(face => face.GInfoTag).ToDictionary(group => group.Key, group => PlanesOf(group));

    private const double FacetPlaneFit = 1e-6;

    // Only a face with a unit normal and corners on its plane can be grouped. A curved facet must also be on the same exact surface.
    private static int PlanesOf(IEnumerable<GeoFace> faces)
    {
        var flat = new List<FacetPlane>();
        var curved = new List<FacetPlane>();
        int count = 0;
        foreach (var face in faces)
        {
            if (face.Normal is not { Length: 3 } n || face.OuterVertices is not { Count: >= 3 } ring
                || !n.All(double.IsFinite) || Math.Abs(n[0] * n[0] + n[1] * n[1] + n[2] * n[2] - 1) > FacetPlaneFit
                || ring.Any(corner => corner is not { Length: >= 3 } || !double.IsFinite(corner[0] + corner[1] + corner[2])))
            {
                count++;
                continue;
            }
            double offset = n[0] * ring[0][0] + n[1] * ring[0][1] + n[2] * ring[0][2];
            if (!(Math.Abs(offset) < 1e9) || ring.Any(corner => Math.Abs(n[0] * corner[0] + n[1] * corner[1] + n[2] * corner[2] - offset) > FacetPlaneFit))
            {
                count++;
                continue;
            }
            if (face.Surface is not { } surface)
            {
                flat.Add(new([n[0], n[1], n[2], offset]));
                continue;
            }
            var coordinates = new double[4 + RvtIO.Internal.ExactSurface.MatchCoordinateCount];
            (coordinates[0], coordinates[1], coordinates[2], coordinates[3]) = (n[0], n[1], n[2], offset);
            surface.CopyMatchCoordinates(coordinates.AsSpan(4));
            if (coordinates.All(double.IsFinite)) curved.Add(new(coordinates));
            else count++;
        }
        return count + FacetPlane.Count(flat) + FacetPlane.Count(curved);
    }

    private sealed class FacetPlane(double[] coordinates)
    {
        private readonly double[] _coordinates = coordinates;
        private FacetPlane? _left, _right, _parent;
        private int _axis;
        private bool _representative, _hasRepresentative;

        private static double Fit(int axis) => axis < 4 ? FacetPlaneFit : RvtIO.Internal.ExactSurface.MatchTolerance;

        internal static int Count(List<FacetPlane> planes)
        {
            if (planes.Count <= 1) return planes.Count;
            // Tolerance is not transitive. Pick representatives in coordinate order and never merge through an intermediate plane.
            planes.Sort((a, b) => a._coordinates.AsSpan().SequenceCompareTo(b._coordinates));
            var tree = planes.ToArray();
            var root = Build(tree, 0, tree.Length, null)!;
            int count = 0;
            foreach (var plane in planes)
            {
                if (root.Near(plane._coordinates)) continue;
                plane._representative = true;
                for (FacetPlane? node = plane; node != null && !node._hasRepresentative; node = node._parent)
                    node._hasRepresentative = true;
                count++;
            }
            return count;
        }

        // A balanced range search also splits on surface coordinates when many unrelated surfaces share one plane.
        private static FacetPlane? Build(FacetPlane[] planes, int start, int length, FacetPlane? parent)
        {
            if (length == 0) return null;
            int axis = 0;
            if (length > 1)
            {
                double span = 0;
                for (int dimension = 0; dimension < planes[start]._coordinates.Length; dimension++)
                {
                    double low = planes[start]._coordinates[dimension], high = low;
                    for (int i = start + 1; i < start + length; i++)
                    {
                        double value = planes[i]._coordinates[dimension];
                        low = Math.Min(low, value);
                        high = Math.Max(high, value);
                    }
                    double reach = (high - low) / Fit(dimension);
                    if (reach > span) (axis, span) = (dimension, reach);
                }
                Array.Sort(planes, start, length, Comparer<FacetPlane>.Create((a, b) => a._coordinates[axis].CompareTo(b._coordinates[axis])));
            }
            int middle = start + length / 2;
            var node = planes[middle];
            node._axis = axis;
            node._parent = parent;
            node._left = Build(planes, start, middle - start, node);
            node._right = Build(planes, middle + 1, start + length - middle - 1, node);
            return node;
        }

        private bool Near(double[] point)
        {
            if (!_hasRepresentative) return false;
            if (_representative)
            {
                int i = 0;
                while (i < point.Length && Math.Abs(point[i] - _coordinates[i]) <= Fit(i)) i++;
                if (i == point.Length) return true;
            }
            double delta = point[_axis] - _coordinates[_axis], fit = Fit(_axis);
            return delta <= fit && _left?.Near(point) == true || delta >= -fit && _right?.Near(point) == true;
        }
    }

    // A form no type draws that is computed all the same when a relation names it: a void that no combination holds, or a
    // form not shown at the Fine detail level, of a kind whose faces are computed.
    internal static bool IsUnseenForm(in FamilyElementFacts fact) =>
        fact is { ClassName: "ExtrusionElem" or "RevolutionElem" or "SweepElem" or "BlendElem" or "SweptBlendElem", IsForm: true,
            DrawnInViewsOnly: false, CutByOwnStep: false } && (fact.ShownInFine == false || fact.Cutting && !fact.CombinationMember);

    /// <summary>The voids that cut the form that stands for the face a loaded family is placed on: they are read whether or not a
    /// dimension names them, as the shape of the family is made of them.</summary>
    internal static HashSet<int> StandInVoids(IEnumerable<FamilyElementFacts> facts) =>
        StandInFacts(facts).SelectMany(fact => fact.CutBy!).ToHashSet();

    // The forms that stand for the face a loaded family is placed on, cut by voids of their own.
    private static IEnumerable<FamilyElementFacts> StandInFacts(IEnumerable<FamilyElementFacts> facts) =>
        facts.Where(fact => fact.DrawsNothing && fact.CutBy != null);

    // The forms whose records are read: those that make up the shape, with the voids cut out of it (<c>cuts</c>), and those no
    // type draws that a relation which holds something names, so that they take part in it.
    internal static IEnumerable<FamilyElementFacts> FormsToRead(IEnumerable<FamilyElementFacts> facts,
        IEnumerable<FamilyDimensionRecord> dimensions, IReadOnlySet<int>? cuts = null, IEnumerable<int>? hosts = null)
    {
        var named = dimensions.Where(dimension => !dimension.OnlyShows).SelectMany(dimension => dimension.References)
            .Select(reference => reference.ElementId).Concat(hosts ?? []).ToHashSet();
        var all = facts.ToList();
        var cutting = StandInVoids(all);
        return all.Where(fact => Reader.IsRecomputed(fact) || cuts?.Contains(fact.ElementId) == true
            || named.Contains(fact.ElementId) && IsUnseenForm(fact) || cutting.Contains(fact.ElementId));
    }

    /// <summary>The facets Revit cut the arc <paramref name="arc"/> of a blend into, from the corners of the faces stored on its side:
    /// the corners at the end <paramref name="offset"/> along <paramref name="normal"/> that lie on its circle are the ends of its
    /// facets, one more than the facets. The profiles of a <paramref name="swept"/> blend are drawn where they stand, so the
    /// centre of an arc is at its own end already; any other has it in the sketch plane. 0 where fewer than two ends are found.</summary>
    internal static int FacetsOf(FamilyArc arc, IEnumerable<double[]> corners, double[] origin, double[] normal, double offset, bool swept)
    {
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        var ends = new List<double[]>();
        foreach (var corner in corners)
        {
            double[] flat = [.. corner.Select((x, i) => x - origin[i] - offset * normal[i])];
            if (Math.Abs(Dot(flat, normal)) > 1e-6
                || Math.Abs(Math.Sqrt(flat.Select((x, i) => Math.Pow(x + origin[i] - arc.Center[i] + (swept ? offset * normal[i] : 0), 2)).Sum()) - arc.Radius) > 1e-9
                || ends.Any(other => Enumerable.Range(0, 3).All(i => Math.Abs(other[i] - flat[i]) <= 1e-9)))
                continue;
            ends.Add(flat);
        }
        return ends.Count > 1 ? ends.Count - 1 : 0;
    }

    /// <summary>The faces of a blend of <paramref name="count"/> corners at each end whose corners the file joins by
    /// <paramref name="pairs"/> (corner of the bottom, corner of the top): the pairs are the corners of a closed walk that goes
    /// one corner on along the bottom (a face from that segment of the bottom to the corner of the top) or one on along the top
    /// (a face from that segment of the top to the corner of the bottom), once round both. Null for any other set of pairs.</summary>
    internal static List<FamilyBlendStep>? Staircase(List<(int Bottom, int Top)> pairs, int count)
    {
        var all = pairs.ToHashSet();
        if (all.Count != pairs.Count || pairs.Count != 2 * count || pairs.Any(pair => pair.Bottom < 0 || pair.Bottom >= count
            || pair.Top < 0 || pair.Top >= count))
            return null;
        var steps = new List<FamilyBlendStep>();
        var visited = new HashSet<(int, int)>();
        var at = pairs.Min();
        var first = at;
        do
        {
            visited.Add(at);
            var along = ((at.Bottom + 1) % count, at.Top);
            var up = (at.Bottom, (at.Top + 1) % count);
            // Two ways on make a four-cornered face, which the corners of a blend joined segment to segment have.
            if (all.Contains(along) == all.Contains(up)) return null;
            bool onStart = all.Contains(along);
            steps.Add(new(onStart, onStart ? at.Bottom : at.Top, onStart ? at.Top : at.Bottom));
            at = onStart ? along : up;
        }
        while (at != first && steps.Count <= pairs.Count);
        return at == first && visited.Count == pairs.Count && steps.Count(step => step.OnStart) == count ? steps : null;
    }

    /// <summary>The way the offsets of an extrusion run from a sketch of normal <paramref name="normal"/>: along it, or
    /// against it when the sketch plane is flipped. An extrusion that keeps to the normal of its sketch plane
    /// (<paramref name="facing"/>, else null) also turns about when that plane faces against the sketch. Null when the
    /// plane faces neither way.</summary>
    internal static double[]? ExtrusionWay(double[] normal, bool flipped, double[]? facing)
    {
        double side = facing == null ? 1 : normal.Zip(facing, (a, b) => a * b).Sum();
        if (Math.Abs(Math.Abs(side) - 1) > 1e-6) return null;
        return side < 0 != flipped ? [.. normal.Select(value => -value)] : normal;
    }

    // The planar faces of the stored geometry of a host, which a length can be measured from.
    internal static FamilyHostFace[] HostFaces(IReadOnlyList<GeoFace> faces) =>
        [.. TaggedFaces(faces).Where(face => face.PlaneSurface)
            .Select(face => new FamilyHostFace(face.GInfoTag, face.Origin, face.Normal))];

    /// <summary>The curve an element index of a sketch constraint names among the <paramref name="places"/> of the curves
    /// of the sketch, or null. The index follows four objects of the sketch and its <paramref name="absorbed"/> curves, and
    /// counts the filled places only. Checked against the stored geometry of sketches without points.</summary>
    internal static int? ConstrainedCurve(long element, long absorbed, IReadOnlyList<int?> places)
    {
        long index = element - 4 - absorbed;
        return index >= 0 && index < places.Count
            ? places.Where(place => place != null).Skip((int)index).FirstOrDefault() : null;
    }

    /// <summary>The joins of the ends of the open chains <paramref name="loops"/> that lie at one place, each of them with
    /// exactly one other end of another line; null where an end of a chain meets none or more than one.</summary>
    internal static List<FamilySketchJoint>? JoinByEnds(IReadOnlyList<FamilySketchLine> lines,
        IEnumerable<(IReadOnlyList<FamilyProfileCurve> Curves, bool Closed)> loops)
    {
        var byId = lines.ToDictionary(line => line.Id);
        var free = new List<(int Line, int End, double[] At)>();
        foreach (var (curves, _) in loops.Where(loop => !loop.Closed))
            foreach (var (curve, end) in new[] { (curves[0], curves[0].Reversed ? 1 : 0), (curves[^1], curves[^1].Reversed ? 0 : 1) })
                free.Add((curve.LineId, end, end == 0 ? byId[curve.LineId].Start : byId[curve.LineId].End));
        List<(int Line, int End, double[] At)> Meeting((int Line, int End, double[] At) one) => [.. free.Where(other => other.Line != one.Line
            && Enumerable.Range(0, 3).All(i => Math.Abs(one.At[i] - other.At[i]) <= 1e-6))];
        var made = new List<FamilySketchJoint>();
        foreach (var one in free)
        {
            if (Meeting(one) is not [var other] || Meeting(other) is not [_]) return null;
            if (one.Line < other.Line) made.Add(new(one.Line, one.End, other.Line, other.End));
        }
        return made;
    }

    /// <summary>The face of a member that each face of a combination is, by its tag there. Each step that adds a member lists the
    /// faces it makes with the keys 5, the tag the face has in the member, and the number of the member: the one it has in the group
    /// of the combination (<paramref name="numbers"/>), which counts on when members come and go, or, without such a group, its place
    /// in the order the members were added in. A step that does not read so, or a tag given twice, names no face at all.</summary>
    internal static IReadOnlyDictionary<int, FamilyFaceOrigin>? MemberFaces(
        IEnumerable<(int? Member, List<(int Tag, List<long> Keys)> Entries)> steps, IReadOnlyList<int> members,
        IReadOnlyDictionary<int, long>? numbers)
    {
        var faces = new Dictionary<int, FamilyFaceOrigin>();
        var added = new HashSet<int>();
        foreach (var (member, entries) in steps)
        {
            if (member is not int owner || !members.Contains(owner) || !added.Add(owner)) return null;
            long number = added.Count - 1;
            if (numbers != null && !numbers.TryGetValue(owner, out number)) return null;
            foreach (var (tag, keys) in entries)
                if (keys is not [5, >= 0 and < int.MaxValue and var memberTag, var place] || place != number
                    || !faces.TryAdd(tag, new(owner, (int)memberTag)))
                    return null;
        }
        return faces.Count == 0 ? null : faces;
    }

    /// <summary>The edge of a member that each edge of a combination is, by its tag there, as <see cref="MemberFaces"/> reads
    /// faces but from the keys 3, the tag the edge has in the member, the number of the member and -1. An edge a step lists
    /// otherwise is left out; a tag given twice names no edge at all.</summary>
    internal static IReadOnlyDictionary<int, FamilyFaceOrigin>? MemberEdges(
        IEnumerable<(int? Member, List<(int Tag, List<long> Keys)> Entries)> steps, IReadOnlyList<int> members,
        IReadOnlyDictionary<int, long>? numbers)
    {
        var edges = new Dictionary<int, FamilyFaceOrigin>();
        var added = new HashSet<int>();
        foreach (var (member, entries) in steps)
        {
            if (member is not int owner || !members.Contains(owner) || !added.Add(owner)) return null;
            long number = added.Count - 1;
            if (numbers != null && !numbers.TryGetValue(owner, out number)) return null;
            foreach (var (tag, keys) in entries)
                if (keys is [3, >= 0 and < int.MaxValue and var memberTag, var place, -1] && place == number
                    && !edges.TryAdd(tag, new(owner, (int)memberTag)))
                    return null;
        }
        return edges.Count == 0 ? null : edges;
    }

    /// <summary>A field the reader needs that a class of the schema lacks: another version of Revit may name it otherwise,
    /// and then nothing would be read without a sign of it, so no association would refuse a form. Null when there is
    /// none; a class the schema lacks has no records.</summary>
    internal static string? MissingField(SchemaDocument schema)
    {
        var declared = schema.Classes.ToLookup(c => c.Name);
        return Fields.Concat(WholeArrays)
            .Append("FamDimConstrMgrImpl.m_drivenDimSegs").Append("ElementIdIntPair.m_elementId")
            .Append("ElementIdIntPair." + string.Join('|', PairNumberFields))
            .FirstOrDefault(needed =>
            {
                var (name, fields) = (needed[..needed.IndexOf('.')], needed[(needed.IndexOf('.') + 1)..].Split('|'));
                return declared[name].Any() && !declared[name].Any(c => c.Fields.Any(f => fields.Contains(f.Name)));
            });
    }

    /// <summary>The number of an element and number pair: newer files hold it as <c>m_int64</c>.</summary>
    private static readonly string[] PairNumberFields = ["m_int", "m_int64"];

    /// <summary>The fields read besides the references to elements.</summary>
    private static readonly HashSet<string> Fields =
    [
        "Element.m_famId", "Element.m_locked", "Element.m_pParamValueSetDouble",
        "Dimension.m_flags", "Dimension.m_planeNormal", "AngularDim.m_origin", "AngularDim.m_originIsSet", "AngularDim.m_sectorHasBeenSet",
        "AngularDim.m_pDimArc", "Dimension.m_ArrSegInfo", "DimSegInfo.m_pDimSegInfoBase", "DimSegInfo.m_paramId",
        "DimSegInfo.m_flags", "DimSegValue.m_value", "WitnessRefInfo.m_pWitnessRef", "GeomRef.m_elemId",
        "GeomRef.m_geomTag", "GeomRef.m_subTag", "Alignment.m_constrDir", "LinearConstraint.m_pDimLine",
        "GLine.m_origin", "GLine.m_dirVec", "GCurve.m_endParams", "GInfo.m_tag",
        "GArc.m_xVec", "GArc.m_yVec", "GArc.m_radius", "GArc.m_center", "ArcWitnessRefInfo.m_pWitnessRef", "DimensionStyle.m_dimensionStyleType",
        "VarSketchArcEndAngleConstrObj.m_end", "VarSketchObj.m_objId",
        "CurveElem.m_pCurveDriver", "CurveDriver.m_pCrv", "GroupMembership.m_groupId", "EndInfo.m_elemId",
        "EndInfo.m_joinedEnd", "IndexJoinPair.m_index",
        "DatumPlane.m_pSurface", "Plane.m_origin", "Plane.m_xVec", "Plane.m_yVec", "RefPlaneBase.m_refName",
        "RefPlaneBase.m_definesOrigin",
        "Sketch.m_pPlane", "Sketch.m_sketchPlaneId", "Sketch.m_elemIdsPairSet", "ElementIdPlusIndex.m_elementId",
        "ElementIdPlusIndex.m_index", "CurveHistEntry.m_id", "CurveHist.m_keys",
        "SketchPlane.m_oPlaneRef", "SketchPlane.m_flipZ", "OneElementMovablePlaneRef.m_datumPlaneId",
        "ExtrusionElem.m_alwaysRefPlaneNorm",
        "ExtrusionHelper.m_sketchId", "RevolutionElem.m_sketchId", "RevolutionCurveData.m_axis", "ParamValueDouble.m_paramId", "ParamValueDouble.m_value", "FaceHistEntry.m_id",
        "FaceHist.m_keys", "EdgeHistEntry.m_id", "EdgeHist.m_keys",
        "ParamIdPair.m_famParamId", "ParamIdPair.m_elemPropId",
        "Trf.m_3x3", "Trf.m_or", "InstInfoBase.m_symbolId", "FamilyInstance.m_masterSymbolId", "InsertableInst.m_hostId",
        "FamilySymbol.m_familyId", "Face.m_pSurf", "GeomMaterialMarker.m_geomTag",
    ];

    /// <summary>Whether paint marks on these tags paint nothing on an element whose face history holds <paramref name="faces"/>.
    /// Revit names a face of a combination, or a piece a splitter cuts from one, by its id in that history, and leaves a mark on
    /// any other tag undrawn. Without a history nothing is known, and neither is it of other elements: the faces of a placed
    /// family, for one, are named by the history of its symbol.</summary>
    internal static bool PaintsNothing(string className, IReadOnlyList<long> marks, IReadOnlySet<long> faces) =>
        className == "FamilyGeomCombination" && faces.Count > 0 && !marks.Any(faces.Contains);

    /// <summary>The marks of a combination on pieces of split faces
    /// (<see cref="FamilyCombinationRecord.SplitMarks"/>), from the keys each tag has in its history with the splitter of its step.</summary>
    internal static List<FamilySplitMark>? SplitMarks(IReadOnlyDictionary<long, (List<long> Keys, int? Splitter)> made,
        IReadOnlyList<(long Tag, int Material)> painted)
    {
        // Without a history nothing tells what a mark paints.
        if (made.Count == 0 && painted.Count > 0) return null;
        // A piece a later step parted is no longer one.
        var parted = made.Values.Where(piece => piece.Keys is [20 or 21, _, _]).Select(piece => piece.Keys[1]).ToHashSet();
        var marks = new List<FamilySplitMark>();
        foreach (var (mark, material) in painted)
        {
            long tag = mark;
            // A mark whose tag no step made paints nothing (see PaintsNothing).
            if (!made.TryGetValue(tag, out var piece)) continue;
            if (parted.Contains(tag)) return null;
            var splitters = new List<int>();
            for (int steps = 0; piece.Keys is [20 or 21, var whole, _]; steps++)
            {
                if (piece.Splitter is int splitter) splitters.Add(splitter);
                tag = whole;
                if (steps > made.Count || !made.TryGetValue(tag, out piece)) return null;
            }
            if (piece.Keys is not [5, _, _] || splitters.Count == 0) return null;
            marks.Add(new(material, (int)tag, [.. splitters.Distinct()]) { Tag = (int)mark });
        }
        return marks;
    }

    /// <summary>The fields read of a sweep or a blend besides its references. A schema that lacks one refuses the forms that need
    /// it, so <see cref="MissingField"/> does not ask for them.</summary>
    private static readonly HashSet<string> SweepFields =
    [
        "ProfileData.m_xOffset", "ProfileData.m_yOffset", "ProfileData.m_angle", "ProfileData.m_flippedX", "SweepElem.m_isTrajSegmented", "SweepElem.m_maxSegmentAngle",
        "CurveLoop.m_open", "GroupHelper.m_pElemIdsPairSet", "ProfileRefPlane.m_attachmentPoint", "NamedParam.m_value", "NamedParam.m_int", "NamedParam.m_str",
        "VtxConnections.m_vtxPairSet", "VertexPair.m_pp", "VertexPair.m_qq",
    ];

    /// <summary>The fields read of a linear array besides its references, which <see cref="MissingField"/> does not ask for: a
    /// schema that lacks one refuses the arrays.</summary>
    private static readonly HashSet<string> ArrayFields = ["Pattern.m_num", "Pattern.m_newElementPosition"];

    /// <summary>The fields read of a radial array besides its references, which <see cref="MissingField"/> does not ask for: one
    /// of a schema that lacks them is not read, and what it places is refused where it takes part.</summary>
    private static readonly HashSet<string> RadialArrayFields =
        ["RadialArray.m_num", "RadialArray.m_rotateItems", "RadialArray.m_offset", "RadialArray.m_pDimArc", "RadialArray.m_rotationAngles"];

    /// <summary>The fields read of an ellipse and of what its sketch holds of it, which <see cref="MissingField"/> does not ask
    /// for: an ellipse of a schema that lacks one is read as a curve of no kind, which is refused where it takes part.</summary>
    private static readonly HashSet<string> EllipseFields =
    [
        "GEllipse.m_center", "GEllipse.m_xVec", "GEllipse.m_yVec", "GEllipse.m_xLen", "GEllipse.m_yLen",
        "VarSketchAngleConstrObj.m_angle", "VarSketchAngleConstrObj.m_paramIdx",
    ];

    /// <summary>The fields read of an alignment of two arcs, which <see cref="MissingField"/> does not ask for: one of a schema
    /// that lacks them is not read, and is refused where it takes part.</summary>
    private static readonly HashSet<string> ArcAlignmentFields = ["RadialConstraint.m_distance", "RadialConstraint.m_centerOffset"];

    /// <summary>The field read of a distance constraint of a sketch, which <see cref="MissingField"/> does not ask for: one of a
    /// schema that lacks it is not read as holding a length, and a sketch with such a constraint is refused where it takes part.</summary>
    private static readonly HashSet<string> DistanceFields = ["VarSketchDistConstrObj.m_dist"];

    /// <summary>The counted arrays read whole of a sweep only, which <see cref="MissingField"/> does not ask for either.</summary>
    private static readonly HashSet<string> SweepArrays = ["Path3d.m_curveLoops"];

    /// <summary>The points a dimension keeps for its references, which <see cref="MissingField"/> does not ask for: a schema that
    /// lacks them leaves a dimension along no axis unread, and refuses it.</summary>
    private static readonly HashSet<string> DimensionArrays = ["Dimension.m_refPnts"];

    /// <summary>Counted arrays that are read whole besides the arrays of references to elements.</summary>
    private static readonly HashSet<string> WholeArrays =
        ["ElementExtrusionHelper.m_pCurveLoops", "CurveLoop.m_curves", "VarSketchConstrObj.m_constrElems", "VarSketchConstrObj.m_constrSubTypes", "VarSketch.m_elemRecs", "VarSketch.m_pointRecs",
            "Sketch.m_absorbedCurves", "FamilySymbol.m_refFaces"];

    /// <summary>A loop that is a whole ellipse the sketch holds as one closed curve: the file splits it as it splits a circle, in
    /// two halves, one the sketch numbers as the closed curve (its line) and one it numbers by no element. Returns the tag and a
    /// line of its own (the id of <see cref="FamilySketchLine.HalfId"/>) for each half, of the ellipse of the closed curve, which it
    /// may only turn the other way round (a hole): same centre and semi-axes, the first axis the same and the second the same or
    /// reversed for both. Null for any other loop; the halves must turn a whole turn between them, each leaving where the other stops.</summary>
    internal static List<(int Tag, FamilySketchLine Half)>? HalvesOfEllipse(
        IReadOnlyList<(int Tag, FamilyEllipse? Ellipse, FamilySketchLine? Line)> found)
    {
        if (found.Count != 2 || found.Any(half => half.Ellipse == null) || found.Count(half => half.Line != null) != 1) return null;
        var circle = found.Single(half => half.Line != null).Line!;
        if (circle.Ellipse is not { } whole || Enumerable.Range(0, 3).Any(i => Math.Abs(circle.Start[i] - circle.End[i]) > 1e-6))
            return null;
        static bool Same(double[] a, double[] b, double sign = 1) => Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - sign * b[i]) <= 1e-6);
        bool OfEllipse(FamilyEllipse part) => Math.Abs(part.XRadius - whole.XRadius) <= 1e-6 && Math.Abs(part.YRadius - whole.YRadius) <= 1e-6
            && Same(part.Center, whole.Center) && Same(part.XAxis, whole.XAxis)
            && (Same(part.YAxis, whole.YAxis) || Same(part.YAxis, whole.YAxis, -1));
        static double[] At(FamilyEllipse e, double angle) => [.. Enumerable.Range(0, 3).Select(i => e.Center[i]
            + e.XRadius * Math.Cos(angle) * e.XAxis[i] + e.YRadius * Math.Sin(angle) * e.YAxis[i])];
        var (first, second) = (found[0].Ellipse!, found[1].Ellipse!);
        if (!OfEllipse(first) || !OfEllipse(second) || !Same(first.YAxis, second.YAxis)
            || Math.Abs(Math.Abs(first.EndAngle - first.StartAngle) + Math.Abs(second.EndAngle - second.StartAngle) - 2 * Math.PI) > 1e-6
            || !Same(At(first, first.EndAngle), At(second, second.StartAngle)) || !Same(At(second, second.EndAngle), At(first, first.StartAngle)))
            return null;
        return [.. found.Select((half, index) => (half.Tag, new FamilySketchLine(FamilySketchLine.HalfId(circle.Id, index), circle.SketchId,
            false, At(half.Ellipse!, half.Ellipse!.StartAngle), At(half.Ellipse, half.Ellipse.EndAngle), CircleId: circle.Id, Ellipse: half.Ellipse)))];
    }

    /// <summary>One walked record, with its captured values by the object (slot) that holds them; -1 is the record
    /// itself.</summary>
    internal sealed class Record
    {
        private readonly WideBlockWalker _walker;
        private readonly WideBlockWalker.Walk _walk;
        private readonly ILookup<int, (string Name, WideBlockWalker.Capture Value)> _slots;

        public Record(int key, string className, WideBlockWalker walker, WideBlockWalker.Walk walk)
        {
            (Key, ClassName, _walker, _walk) = (key, className, walker, walk);
            _slots = walk.Captures.ToLookup(c => c.QueueIndex,
                c => (c.Key.StartsWith(WideBlockWalker.AllItemsKeyPrefix, StringComparison.Ordinal)
                    ? c.Key[WideBlockWalker.AllItemsKeyPrefix.Length..] : c.Key, c));
        }

        public int Key { get; }
        public string ClassName { get; }

        public string SlotClass(int slot) =>
            slot < 0 ? ClassName : _walker.Class(_walk.Queue[slot])?.Name ?? "?";

        public IEnumerable<int> Slots => Enumerable.Range(0, _walk.Queue.Count);

        public IEnumerable<(string Name, WideBlockWalker.Capture Value)> In(int slot) => _slots[slot];

        public IEnumerable<(int Slot, string Name, WideBlockWalker.Capture Value)> Values =>
            _slots.SelectMany(group => group.Select(item => (group.Key, item.Name, item.Value)));

        private Unread Missing(string name) => new($"{name} of {ClassName} {Key}");

        public WideBlockWalker.Capture? Find(string name, int slot) =>
            _slots[slot].Where(item => item.Name == name).Select(item => (WideBlockWalker.Capture?)item.Value)
                .FirstOrDefault();

        public long Integer(string name, int slot = -1) => Find(name, slot)?.Integer ?? throw Missing(name);

        public double Real(string name, int slot) => Find(name, slot)?.Real ?? throw Missing(name);

        public double[] Vector(string name, int slot) =>
            [Real(name + "@0", slot), Real(name + "@1", slot), Real(name + "@2", slot)];

        /// <summary>The slot a pointer capture queued.</summary>
        public int Target(WideBlockWalker.Capture pointer) =>
            pointer is { Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: > 0, QueuePosition: >= 0 }
                && pointer.QueuePosition < _walk.Queue.Count && _walk.Queue[pointer.QueuePosition] == pointer.Integer
                ? pointer.QueuePosition : throw Missing(pointer.DeclaringClass + "." + pointer.Field);

        public int Pointer(string name, int slot = -1) => Target(Find(name, slot) ?? throw Missing(name));

        // The point the dimension arc passes through, its centre and radius, and the plane of the angle.
        internal AngleSector? ReadSector()
        {
            if (Find("AngularDim.m_sectorHasBeenSet", -1)?.Integer != 1 || Find("AngularDim.m_originIsSet", -1)?.Integer != 1
                || Find("AngularDim.m_origin@2", -1) == null || Find("Dimension.m_planeNormal@2", -1) == null
                || Find("AngularDim.m_pDimArc", -1) is not { } pointer) return null;
            try
            {
                int slot = Target(pointer);
                return new(Vector("AngularDim.m_origin", -1), Vector("GArc.m_center", slot), Real("GArc.m_radius", slot),
                    Vector("Dimension.m_planeNormal", -1));
            }
            catch (Unread)
            {
                return null;
            }
        }

        /// <summary>The slots of a counted array of pointers, all of them.</summary>
        public int[] Pointers(string name, int slot) =>
            [.. Places(name, slot).Select(place => place ?? throw Missing(name))];

        /// <summary>The places of a counted array of pointers: the slot each one queued, null for an empty one.</summary>
        public int?[] Places(string name, int slot)
        {
            var items = _slots[slot].Where(item => item.Name.StartsWith(name + "@", StringComparison.Ordinal))
                .Select(item => item.Value is { Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: 0 }
                    ? (int?)null : Target(item.Value)).ToArray();
            return items.Length == Integer(name + "#", slot) ? items : throw Missing(name);
        }
    }

    /// <summary>Whether a record can be left unread without a refusal: a material ties nothing of the family, so what its copies
    /// differ in (a fill pattern, say) moves no face. A record of which a copy does not walk exactly, or is of another class, is
    /// not known to be one.</summary>
    internal static bool LeftUnread(string className, bool exact, bool differing) => exact && differing && className == "MaterialElem";

    /// <summary>A reader with <c>profile</c> set reads the document of a loaded profile family, for which the file has no
    /// elements: it takes every record of its block but those that name another family, whose document can have the same
    /// block number.</summary>
    private sealed class Reader(RootStorage root, IReadOnlyDictionary<int, Element> elements, ElementIdMap? ids,
        long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, int block, bool profile = false)
    {
        private IReadOnlyList<LoadedFamily>? _links;
        private readonly Dictionary<(int Block, long OwnerId), (FamilyLoadedFormulas? Formulas, string? NotRead)> _profileFormulas = [];
        private readonly Dictionary<(int Block, long OwnerId),
            (FamilyRecords Records, int SketchId, IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops, Func<long, int?> OfTag, int Unjoined)> _profiles = [];
        private readonly Dictionary<int, Record> _own = [];
        private readonly Dictionary<int, Record> _symbols = [];
        // The extrusions read, which the path of a sweep may be picked from, and the lines of the paths read that are their edges.
        private readonly Dictionary<int, FamilyExtrusionRecord> _readExtrusions = [];
        private readonly Dictionary<int, FamilyEdgeCopy> _edgeCopies = [];
        // The sweeps read (a path may be picked from an edge of one), the lines of the paths read that are their edges, and how to read
        // a sweep that is not read yet.
        private readonly Dictionary<int, FamilySweepRecord> _readSweeps = [];
        private readonly Dictionary<int, FamilySweepEdge> _sweepEdges = [];
        private readonly Dictionary<int, FamilySideEdge> _sideEdges = [];
        private readonly HashSet<int> _sweepsReading = [];
        private Func<int, FamilySweepRecord?> _readSweepOnDemand = _ => null;
        private readonly Dictionary<int, long> _styleTypes = [];
        private readonly List<string> _unsupported = [];
        // The combinations of the family, which name the faces of their members (read once the facts say which there are).
        private IReadOnlyList<FamilyCombinationRecord> _combinations = [];
        /// <summary>A symbol that is not read: a loaded family could follow any parameter through it.</summary>
        private bool _symbolUnread;

        public FamilyRecords? Read(IReadOnlyList<FamilyElementFacts> facts)
        {
            if (TfSchemaReader.Read(root) is not { } schema || MissingField(schema) != null
                || schema.Classes.FirstOrDefault(c => c.Name == "ElementId") is not { Id: var elementId }) return null;
            var formats = new FormatsSchema(schema);
            if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth)
                return null;

            var references = schema.Classes.SelectMany(c => c.Fields
                .Where(f => f.Ref == elementId || Holds(f.Args, elementId)).Select(f => c.Name + "." + f.Name)).ToHashSet();
            var walker = new WideBlockWalker(schema, (c, f) =>
            {
                string name = c.Name + "." + f.Name;
                return references.Contains(name) || WholeArrays.Contains(name) || SweepArrays.Contains(name) || DimensionArrays.Contains(name)
                    || name == "RadialArray.m_rotationAngles"
                    ? WideBlockWalker.AllItemsKeyPrefix + name
                    : Fields.Contains(name) || DistanceFields.Contains(name) || SweepFields.Contains(name) || ArrayFields.Contains(name)
                        || EllipseFields.Contains(name) || ArcAlignmentFields.Contains(name) || RadialArrayFields.Contains(name) ? name : null;
            }, []);
            var entities = EntitySchemaReader.Read(root, schema);
            walker.UseEntitySchemas(entities);

            var bodies = new Dictionary<int, byte[]>();
            var differing = new HashSet<int>();
            // The materials of which another copy is not a material that walks exactly: they cannot be left unread.
            var doubtful = new HashSet<int>();
            // The elements whose copies that differ in payload disagree about whether a type keeps them.
            var placementDiffers = new HashSet<int>();
            byte[]? familyBody = null;
            bool IsMaterial(ReadOnlySpan<byte> body) => walker.Class(BinaryPrimitives.ReadUInt16LittleEndian(body))?.Name == "MaterialElem";
            ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
            {
                if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current)
                    && current != partition) return;
                if (record.Block != block || record.Channel != 102 || record.Body.Length < 2 || record.Owner > long.MaxValue)
                    return;
                if ((long)record.Owner == ownerId) { familyBody ??= record.Body.ToArray(); return; }
                if (Key((long)record.Owner) is not int key || !profile && !elements.ContainsKey(key)) return;
                if (!bodies.TryGetValue(key, out var first)) bodies.Add(key, record.Body.ToArray());
                else if (!record.Body.Span.SequenceEqual(first))
                {
                    differing.Add(key);
                    if (IsMaterial(first) && !(IsMaterial(record.Body.Span) && walker.Run(record.Body.ToArray(), 0, record.Body.Length,
                            BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span)).Exact))
                        doubtful.Add(key);
                    if (!placementDiffers.Contains(key) && !FamilyRecordReader.BothUnplaced(
                            FamilyRecordReader.UnplacedOwner(walker.Run(first, 0, first.Length, BinaryPrimitives.ReadUInt16LittleEndian(first))),
                            FamilyRecordReader.UnplacedOwner(walker.Run(record.Body.ToArray(), 0, record.Body.Length,
                                BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span)))))
                        placementDiffers.Add(key);
                }
            }, new ParameterWriter.Pending());

            foreach (var (key, body) in bodies.OrderBy(pair => pair.Key))
            {
                int cls = BinaryPrimitives.ReadUInt16LittleEndian(body);
                var walk = walker.Run(body, 0, body.Length, cls);
                if (walk.Exact && walker.Class(cls)?.Name == "DimensionStyle"
                    && walk.Captures.FirstOrDefault(c => c.AtRoot && c.Key == "DimensionStyle.m_dimensionStyleType") is { Key: not null } type)
                    _styleTypes[key] = type.Integer;
                var family = walk.Captures.FirstOrDefault(c => c.AtRoot && c.Key.EndsWith("Element.m_famId", StringComparison.Ordinal));
                string className = walker.Class(cls)?.Name ?? "?";
                // The copy a type keeps of what it places is no element of the family (see FamilyRecordReader.Read). Copies
                // that differ in payload still are, when they agree on the placement.
                if (!placementDiffers.Contains(key) && FamilyRecordReader.UnplacedOwner(walk) is { Exact: true, Owner: > 0 }) continue;
                if (className == "FamilySymbol" && (!walk.Exact || differing.Contains(key))
                    && (family.Key == null || family.Integer == -1 || family.Integer == ownerId)) _symbolUnread = true;
                // The record of another family: the content of a nested one. A symbol of a loaded family belongs to none
                // (-1), and the instances of the family name it.
                if (family.Key != null && family.Integer != ownerId)
                {
                    if (family.Integer == -1 && className == "FamilySymbol" && walk.Exact && !differing.Contains(key))
                        _symbols.Add(key, new(key, className, walker, walk));
                    continue;
                }
                if (LeftUnread(className, walk.Exact && !doubtful.Contains(key), differing.Contains(key))) continue;
                if (!walk.Exact || differing.Contains(key))
                {
                    // Without the elements of the document, a record not read of what draws or holds a profile may be of it.
                    if (family.Key != null || elements.GetValueOrDefault(key)?.SerializedFamilyId == ownerId
                        || profile && (className is "CurveElem" or "LinearDimString" or "Alignment" or "ArcAlignment" or "RadialDim" or "AngularDim"
                            or "RefPlane" or "Level" || TfClassNames.IsSubclassOf(className, "Sketch")))
                        _unsupported.Add($"record of {className} {key}");
                    continue;
                }
                if (family.Key != null) _own.Add(key, new(key, className, walker, walk));
                if (family.Key != null && className == "FamilySymbol") _symbols.Add(key, _own[key]);
            }

            if (familyBody == null) return null;
            var (driven, formulas, numbered) = Family(schema, entities, familyBody);
            var factsById = facts.ToDictionary(fact => fact.ElementId);
            AddShownContent(facts, factsById);

            var lines = new List<FamilySketchLine>();
            var joints = new List<FamilySketchJoint>();
            var constraints = new List<FamilySketchConstraint>();
            var planes = new List<FamilyPlaneRecord>();
            var dimensions = new List<FamilyDimensionRecord>();
            var radials = new List<FamilyRadialDimension>();
            var (aligned, unlockedArcs) = (new List<FamilyArcAlignment>(), new List<FamilyArcAlignment>());
            var turns = new List<FamilyAngularDimension>();
            var angles = new List<FamilyArcEndAngle>();
            var ellipseAngles = new List<FamilyEllipseAngle>();
            var referrers = new HashSet<FamilyReferrer>();
            var associations = new List<FamilyAssociation>();
            var instances = new List<FamilyInstanceRecord>();
            var texts = new List<FamilyInstanceRecord>();
            var arrays = new List<FamilyArrayRecord>();
            var radialArrays = new List<FamilyRadialArrayRecord>();
            foreach (var record in _own.Values)
            {
                References(record, references, referrers);
                try
                {
                    Associations(record, associations);
                    if (TfClassNames.IsSubclassOf(record.ClassName, "FamilyInstance")) instances.Add(Instance(record));
                    else if (record.ClassName == FamilyRules.TextClass && _unsupported.Contains($"{record.ClassName} {record.Key}")) texts.Add(Text(record));
                    else if (record.ClassName == "Pattern") arrays.Add(LinearArray(record));
                    else if (record.ClassName == "RadialArray") { if (RadialArray(record) is { } radial) radialArrays.Add(radial); }
                    else if (record.ClassName == "CurveElem") lines.Add(Line(record, joints));
                    else if (record.ClassName is "LinearDimString" or "Alignment") dimensions.Add(Dimension(record, driven));
                    else if (record.ClassName == "RadialDim") radials.Add(Radial(record, driven));
                    else if (record.ClassName == "ArcAlignment") { if (ArcAlignment(record) is var (alignment, locked)) (locked ? aligned : unlockedArcs).Add(alignment); }
                    else if (record.ClassName == "AngularDim") turns.AddRange(Angular(record, driven));
                    else if (record.ClassName is "RefPlane" or "Level") planes.Add(Plane(record));
                    else if (TfClassNames.IsSubclassOf(record.ClassName, "HostObj"))
                        planes.Add(new(record.Key, record.ClassName, 0, [], [], Faces: elements.TryGetValue(record.Key, out var host)
                            ? HostFaces(FamilyRecordReader.Body(host)?.Faces ?? []) : []));
                    else if (TfClassNames.IsSubclassOf(record.ClassName, "Sketch"))
                    {
                        constraints.AddRange(record.Slots.Select(slot => (Slot: slot, Name: record.SlotClass(slot)))
                            .Where(item => item.Name.Contains("Constr", StringComparison.Ordinal))
                            .Select(item => item.Name == "VarSketchLSegPerpToLSegConstrObj" && PerpendicularCurves(record, item.Slot) is var (first, second)
                                ? new FamilySketchConstraint(record.Key, item.Name, first, second)
                                : item.Name == "VarSketchDistConstrObj" ? HeldLength(record, item.Slot)
                                : new FamilySketchConstraint(record.Key, item.Name,
                                    item.Name == "VarSketchHorVerConstrObj" ? HeldCurve(record, item.Slot) : null,
                                    Tangent: item.Name == "VarSketchTangentJoinConstrObj" ? TangentJoin(record, item.Slot) : null)));
                        angles.AddRange(ArcEndAngles(record));
                        ellipseAngles.AddRange(EllipseAngles(record));
                    }
                }
                catch (Unread unread) { _unsupported.Add(unread.Message); }
            }
            // A sketch that no form is drawn from has its plane read too: a line of it can be what a host holds an instance by.
            var sketchPlanes = new Dictionary<int, FamilySketchPlane>();
            foreach (int key in lines.Select(line => line.SketchId).Where(id => id > 0).Distinct())
            {
                if (_own.GetValueOrDefault(key) is not { } sketch || !TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) continue;
                try { sketchPlanes.Add(key, new(Surface(sketch, sketch.Pointer("Sketch.m_pPlane")).Normal, Host(sketch))); }
                // Left out, not refused: its lines are then not known to stay, and no form needs this plane.
                catch (Unread) { continue; }
            }
            var spacings = arrays.SelectMany(array => array.DimensionIds).ToHashSet();
            dimensions = [.. dimensions.Select(dimension => spacings.Contains(dimension.Id)
                && dimension is { IsAlignment: false, Flags: FamilyRules.ArraySpacingFlags }
                && dimension.SegmentFlags.All(flags => flags == FamilyRules.EqualSegmentFlag) && dimension.ParameterIds.All(id => id == -1)
                ? dimension with { SpacesArray = true } : dimension)];

            // What is read is no longer content the family cannot compute; what the family shows is the instance that places.
            // An instance that cuts a form out cuts at every detail level: the stored cut is the proof (FamilyCutForms.CheckSaved), so
            // its own visibility flags, which a void keeps whatever they are, do not hide it.
            var cuttersOfForms = facts.SelectMany(fact => fact.CutBy ?? []).ToHashSet();
            var shownInstances = instances.Where(instance => cuttersOfForms.Contains(instance.Id)
                    || _unsupported.Contains($"{_own[instance.Id].ClassName} {instance.Id}"))
                .Select(instance => instance.Id).ToHashSet();
            _unsupported.RemoveAll(entry => instances.Any(instance => entry == $"{_own[instance.Id].ClassName} {instance.Id}"));
            _unsupported.RemoveAll(entry => texts.Any(text => entry == $"{FamilyRules.TextClass} {text.Id}"));
            instances = [.. instances.Select(instance => instance with { Shown = shownInstances.Contains(instance.Id) })];
            var symbols = new List<FamilySymbolRecord>();
            foreach (var record in _symbols.Values.OrderBy(record => record.Key))
            {
                try { symbols.Add(Symbol(record)); }
                catch (Unread unread)
                {
                    _unsupported.Add(unread.Message);
                    _symbolUnread = true;
                }
            }

            var byId = lines.ToDictionary(line => line.Id);
            var combinations = facts.Where(fact => IsJoinedShape(fact, factsById)).Select(fact => new FamilyCombinationRecord(
                fact.ElementId, fact.Members!, _own.TryGetValue(fact.ElementId, out var holder) ? CombinationFaces(holder, fact.Members!) : null,
                [.. fact.Members!.Where(member => factsById[member].Cutting)], fact.Spared)
                {
                    Edges = _own.TryGetValue(fact.ElementId, out var edgeHolder) ? CombinationEdges(edgeHolder, fact.Members!) : null,
                    SplitMarks = edgeHolder == null ? null : SplitMarks(edgeHolder),
                })
                .ToList();
            _combinations = combinations;
            var cuts = combinations.SelectMany(combination => combination.Voids!).ToHashSet();
            var standInVoids = StandInVoids(facts);
            var extrusions = new List<FamilyExtrusionRecord>();
            var revolutions = new List<FamilyRevolutionRecord>();
            var sweeps = new List<FamilySweepRecord>();
            var loadedBlends = new List<FamilyLoadedBlend>();
            var unreadMembers = new Dictionary<int, string>();
            // The sweeps are read last, as the path of one may be picked from an edge of an extrusion; the order is otherwise kept.
            var toRead = FormsToRead(facts, dimensions, cuts, instances.Where(instance => instance.Shown).Select(instance => instance.Host?.ElementId ?? 0))
                .OrderBy(fact => fact.ClassName == "SweepElem").ToList();
            var sweepIds = toRead.Where(fact => fact.ClassName == "SweepElem").Select(fact => fact.ElementId).ToHashSet();
            // A sweep is read before the sweep whose path is picked from an edge of it, whichever has the lower id.
            FamilySweepRecord? ReadSweep(int id)
            {
                if (_readSweeps.TryGetValue(id, out var done)) return done;
                if (!sweepIds.Contains(id) || !_sweepsReading.Add(id)) return null;
                try
                {
                    var read = Sweep(id, lines, joints);
                    _readSweeps.Add(id, read);
                    sweeps.Add(read);
                    return read;
                }
                finally { _sweepsReading.Remove(id); }
            }
            _readSweepOnDemand = ReadSweep;
            foreach (var fact in toRead)
            {
                try
                {
                    if (fact.ClassName == "RevolutionElem") revolutions.Add(Revolution(fact.ElementId, lines, joints));
                    else if (fact.ClassName == "SweepElem") ReadSweep(fact.ElementId);
                    else if (fact.ClassName == "SweptBlendElem" && LoadedBlend(fact.ElementId, lines, joints, fact.Cutting) is var (loadedBlend, firstProfile, secondProfile))
                    {
                        sweeps.AddRange([firstProfile, secondProfile]);
                        loadedBlends.Add(loadedBlend);
                        // -1001822 to -1001826 are the offsets, mirror, type and angle of the first profile and -1001827 to -1001831 those
                        // of the second: they are those of the sweeps that stand for the profiles.
                        for (int i = 0; i < associations.Count; i++)
                            if (associations[i].ElementId == fact.ElementId && associations[i].ElementPropertyId is <= -1001822 and >= -1001831)
                            {
                                bool second = associations[i].ElementPropertyId <= -1001827;
                                associations[i] = associations[i] with
                                {
                                    ElementId = second ? loadedBlend.Top : loadedBlend.Bottom,
                                    ElementPropertyId = associations[i].ElementPropertyId + (second ? 14 : 9),
                                };
                            }
                    }
                    else if (fact.ClassName is "BlendElem" or "SweptBlendElem")
                    {
                        extrusions.Add(Blend(fact.ElementId, byId, lines, joints, fact.Cutting));
                        _readExtrusions[fact.ElementId] = extrusions[^1];
                    }
                    else
                    {
                        extrusions.Add(Extrusion(fact.ElementId, byId, lines, joints));
                        _readExtrusions[fact.ElementId] = extrusions[^1];
                    }
                }
                // A form no type draws that is not read leaves the shape complete: what names it is refused instead.
                catch (Unread unread)
                {
                    if (IsRecomputed(fact) || cuts.Contains(fact.ElementId) || standInVoids.Contains(fact.ElementId))
                    {
                        _unsupported.Add(unread.Message);
                        // The model may take such a member as the file stores it (FamilyModelBuilder.FindFrozen), then this is no refusal.
                        if (combinations.Any(combination => combination.Members.Contains(fact.ElementId))) unreadMembers[fact.ElementId] = unread.Message;
                    }
                }
            }

            // A form no type draws that holds the sketch plane of a form that is read is read too, for the plane to follow.
            var failed = new HashSet<int>();
            for (bool more = true; more;)
            {
                more = false;
                var hosts = extrusions.Select(form => form.PlaneHost).Concat(revolutions.Select(form => form.PlaneHost))
                    .Concat(sweeps.Select(form => form.PathHost)).Where(host => host != null).Select(host => host!.Value.ElementId).ToHashSet();
                var read = extrusions.Select(form => form.Id).Concat(revolutions.Select(form => form.Id))
                    .Concat(sweeps.Select(form => form.Id)).ToHashSet();
                foreach (var fact in facts.Where(fact => hosts.Contains(fact.ElementId) && IsUnseenForm(fact) && !read.Contains(fact.ElementId) && !failed.Contains(fact.ElementId)
                             && fact.ClassName == "ExtrusionElem").ToList())
                {
                    try
                    {
                        extrusions.Add(Extrusion(fact.ElementId, byId, lines, joints));
                        _readExtrusions[fact.ElementId] = extrusions[^1];
                        more = true;
                    }
                    catch (Unread) { failed.Add(fact.ElementId); }
                }
            }
            var undrawn = facts.Where(fact => FamilyContent.IsUndrawnForm(fact, cuts.Contains(fact.ElementId)))
                .Select(fact => fact.ElementId).ToHashSet();
            return new(dimensions, lines, joints, constraints, planes, extrusions, [.. referrers], associations,
                formulas, _unsupported, radials, angles,
                _own.Values.Where(record => record.ClassName == "ControlIconElem").Select(record => record.Key).ToHashSet(),
                revolutions, combinations, instances, symbols, turns, undrawn,
                facts.Where(IsImport).Select(fact => fact.ElementId).ToHashSet(), sweeps)
            {
                SourceIds = ids == null ? new Dictionary<int, long>()
                    : _own.Keys.Where(key => ids.SourceId(key) != key).ToDictionary(key => key, ids.SourceId),
                CutForms = facts.Where(fact => IsRecomputed(fact) && !fact.DrawsNothing && fact.CutBy is { Count: > 0 })
                    .ToDictionary(fact => fact.ElementId, fact => fact.CutBy!),
                StandIns = StandInFacts(facts).Select(fact => fact.ElementId).ToHashSet(),
                StandInVoids = standInVoids,
                UsedParameters = UsedParameters(references),
                FreeForms = facts.Where(fact => fact.ClassName == FamilyRules.FreeFormClass && IsImport(fact)).Select(fact => fact.ElementId)
                    .ToHashSet(),
                Texts = texts,
                HiddenTexts = HiddenTexts(facts, dimensions),
                Connectors = Connectors(dimensions),
                GroupTypeIds = _own.Values.Where(record => record.ClassName == "ElementGroupType").Select(record => record.Key).ToHashSet(),
                Arrays = arrays,
                RadialArrays = radialArrays,
                Numbered = numbered,
                SketchPlanes = sketchPlanes,
                EllipseAngles = ellipseAngles,
                ArcAlignments = aligned,
                UnlockedArcAlignments = unlockedArcs,
                HasPaint = _own.Values.Any(record => record.Slots.Any(slot => record.SlotClass(slot) == "GeomMaterialMarker")),
                PaintIsDead = _own.Values.All(PaintsNoFace),
                PaintIsSplit = _own.Values.All(record => PaintsNoFace(record)
                    || combinations.Any(combination => combination.Id == record.Key && combination.SplitMarks != null)),
                EdgeCopies = _edgeCopies,
                SweepEdges = _sweepEdges,
                SideEdges = _sideEdges,
                PathPicks = undrawn.Count == 0 ? new Dictionary<int, IReadOnlySet<int>>() : ReadPathPicks(referrers, byId),
                LoadedBlends = loadedBlends,
                UnreadMembers = unreadMembers,
            };
        }

        /// <summary>A linear array whose members are one group each: the original, and the copies of it, as many in all as the
        /// array stores (Pattern.m_num). Pattern.m_newElementPosition is 1 for an array that holds its second member and 2 for one
        /// that holds its last.</summary>
        private FamilyArrayRecord LinearArray(Record record)
        {
            var unread = new Unread($"array {record.Key}");
            int[] Ids(string field)
            {
                int[] items = [.. record.In(-1).Where(item => item.Name.StartsWith(field + "@", StringComparison.Ordinal))
                    .Select(item => Referenced(item.Value.Integer))];
                return items.Length == record.Integer(field + "#") ? items : throw unread;
            }
            int[] originals = Ids("Pattern.m_origIds"), copies = Ids("Pattern.m_copyIdArrs");
            long label = record.Integer("BaseArray.m_labelId");
            if (originals.Length != 1 || record.Integer("Pattern.m_num") != 1 + copies.Length) throw unread;
            return new(record.Key, label == -1 ? null : ParameterKey(label), [.. originals, .. copies], Ids("Pattern.m_dimIds"),
                record.Integer("Pattern.m_newElementPosition") switch { 1 => false, 2 => true, _ => throw unread });
        }

        /// <summary>A radial array whose members are one group each: the original, and the copies of it in the order the array
        /// stores its angles (<c>RadialArray.m_rotationAngles</c>, one for each member). Null for one that is not stored whole: what
        /// it places is then refused where it takes part.</summary>
        private FamilyRadialArrayRecord? RadialArray(Record record)
        {
            try
            {
                int[] Ids(string field)
                {
                    int[] items = [.. record.In(-1).Where(item => item.Name.StartsWith(field + "@", StringComparison.Ordinal))
                        .Select(item => Referenced(item.Value.Integer))];
                    return items.Length == record.Integer(field + "#") ? items : throw new Unread($"array {record.Key}");
                }
                int[] originals = Ids("RadialArray.m_origIds"), copies = Ids("RadialArray.m_copyIdArrs");
                int count = checked((int)record.Integer("RadialArray.m_num"));
                long angleCount = record.Integer("RadialArray.m_rotationAngles#");
                if (originals.Length != 1 || count != 1 + copies.Length || angleCount != count) return null;
                double[] angles = [.. Enumerable.Range(0, count).Select(i => record.Real($"RadialArray.m_rotationAngles@{i}", -1))];
                long label = record.Integer("BaseArray.m_labelId");
                return new(record.Key, label == -1 ? null : ParameterKey(label), [.. originals, .. copies], angles,
                    Arc(record, record.Pointer("RadialArray.m_pDimArc")), record.Integer("RadialArray.m_rotateItems") == 1,
                    record.Vector("RadialArray.m_offset", -1));
            }
            catch (Unread)
            {
                return null;
            }
        }

        /// <summary>What a record keeps of a parameter for itself: the value it has of it, or its place in a list.</summary>
        private static readonly HashSet<string> OwnValues = ["NamedParam.m_paramId", "GroupAndParamsPair.m_paramIds"];

        /// <summary>The list of the parameters a family loaded into this one counts as trivial, in the record of that family
        /// (this family's own record is not among the records read here). They are the loaded family's parameters, which this
        /// one gives values only through associations, read as uses; a built-in one on the list, such as the type comments,
        /// would otherwise be taken for this family's parameter of the same number.</summary>
        private const string TrivialParameters = "FamilyBase.m_trivialParamIds";

        /// <summary>Elements that are no part of the shape: what a parameter gives one moves and shows no solid.</summary>
        private static readonly HashSet<string> NoShape = ["ConnectorElem", "CurveElem", "TagNote"];

        /// <summary>See <see cref="FamilyRecords.UsedParameters"/>: null when a record is not read, which could name any.</summary>
        private HashSet<long>? UsedParameters(HashSet<string> references)
        {
            if (_symbolUnread || _unsupported.Any(entry => entry.StartsWith("record of ", StringComparison.Ordinal))) return null;
            var used = new HashSet<long>();
            foreach (var record in _own.Values)
            {
                // A material changes no shape, and neither does showing or hiding a form: what takes either is drawn as the type
                // says (ElementMeshes.Finishes and Switches).
                var associations = new List<FamilyAssociation>();
                Associations(record, associations);
                var finishes = DrawnOnly(associations,
                    record.ClassName is FamilyRules.ImportClass or FamilyRules.TextClass
                    || FamilyRules.FormClasses.Any(name => TfClassNames.IsSubclassOf(record.ClassName, name)));
                foreach (var (_, name, value) in record.Values)
                {
                    string field = value.DeclaringClass + "." + value.Field;
                    // What a record keeps of its own, and the list of the parameters of the family, read none of them.
                    if (value.Kind != WideBlockWalker.CaptureKind.Integer || name.EndsWith('#') || !references.Contains(field)
                        || OwnValues.Contains(field) || field == TrivialParameters
                        || field == "FamilyDocument.m_coreIds" || value.DeclaringClass.StartsWith("ParamValue", StringComparison.Ordinal))
                        continue;
                    long parameter = ParameterKey(value.Integer);
                    if (field == "ParamIdPair.m_famParamId" && (NoShape.Contains(record.ClassName) || finishes.Contains(parameter)))
                        continue;
                    if (parameter != record.Key) used.Add(parameter); // The definition of a parameter names itself.
                }
            }
            return used;
        }

        private static bool Holds(List<SchemaField>? arguments, int reference) =>
            arguments != null && arguments.Any(a => a.Ref == reference || Holds(a.Args, reference));

        private int? Key(long id) =>
            ids != null ? ids.TryGetKey(id, out int key) ? key : null
            : id is > 0 and <= int.MaxValue ? (int)id : null;

        /// <summary>The key of what a reference names; ids that name nothing stay as stored, and an id without an element
        /// gets a number no element has.</summary>
        private int Referenced(long id) => id <= 0 ? (int)Math.Max(id, int.MinValue) : Key(id) ?? int.MinValue;

        private long ParameterKey(long id) => id <= 0 ? id : Referenced(id);

        /// <summary>The segments the dimension manager computes from others, by dimension, the parameters a formula
        /// or a measurement sets, and the elements by the numbers of the family table (<see cref="FamilyRecords.Numbered"/>).</summary>
        private (Dictionary<int, HashSet<int>> Driven, HashSet<long> Formulas, Dictionary<long, int> Numbered) Family(
            SchemaDocument schema, IReadOnlyDictionary<Guid, SchemaField[]?> entities, byte[] body)
        {
            var walker = new WideBlockWalker(schema, (c, f) => c.Name is "FamDimConstrMgrImpl" or "ElementIdIntPair"
                    or "ElementIdPlusIndex" or "ElementIdIndexPairSet"
                ? c.Name + "." + f.Name : StandaloneFamilyParameterWriter.CaptureKey(c, f),
                ["ForgeTypeId", "FormatOptions", "AUnits"]);
            walker.UseEntitySchemas(entities);
            var walk = walker.Run(body, 0, body.Length, BinaryPrimitives.ReadUInt16LittleEndian(body));
            // The host holds the values of a profile family: its types are not needed, and its table may have none current.
            var formulas = profile ? FamilyFormulas.ReadDriven(root, ownerId, currentCopies, block)
                : FamilyTypeTable.Read(walker, walk).Types.SelectMany(type => type.Values.Rows).Where(row => row.IsDriven)
                    .Select(row => ParameterKey(row.Id)).ToHashSet();

            var driven = new Dictionary<int, HashSet<int>>();
            var manager = walk.Captures.Where(c => c.DeclaringClass is "FamDimConstrMgrImpl" or "ElementIdIntPair")
                .SkipWhile(c => c.Key != "FamDimConstrMgrImpl.m_drivenDimSegs#").ToArray();
            var numbered = NumberedElements(walk);
            if (manager.Length == 0) return (driven, formulas, numbered);
            var pairs = manager.Skip(1).TakeWhile(c => c.DeclaringClass == "ElementIdIntPair").ToArray();
            long? element = null;
            int read = 0;
            foreach (var capture in pairs)
            {
                if (read == manager[0].Integer) break;
                if (capture.Field == "m_elementId") element = capture.Integer;
                else if (PairNumberFields.Contains(capture.Field) && element is long id)
                {
                    int dimension = Referenced(id);
                    if (!driven.TryGetValue(dimension, out var segments)) driven.Add(dimension, segments = []);
                    segments.Add((int)capture.Integer);
                    (element, read) = (null, read + 1);
                }
            }
            if (read != manager[0].Integer) throw new Unread("driven dimension segments");
            return (driven, formulas, numbered);
        }

        /// <summary>The elements of the family by the numbers of its table; none when the record does not hold one set of pairs
        /// of an element and a number, or that set gives a number twice.</summary>
        private Dictionary<long, int> NumberedElements(WideBlockWalker.Walk walk)
        {
            var sets = walk.Captures.Where(c => c.Key == "ElementIdIndexPairSet.m_data#").ToList();
            var found = walk.Captures.Where(c => c.Key == "ElementIdPlusIndex.m_elementId").Select(c => c.Integer).ToList();
            var numbers = walk.Captures.Where(c => c.Key == "ElementIdPlusIndex.m_index").Select(c => c.Integer).ToList();
            var numbered = new Dictionary<long, int>();
            if (sets is not [var set] || set.Integer != found.Count || found.Count != numbers.Count) return numbered;
            for (int i = 0; i < found.Count; i++)
                if (!numbered.TryAdd(numbers[i], Referenced(found[i]))) return [];
            return numbered;
        }

        /// <summary>An extrusion, a revolution, a sweep or a blend whose faces are computed: a solid one the family shows in a 3D
        /// view at the Fine detail level, in some type or in all, on its own or as a member of a combination.</summary>
        internal static bool IsRecomputed(FamilyElementFacts fact) =>
            fact is { ClassName: "ExtrusionElem" or "RevolutionElem" or "SweepElem" or "BlendElem" or "SweptBlendElem", IsForm: true, Cutting: false, ShownInFine: true,
                DrawnInViewsOnly: false, CutByOwnStep: false };

        /// <summary>A combination whose faces are computed from its members: it is shown, has no cut of its own, is no member of
        /// another, and joins forms that are all computed, solid ones that are recomputed and voids that cut them.</summary>
        private static bool IsJoinedShape(FamilyElementFacts fact, IReadOnlyDictionary<int, FamilyElementFacts> byId) =>
            fact is { Members: { Count: > 0 } members, IsForm: true, Cutting: false, ShownInFine: true, CombinationMember: false,
                DrawnInViewsOnly: false, CutByOwnStep: false }
            && members.All(member => byId.TryGetValue(member, out var form) && (IsRecomputed(form) || IsCuttingMember(form)))
            && members.Any(member => !byId[member].Cutting);

        private static bool IsCuttingMember(FamilyElementFacts fact) =>
            fact is { ClassName: "ExtrusionElem" or "RevolutionElem" or "SweepElem" or "BlendElem" or "SweptBlendElem", IsForm: true, Cutting: true,
                CombinationMember: true, DrawnInViewsOnly: false, CutByOwnStep: false };

        /// <summary>An imported drawing or a free form, in no combination, that the family shows or hides, whose record is read: it
        /// stands where the file has it.</summary>
        private bool IsImport(FamilyElementFacts fact) => _own.ContainsKey(fact.ElementId)
            && (fact.ClassName == FamilyRules.ImportClass
                || fact is { ClassName: FamilyRules.FreeFormClass, Cutting: false, CombinationMember: false })
            && FamilyContent.Classify(fact).Kind is FamilyContentKind.Shown or FamilyContentKind.Hidden;

        // Everything else that is shown, in this type or in another, cannot be computed.
        private void AddShownContent(IReadOnlyList<FamilyElementFacts> facts, IReadOnlyDictionary<int, FamilyElementFacts> byId)
        {
            foreach (var fact in facts)
            {
                if (!(fact.IsForm || fact.HasGeometry) || FamilyRules.IsNeverShown(fact.ClassName)
                    || fact.DrawnInViewsOnly || fact.PlacesOwnFormsOnly || fact.DrawsNothing || IsRecomputed(fact) || IsJoinedShape(fact, byId)
                    || IsImport(fact) && !fact.CutByOwnStep) continue;
                if (fact.CutByOwnStep) _unsupported.Add($"cut of {fact.ElementId}");
                // A void is not drawn by itself, and a form off at Fine in no type: a combination that joins such a form is
                // either off with all its solid forms or leaves the shape incomplete, which refuses the family elsewhere.
                else if (!fact.Cutting && fact.ShownInFine != false)
                    _unsupported.Add($"{fact.ClassName} {fact.ElementId}");
            }
        }

        private void References(Record record, HashSet<string> references, HashSet<FamilyReferrer> referrers)
        {
            foreach (var (slot, name, value) in record.Values)
            {
                if (value.Kind != WideBlockWalker.CaptureKind.Integer || value.Integer <= 0
                    || name.EndsWith('#') || !references.Contains(value.DeclaringClass + "." + value.Field)) continue;
                string field = value.DeclaringClass + "." + value.Field;
                referrers.Add(new(record.Key, record.ClassName, slot < 0 ? field : record.SlotClass(slot) + "." + field,
                    Referenced(value.Integer)));
            }
        }

        private void Associations(Record record, List<FamilyAssociation> associations)
        {
            long? parameter = null;
            foreach (var (_, name, value) in record.Values)
            {
                if (name == "ParamIdPair.m_famParamId") parameter = value.Integer;
                else if (name == "ParamIdPair.m_elemPropId" && parameter is long family)
                {
                    associations.Add(new(record.Key, value.Integer, ParameterKey(family)));
                    parameter = null;
                }
            }
        }

        /// <summary>A family loaded into this one and placed in it: its symbol, where its origin lies and how its axes stand
        /// (the columns of the transform), and the element it is hosted on.</summary>
        private FamilyInstanceRecord Instance(Record record)
        {
            if (record.Slots.Where(i => record.Find("InstInfoBase.m_symbolId", i) != null).ToArray() is not [var info])
                throw new Unread($"placement of instance {record.Key}");
            double[][] basis = [.. Enumerable.Range(0, 3).Select(column =>
                (double[])[.. Enumerable.Range(0, 3).Select(row => record.Real($"Trf.m_3x3@{row}/{column}", info))])];
            int host = Referenced(record.Integer("InsertableInst.m_hostId"));
            var (follows, normal) = host > 0 ? WorkPlane(record, host) : (null, null);
            return new(record.Key, Referenced(record.Integer("InstInfoBase.m_symbolId", info)),
                Referenced(record.Integer("FamilyInstance.m_masterSymbolId")), record.Vector("Trf.m_or", info), basis, host,
                follows, normal) { Pinned = record.Integer("Element.m_locked") != 0 };
        }

        /// <summary>What the work plane <paramref name="host"/> of an instance follows and its normal: the third axis of its
        /// frame.</summary>
        private (FamilyReference? Follows, double[] Normal) WorkPlane(Record instance, int host)
        {
            var plane = Own(host, $"host of instance {instance.Key}");
            // A level is a horizontal plane that no dimension moves: an instance on it keeps its place.
            if (plane.ClassName == "Level") return (null, [0, 0, 1]);
            if (plane.ClassName != "SketchPlane") throw new Unread($"host {host} of instance {instance.Key}");
            var normal = Normal(plane);
            return (Follows(plane), normal);
        }

        // The third axis of the frame of a sketch plane: its third column. Where the third row differs, the stored faces of
        // extrusions and the third axis of every instance that stands on such a plane agree with the column.
        private static double[] Normal(Record plane) => Frame(plane);

        /// <summary>A model text a type shows: it stands where its work plane does.</summary>
        private FamilyInstanceRecord Text(Record text)
        {
            int host = Referenced(text.Integer("Text3dElem.m_hostId"));
            var plane = Own(host, $"host of model text {text.Key}");
            if (plane.ClassName != "SketchPlane") throw new Unread($"host {host} of model text {text.Key}");
            var follows = Follows(plane);
            double[][] stand = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
            return new(text.Key, -1, -1, [0, 0, 0], stand, host, follows, Normal(plane), Shown: true);
        }

        /// <summary>The model texts no type shows that a dimension names (<see cref="FamilyRecords.HiddenTexts"/>).</summary>
        private Dictionary<int, FamilyTextRecord> HiddenTexts(IEnumerable<FamilyElementFacts> facts,
            IReadOnlyList<FamilyDimensionRecord> dimensions)
        {
            var named = dimensions.SelectMany(dimension => dimension.References).Select(reference => reference.ElementId).ToHashSet();
            var texts = new Dictionary<int, FamilyTextRecord>();
            foreach (var fact in facts.Where(fact => fact is { ClassName: FamilyRules.TextClass, ShownInFine: false } && named.Contains(fact.ElementId)))
            {
                try
                {
                    var text = Own(fact.ElementId, "record of model text");
                    int host = Referenced(text.Integer("Text3dElem.m_hostId"));
                    var plane = Own(host, $"host of model text {fact.ElementId}");
                    if (plane.ClassName != "SketchPlane") throw new Unread($"host {host} of model text {fact.ElementId}");
                    texts.Add(fact.ElementId, new(Normal(plane), text.Integer("Element.m_locked") != 0));
                }
                catch (Unread unread) { _unsupported.Add(unread.Message); }
            }
            return texts;
        }

        /// <summary>The connectors on reference planes, on lines of a sketch or on the loop of edges of a face that a dimension names
        /// (<see cref="FamilyRecords.Connectors"/>); one on a loop is marked <c>OnLoop</c>, as the face places it. One standing on
        /// anything else is left out: where it is follows what it stands on, so what places it holds that, and the dimension is
        /// refused where it is measured. So is one whose own planes are not two planes of different tags; a dimension to it that is
        /// left out for other reasons then refuses nothing.</summary>
        private Dictionary<int, FamilyConnectorRecord> Connectors(IReadOnlyList<FamilyDimensionRecord> dimensions)
        {
            var named = dimensions.SelectMany(dimension => dimension.References).Select(reference => reference.ElementId).ToHashSet();
            var connectors = new Dictionary<int, FamilyConnectorRecord>();
            foreach (var record in _own.Values.Where(record => record.ClassName == "ConnectorElem" && named.Contains(record.Key)))
            {
                int[] Of(string className) => [.. record.Slots.Where(slot => record.SlotClass(slot) == className)];
                try
                {
                    bool onLoop = Of("EdgeLoopRef").Length > 0;
                    if (Of("GeomOnPlaneRef") is not [var on]
                        || !_own.TryGetValue(Referenced(record.Integer("GeomRef.m_elemId", on)), out var host)
                        || !onLoop && host.ClassName is not ("RefPlane" or "CurveElem")) continue;
                    // Its own planes through its centre, as its faces of tags 1 and 2 hold them.
                    var planes = new Dictionary<int, double[]>();
                    foreach (int face in Of("Face"))
                    {
                        int surface = record.Pointer("Face.m_pSurf", face);
                        if (record.SlotClass(surface) == "Plane"
                            && planes.TryAdd((int)record.Integer("GInfo.m_tag", face), Surface(record, surface).Normal)) continue;
                        planes.Clear();
                        break;
                    }
                    if (planes.Count != 2) continue;
                    connectors.Add(record.Key, new(host.Key, planes, record.Integer("Element.m_locked") != 0, onLoop));
                }
                catch (Unread unread) { _unsupported.Add(unread.Message); }
            }
            return connectors;
        }

        /// <summary>The third column of the frame of a sketch plane, the way the plane faces: where the third row differs, the
        /// stored faces of extrusions agree with the column.</summary>
        private static double[] Frame(Record plane)
        {
            if (plane.Slots.Where(i => plane.Find("Trf.m_3x3@0/0", i) != null).ToArray() is not [var frame])
                throw new Unread($"frame of sketch plane {plane.Key}");
            return [.. Enumerable.Range(0, 3).Select(row => plane.Real($"Trf.m_3x3@{row}/2", frame))];
        }

        /// <summary>A symbol of a loaded family: the family it is of, the parameters of the host its parameters follow, its
        /// reference planes by tag (the faces that are no planes are left out: nothing aligns to them here), and, by tag, its
        /// straight reference lines and the planar faces of the shape the file stores for it. A tag two lines share, or one whose
        /// faces are not all on one plane, names none.</summary>
        private FamilySymbolRecord Symbol(Record record)
        {
            var lines = new Dictionary<int, FamilyLocalLine>();
            var shared = new HashSet<int>();
            foreach (var (slot, name, value) in record.Values)
                if (name == "GInfo.m_tag" && record.SlotClass(slot) == "GLine"
                    && !lines.TryAdd((int)value.Integer, new(record.Vector("GLine.m_origin", slot), record.Vector("GLine.m_dirVec", slot),
                        record.Find("GCurve.m_endParams@0", slot)?.Real ?? double.NaN, record.Find("GCurve.m_endParams@1", slot)?.Real ?? double.NaN)))
                    shared.Add((int)value.Integer);
            foreach (int tag in shared) lines.Remove(tag);
            var faces = new Dictionary<int, FamilyLocalPlane>();
            if (elements.TryGetValue(record.Key, out var element) && FamilyRecordReader.Body(element) is { } body)
                foreach (var tagged in TaggedFaces(body.Faces).GroupBy(face => face.GInfoTag))
                {
                    var first = tagged.First();
                    if (tagged.All(face => face.PlaneSurface && face.Normal.Length == 3 && face.Origin.Length == 3
                            && Enumerable.Range(0, 3).All(i => Math.Abs(face.Normal[i] - first.Normal[i]) <= 1e-9)
                            && Math.Abs(Enumerable.Range(0, 3).Sum(i => first.Normal[i] * (face.Origin[i] - first.Origin[i]))) <= 1e-9))
                        faces.Add(tagged.Key, new(first.Origin, first.Normal));
                }
            var (planeNumbers, lineNumbers, formParts) = Numbers(record);
            return SymbolPlanes(record) with
            {
                Faces = faces, Lines = lines, PlaneNumbers = planeNumbers, LineNumbers = lineNumbers, FormParts = formParts,
                Name = elements.TryGetValue(record.Key, out var named) ? named.Name : null,
            };
        }

        /// <summary>By geometry tag, the number of the element of the loaded family that the history of a symbol names for a
        /// reference plane (a face, <c>[5, 0, number]</c>) and for a reference line (a curve, <c>[1, number]</c>). A tag given
        /// two numbers of a kind is given none of it. A face <c>[5, face, number]</c> with another face tag than 0, and an edge
        /// <c>[3, edge, number]</c>, is of a form.</summary>
        private static (Dictionary<int, long> Planes, Dictionary<int, long> Lines, Dictionary<int, FamilyFormPart> Forms)
            Numbers(Record symbol)
        {
            var (planes, lines) = (new Dictionary<int, long>(), new Dictionary<int, long>());
            var parts = new List<(int Tag, bool Edge, IReadOnlyList<long> Keys)>();
            var twice = new HashSet<(bool Curve, int Tag)>();
            foreach (int slot in symbol.Slots)
            {
                var entries = new List<(bool Curve, int Tag, List<long> Keys)>();
                var edges = new List<(int Tag, List<long> Keys)>();
                List<long>? current = null;
                foreach (var (name, value) in symbol.In(slot))
                {
                    if (name is "CurveHistEntry.m_id" or "FaceHistEntry.m_id")
                        entries.Add((name[0] == 'C', (int)value.Integer, current = []));
                    else if (name == "EdgeHistEntry.m_id")
                        edges.Add(((int)value.Integer, current = []));
                    else if (value.Integer != -1
                        && (name.StartsWith("CurveHist.m_keys@", StringComparison.Ordinal)
                            || name.StartsWith("FaceHist.m_keys@", StringComparison.Ordinal)
                            || name.StartsWith("EdgeHist.m_keys@", StringComparison.Ordinal)))
                        current?.Add(value.Integer);
                }
                parts.AddRange(entries.Where(entry => !entry.Curve).Select(entry => (entry.Tag, false, (IReadOnlyList<long>)entry.Keys)));
                parts.AddRange(edges.Select(entry => (entry.Tag, true, (IReadOnlyList<long>)entry.Keys)));
                foreach (var (curve, tag, keys) in entries)
                {
                    var numbers = curve ? lines : planes;
                    if ((curve ? keys is [1, _] : keys is [5, 0, _]) && !numbers.TryAdd(tag, keys[^1]) && numbers[tag] != keys[^1])
                        twice.Add((curve, tag));
                }
            }
            foreach (var (curve, tag) in twice) (curve ? lines : planes).Remove(tag);
            return (planes, lines, FormParts(parts));
        }

        private FamilySymbolRecord SymbolPlanes(Record record)
        {
            var associations = new List<FamilyAssociation>();
            Associations(record, associations);
            var planes = new Dictionary<int, FamilyLocalPlane>();
            // A place without a face gives nothing to align to.
            foreach (int face in record.Places("FamilySymbol.m_refFaces", -1).OfType<int>())
            {
                int surface = record.Pointer("Face.m_pSurf", face);
                if (record.SlotClass(surface) != "Plane") continue;
                var (origin, normal) = Surface(record, surface);
                if (!planes.TryAdd((int)record.Integer("GInfo.m_tag", face), new(origin, normal)))
                    throw new Unread($"reference faces of symbol {record.Key}");
            }
            // The value of a parameter comes before its id.
            var values = new Dictionary<long, double>();
            var wholes = new Dictionary<long, long>();
            var strings = new Dictionary<long, string>();
            double? number = null;
            long? named = null;
            string text = "";
            foreach (var (_, name, value) in record.Values)
            {
                // The text of a parameter comes before its id too.
                if (name == "NamedParam.m_str") text = value.Text ?? "";
                else if (name == "NamedParam.m_value") number = value.Real;
                else if (name == "NamedParam.m_paramId" && number is double held)
                {
                    values.TryAdd(value.Integer, held);
                    strings.TryAdd(value.Integer, text);
                    (number, named, text) = (null, value.Integer, "");
                }
                // The whole number of the parameter follows its id.
                else if (name == "NamedParam.m_int" && named is long parameter)
                {
                    wholes.TryAdd(parameter, value.Integer);
                    named = null;
                }
            }
            return new(record.Key, record.Integer("FamilySymbol.m_familyId"), associations, planes) { Values = values, Wholes = wholes, Texts = strings };
        }

        private FamilySketchLine Line(Record record, List<FamilySketchJoint> joints)
        {
            var line = ReadLine(record, joints) with { Pinned = record.Find("Element.m_locked", -1)?.Integer is not (null or 0) };
            // The line a revolution turns about is marked in the data of its curve.
            return record.Values.Any(item => item.Name == "RevolutionCurveData.m_axis" && item.Value.Integer != 0)
                ? line with { IsRevolutionAxis = true } : line;
        }

        private FamilySketchLine ReadLine(Record record, List<FamilySketchJoint> joints)
        {
            var membership = record.Values.FirstOrDefault(item => item.Name == "GroupMembership.m_groupId"
                && record.SlotClass(item.Slot) == "SketchMembership");
            int sketch = membership.Name == null ? 0 : Math.Max(0, Referenced(membership.Value.Integer));
            if (record.Find("CurveElem.m_pCurveDriver", -1) is not { Integer: > 0 } driverPointer)
                return new(record.Key, sketch, false, new double[3], new double[3]);
            int driver = record.Target(driverPointer);

            // For each end of this curve the (curve, end) pairs joined there, listed before the number of the end.
            var pending = new List<(long Element, long End)>();
            long? element = null;
            foreach (var (name, value) in record.In(driver))
            {
                if (name == "EndInfo.m_elemId") element = value.Integer;
                else if (name == "EndInfo.m_joinedEnd" && element is long joined) pending.Add((joined, value.Integer));
                else if (name == "IndexJoinPair.m_index")
                {
                    foreach (var (other, otherEnd) in pending)
                    {
                        int id = Referenced(other);
                        if (id == record.Key && otherEnd == value.Integer) continue;
                        // 0 and 1 are the ends of the other curve; 2 and 3 say that this end lies on it.
                        joints.Add(new(record.Key, (int)value.Integer, id,
                            otherEnd is 2 or 3 ? -1 : (int)otherEnd));
                    }
                    pending.Clear();
                }
            }

            var curve = record.Values.Where(item => item.Name == "CurveDriver.m_pCrv")
                .Select(item => (int?)record.Target(item.Value)).FirstOrDefault();
            if (curve is not int slot) return new(record.Key, sketch, false, new double[3], new double[3]);
            switch (record.SlotClass(slot))
            {
                case "GLine":
                    var (start, end) = Ends(record, slot);
                    return new(record.Key, sketch, true, start, end);
                case "GArc":
                    var arc = Arc(record, slot);
                    return new(record.Key, sketch, false, At(arc, arc.StartAngle), At(arc, arc.EndAngle), arc);
                case "GEllipse" when Ellipse(record, slot) is { } ellipse:
                    return new(record.Key, sketch, false, At(ellipse, ellipse.StartAngle), At(ellipse, ellipse.EndAngle),
                        Ellipse: ellipse);
                default:
                    return new(record.Key, sketch, false, new double[3], new double[3]);
            }
        }

        /// <summary>A distance constraint of a sketch without points. Its two elements are one curve at its start and its end (the
        /// sub types 1 and 2): the length it holds is the distance it stores. Any other one names no curve.</summary>
        private FamilySketchConstraint HeldLength(Record sketch, int slot)
        {
            var plain = new FamilySketchConstraint(sketch.Key, "VarSketchDistConstrObj");
            if (sketch.Find("VarSketch.m_pointRecs#", -1)?.Integer != 0
                || sketch.Find("VarSketchConstrObj.m_constrElems#", slot)?.Integer != 2
                || sketch.Find("VarSketchConstrObj.m_constrSubTypes#", slot)?.Integer != 2
                || sketch.Integer("VarSketchConstrObj.m_constrElems@0", slot) != sketch.Integer("VarSketchConstrObj.m_constrElems@1", slot)
                || sketch.Integer("VarSketchConstrObj.m_constrSubTypes@0", slot) != 1
                || sketch.Integer("VarSketchConstrObj.m_constrSubTypes@1", slot) != 2
                || sketch.Find("VarSketchDistConstrObj.m_dist", slot)?.Real is not double distance
                || ConstrainedCurve(sketch.Integer("VarSketchConstrObj.m_constrElems@0", slot), sketch.Integer("Sketch.m_absorbedCurves#", -1),
                    sketch.Places("VarSketch.m_elemRecs", -1)) is not int curve
                || sketch.Find("VarSketchObj.m_objId", curve)?.Integer is not long id)
                return plain;
            return plain with { CurveId = Referenced(id), Distance = distance };
        }

        /// <summary>The curve a constraint of one element holds, in a sketch without points (see ConstrainedCurve), or null.</summary>
        private int? HeldCurve(Record sketch, int slot) =>
            sketch.Find("VarSketch.m_pointRecs#", -1)?.Integer == 0
                && sketch.Find("VarSketchConstrObj.m_constrElems#", slot)?.Integer == 1
                && ConstrainedCurve(sketch.Integer("VarSketchConstrObj.m_constrElems@0", slot),
                    sketch.Integer("Sketch.m_absorbedCurves#", -1), sketch.Places("VarSketch.m_elemRecs", -1)) is int curve
                && sketch.Find("VarSketchObj.m_objId", curve)?.Integer is long id
                ? Referenced(id) : null;

        /// <summary>The two lines a right angle of a sketch without points holds: it names each of them at both its ends, and nothing
        /// else; null for any other constraint.</summary>
        private (int First, int Second)? PerpendicularCurves(Record sketch, int slot)
        {
            if (sketch.Find("VarSketch.m_pointRecs#", -1)?.Integer != 0
                || sketch.Find("VarSketchConstrObj.m_constrElems#", slot)?.Integer != 4) return null;
            long absorbed = sketch.Integer("Sketch.m_absorbedCurves#", -1);
            var places = sketch.Places("VarSketch.m_elemRecs", -1);
            int? Line(int index) => ConstrainedCurve(sketch.Integer($"VarSketchConstrObj.m_constrElems@{index}", slot), absorbed, places) is int curve
                && sketch.Find("VarSketchObj.m_objId", curve)?.Integer is long id ? Referenced(id) : null;
            return Line(0) is int first && Line(1) == first && Line(2) is int second && Line(3) == second && first != second
                ? (first, second) : null;
        }

        /// <summary>The two curve ends a tangent join holds, in a sketch without points (see ConstrainedCurve), or null. A sub type
        /// of 21 or 22 names the start or the end of its curve.</summary>
        private FamilyTangentJoin? TangentJoin(Record sketch, int slot)
        {
            if (sketch.Find("VarSketch.m_pointRecs#", -1)?.Integer != 0
                || sketch.Find("VarSketchConstrObj.m_constrElems#", slot)?.Integer != 2
                || sketch.Find("VarSketchConstrObj.m_constrSubTypes#", slot)?.Integer != 2) return null;
            var places = sketch.Places("VarSketch.m_elemRecs", -1);
            long absorbed = sketch.Integer("Sketch.m_absorbedCurves#", -1);
            var ends = new (int Line, int End)[2];
            for (int i = 0; i < 2; i++)
            {
                long subType = sketch.Integer($"VarSketchConstrObj.m_constrSubTypes@{i}", slot);
                if (subType is not (21 or 22)
                    || ConstrainedCurve(sketch.Integer($"VarSketchConstrObj.m_constrElems@{i}", slot), absorbed, places) is not int curve
                    || sketch.Find("VarSketchObj.m_objId", curve)?.Integer is not long id) return null;
                ends[i] = (Referenced(id), (int)subType - 21);
            }
            return ends[0].Line == ends[1].Line ? null : new(ends[0].Line, ends[0].End, ends[1].Line, ends[1].End);
        }

        /// <summary>The constraints of a sketch that hold the end of an arc at an angle.</summary>
        private IEnumerable<FamilyArcEndAngle> ArcEndAngles(Record sketch)
        {
            var constraints = sketch.Slots.Where(i => sketch.SlotClass(i) == "VarSketchArcEndAngleConstrObj").ToList();
            if (constraints.Count == 0) yield break;
            // A constraint names its curve by an element index (see ConstrainedCurve); the curve it names must be an arc.
            var places = sketch.Places("VarSketch.m_elemRecs", -1);
            long absorbed = sketch.Integer("Sketch.m_absorbedCurves#", -1);
            if (sketch.Integer("VarSketch.m_pointRecs#", -1) != 0) throw new Unread($"points of sketch {sketch.Key}");
            foreach (int slot in constraints)
            {
                if (sketch.Integer("VarSketchConstrObj.m_constrElems#", slot) != 1) throw new Unread($"arc end angle of sketch {sketch.Key}");
                if (ConstrainedCurve(sketch.Integer("VarSketchConstrObj.m_constrElems@0", slot), absorbed, places) is not int curve
                    || sketch.SlotClass(curve) != "VarSketchArcObj")
                    throw new Unread($"arc end angle of sketch {sketch.Key}");
                yield return new(sketch.Key, Referenced(sketch.Integer("VarSketchObj.m_objId", curve)),
                    (int)sketch.Integer("VarSketchArcEndAngleConstrObj.m_end", slot));
            }
        }

        /// <summary>The constraints of a sketch without points that hold a parameter of an ellipse at an angle. One that names no
        /// ellipse is not read, nor are those of a sketch with points: a form the sketch shapes is then refused (see
        /// CheckConstraints of the builder).</summary>
        private IEnumerable<FamilyEllipseAngle> EllipseAngles(Record sketch)
        {
            var constraints = sketch.Slots.Where(i => sketch.SlotClass(i) == "VarSketchAngleConstrObj").ToList();
            if (constraints.Count == 0 || sketch.Find("VarSketch.m_pointRecs#", -1)?.Integer != 0) yield break;
            var places = sketch.Places("VarSketch.m_elemRecs", -1);
            long absorbed = sketch.Integer("Sketch.m_absorbedCurves#", -1);
            foreach (int slot in constraints)
                if (sketch.Find("VarSketchConstrObj.m_constrElems#", slot)?.Integer == 1
                    && ConstrainedCurve(sketch.Integer("VarSketchConstrObj.m_constrElems@0", slot), absorbed, places) is int curve
                    && sketch.SlotClass(curve) == "VarSketchEllipseObj"
                    && sketch.Find("VarSketchAngleConstrObj.m_paramIdx", slot)?.Integer is long parameter
                    && sketch.Find("VarSketchAngleConstrObj.m_angle", slot)?.Real is double angle)
                    yield return new(sketch.Key, Referenced(sketch.Integer("VarSketchObj.m_objId", curve)), (int)parameter, angle);
        }

        // An ellipse of a schema without one of its fields is null.
        private static FamilyEllipse? Ellipse(Record record, int slot)
        {
            string[] vectors = ["GEllipse.m_center", "GEllipse.m_xVec", "GEllipse.m_yVec"];
            string[] reals = ["GEllipse.m_xLen", "GEllipse.m_yLen", "GCurve.m_endParams@0", "GCurve.m_endParams@1"];
            if (vectors.SelectMany(name => Enumerable.Range(0, 3).Select(i => $"{name}@{i}")).Concat(reals)
                .Any(name => record.Find(name, slot)?.Real == null))
                return null;
            return new(record.Vector(vectors[0], slot), record.Vector(vectors[1], slot), record.Vector(vectors[2], slot),
                record.Real(reals[0], slot), record.Real(reals[1], slot), record.Real(reals[2], slot), record.Real(reals[3], slot));
        }

        private static double[] At(FamilyEllipse ellipse, double angle) => [.. Enumerable.Range(0, 3).Select(i => ellipse.Center[i]
            + ellipse.XRadius * Math.Cos(angle) * ellipse.XAxis[i] + ellipse.YRadius * Math.Sin(angle) * ellipse.YAxis[i])];

        private static FamilyArc Arc(Record record, int slot) => new(record.Vector("GArc.m_center", slot),
            record.Vector("GArc.m_xVec", slot), record.Vector("GArc.m_yVec", slot), record.Real("GArc.m_radius", slot),
            record.Real("GCurve.m_endParams@0", slot), record.Real("GCurve.m_endParams@1", slot));

        private static double[] At(FamilyArc arc, double angle) => [.. Enumerable.Range(0, 3).Select(i =>
            arc.Center[i] + arc.Radius * (Math.Cos(angle) * arc.XAxis[i] + Math.Sin(angle) * arc.YAxis[i]))];

        private static (double[] Start, double[] End) ArcEnds(FamilyArc arc) => (At(arc, arc.StartAngle), At(arc, arc.EndAngle));

        private static (double[] Start, double[] End) Ends(Record record, int slot)
        {
            var origin = record.Vector("GLine.m_origin", slot);
            var direction = record.Vector("GLine.m_dirVec", slot);
            double[] At(double parameter) => [.. Enumerable.Range(0, 3).Select(i => origin[i] + direction[i] * parameter)];
            return (At(record.Real("GCurve.m_endParams@0", slot)), At(record.Real("GCurve.m_endParams@1", slot)));
        }

        /// <summary>The segments of a dimension (label, flags and value of each) and what its witness lines refer to.</summary>
        private (List<(long? Parameter, long? Flags, double? Value)> Held, List<FamilyReference> References) Segments(
            Record record)
        {
            long count = record.Integer("Dimension.m_ArrSegInfo#");
            var segments = new List<(long? Parameter, long? Flags, double? Value)>();
            var references = new List<FamilyReference>();
            foreach (var (name, value) in record.In(-1))
            {
                int last = segments.Count - 1;
                if (name == "DimSegInfo.m_pDimSegInfoBase") segments.Add(default);
                else if (name == "DimSegInfo.m_paramId" && last >= 0)
                    segments[last] = segments[last] with { Parameter = segments[last].Parameter ?? value.Integer };
                else if (name == "DimSegInfo.m_flags" && last >= 0)
                    segments[last] = segments[last] with { Flags = segments[last].Flags ?? value.Integer };
                else if (name == "DimSegValue.m_value" && last >= 0)
                    segments[last] = segments[last] with { Value = segments[last].Value ?? value.Real };
                else if (name is "WitnessRefInfo.m_pWitnessRef" or "ArcWitnessRefInfo.m_pWitnessRef")
                {
                    int witness = record.Target(value);
                    references.Add(new(Referenced(record.Integer("GeomRef.m_elemId", witness)),
                        (int)record.Integer("GeomRef.m_geomTag", witness),
                        (int)record.Integer("GeomRef.m_subTag", witness)));
                }
            }
            if (count < 0 || count > segments.Count) throw new Unread($"segments of dimension {record.Key}");
            var held = segments.Take((int)count).ToList();
            if (held.Any(s => s.Parameter == null || s.Flags == null || s.Value == null))
                throw new Unread($"segments of dimension {record.Key}");
            return (held, references);
        }

        /// <summary>A radius or diameter dimension: one segment and the arc it measures.</summary>
        private FamilyRadialDimension Radial(Record record, Dictionary<int, HashSet<int>> driven)
        {
            var (held, references) = Segments(record);
            if (held.Count != 1 || references.Count != 1) throw new Unread($"segments of dimension {record.Key}");
            int style = Referenced(record.Integer("Dimension.m_styleSymbolId"));
            return new(record.Key, references[0], ParameterKey(held[0].Parameter!.Value), held[0].Value!.Value,
                record.Integer("Dimension.m_flags"), held[0].Flags!.Value, driven.GetValueOrDefault(record.Key)?.Contains(0) == true,
                _styleTypes.GetValueOrDefault(style, -1));
        }

        /// <summary>An alignment of two arcs, and whether it is locked: one segment and the two arcs, of one circle with no offset between them.
        /// Null for one that is not so or is not read: it relates nothing, and what it ties is refused where it takes part.</summary>
        private (FamilyArcAlignment Alignment, bool Locked)? ArcAlignment(Record record)
        {
            try
            {
                var (held, references) = Segments(record);
                if (held is not [{ Parameter: -1, Flags: FamilyRules.LockedSegmentFlag or FamilyRules.UnlockedSegmentFlag }]
                    || references is not [var first, var second]
                    || record.Real("RadialConstraint.m_distance", -1) != 0
                    || record.Vector("RadialConstraint.m_centerOffset", -1).Any(offset => offset != 0)) return null;
                return (new(record.Key, first, second, record.Integer("Dimension.m_flags")), held[0].Flags == FamilyRules.LockedSegmentFlag);
            }
            catch (Unread)
            {
                return null;
            }
        }

        /// <summary>An angular dimension: its segments, each an angle between two of the lines or planes it measures in turn.</summary>
        private IEnumerable<FamilyAngularDimension> Angular(Record record, Dictionary<int, HashSet<int>> driven)
        {
            var (held, references) = Segments(record);
            if (held.Count == 0 || references.Count != held.Count + 1) throw new Unread($"segments of dimension {record.Key}");
            long flags = record.Integer("Dimension.m_flags");
            var rays = held.Count == 1 ? RefPoints(record) : null;
            var sector = held.Count == 1 ? record.ReadSector() : null;
            return [.. held.Select((segment, i) => new FamilyAngularDimension(record.Key, [references[i], references[i + 1]],
                ParameterKey(segment.Parameter!.Value), segment.Value!.Value, flags, segment.Flags!.Value,
                driven.GetValueOrDefault(record.Key)?.Contains(i) == true) { Rays = rays?.Count == 2 ? rays : null, Sector = sector })];
        }

        private FamilyDimensionRecord Dimension(Record record, Dictionary<int, HashSet<int>> driven)
        {
            bool alignment = record.ClassName == "Alignment";
            var (held, references) = Segments(record);
            var axis = alignment ? record.Vector("Alignment.m_constrDir", -1)
                : record.Vector("GLine.m_dirVec", record.Pointer("LinearConstraint.m_pDimLine"));
            return new(record.Key, alignment, axis, record.Integer("Dimension.m_flags"),
                [.. held.Select(s => s.Flags!.Value)], references, [.. held.Select(s => ParameterKey(s.Parameter!.Value))],
                [.. held.Select(s => s.Value!.Value)], driven.GetValueOrDefault(record.Key) ?? []) { RefPoints = RefPoints(record) };
        }

        // The points of Dimension.m_refPnts, one per reference, or null where the file keeps none.
        private static List<double[]>? RefPoints(Record record) =>
            record.Find("Dimension.m_refPnts#", -1)?.Integer is long count && count > 0 && record.Find("Dimension.m_refPnts@0/0", -1) != null
                ? [.. Enumerable.Range(0, (int)count).Select(i => new[]
                {
                    record.Real($"Dimension.m_refPnts@{i}/0", -1), record.Real($"Dimension.m_refPnts@{i}/1", -1),
                    record.Real($"Dimension.m_refPnts@{i}/2", -1),
                })]
                : null;

        private static (double[] Origin, double[] Normal) Surface(Record record, int slot)
        {
            if (record.SlotClass(slot) != "Plane") throw new Unread($"surface of {record.ClassName} {record.Key}");
            var x = record.Vector("Plane.m_xVec", slot);
            var y = record.Vector("Plane.m_yVec", slot);
            double[] normal = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]];
            return (record.Vector("Plane.m_origin", slot), normal);
        }

        private static FamilyPlaneRecord Plane(Record record)
        {
            var (origin, normal) = Surface(record, record.Pointer("DatumPlane.m_pSurface"));
            return new(record.Key, record.ClassName, record.Find("RefPlaneBase.m_refName", -1)?.Integer ?? 0, origin, normal,
                record.Integer("Element.m_locked") != 0,
                record.Find("RefPlaneBase.m_definesOrigin", -1)?.Integer is not (null or 0));
        }

        private Record Own(int key, string what) =>
            _own.GetValueOrDefault(key) ?? throw new Unread($"{what} {key}");

        /// <summary>A loop that is a circle the sketch holds as one closed arc: the file splits it into two half arcs, the
        /// one the sketch numbers as the closed arc and one it numbers by no element. Returns the tag and a line of its own
        /// for each half, or null when the loop is anything else (the circle must be that of the closed arc, and the halves
        /// must turn a whole turn between them, each leaving where the other stops).</summary>
        private static List<(int Tag, FamilySketchLine Half)>? SplitCircle(Record record, int[] curves,
            Dictionary<int, long> numbers, Dictionary<long, int> elementsByNumber, Dictionary<int, FamilySketchLine> lines)
        {
            if (curves.Length != 2 || curves.Any(curve => record.SlotClass(curve) != "GArc")) return null;
            var found = curves.Select(curve =>
            {
                int tag = (int)record.Integer("GInfo.m_tag", curve);
                lines.TryGetValue(numbers.TryGetValue(tag, out long number) && elementsByNumber.TryGetValue(number, out int id)
                    ? id : 0, out var line);
                return (Tag: tag, Arc: Arc(record, curve), Line: line);
            }).ToArray();
            // Exactly one half is the closed arc of the sketch.
            if (found.Count(half => half.Line != null) != 1) return null;
            var circle = found.Single(half => half.Line != null).Line!;
            if (circle.Arc is not { } whole || Enumerable.Range(0, 3).Any(i => Math.Abs(circle.Start[i] - circle.End[i]) > 1e-6))
                return null;
            double[] Normal(FamilyArc arc) =>
            [
                arc.XAxis[1] * arc.YAxis[2] - arc.XAxis[2] * arc.YAxis[1], arc.XAxis[2] * arc.YAxis[0] - arc.XAxis[0] * arc.YAxis[2],
                arc.XAxis[0] * arc.YAxis[1] - arc.XAxis[1] * arc.YAxis[0],
            ];
            // A hole is drawn the other way round: its halves may turn the other way from the closed arc (the opposite normal).
            bool OfCircle(FamilyArc part) => Math.Abs(part.Radius - whole.Radius) <= 1e-6
                && Enumerable.Range(0, 3).All(i => Math.Abs(part.Center[i] - whole.Center[i]) <= 1e-6)
                && (Enumerable.Range(0, 3).All(i => Math.Abs(Normal(part)[i] - Normal(whole)[i]) <= 1e-6)
                    || Enumerable.Range(0, 3).All(i => Math.Abs(Normal(part)[i] + Normal(whole)[i]) <= 1e-6));
            bool Meets(double[] a, double[] b) => Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - b[i]) <= 1e-6);
            var (first, second) = (ArcEnds(found[0].Arc), ArcEnds(found[1].Arc));
            if (!found.All(half => OfCircle(half.Arc))
                || Math.Abs(found.Sum(half => Math.Abs(half.Arc.EndAngle - half.Arc.StartAngle)) - 2 * Math.PI) > 1e-6
                || !Meets(first.End, second.Start) || !Meets(second.End, first.Start))
                return null;
            return [.. found.Select((half, index) => (half.Tag, new FamilySketchLine(FamilySketchLine.HalfId(circle.Id, index), circle.SketchId,
                false, ArcEnds(half.Arc).Start, ArcEnds(half.Arc).End, half.Arc, circle.Id)))];
        }

        // The halves of a whole ellipse, as SplitCircle gives those of a circle (see HalvesOfEllipse).
        private static List<(int Tag, FamilySketchLine Half)>? SplitEllipse(Record record, int[] curves,
            Dictionary<int, long> numbers, Dictionary<long, int> elementsByNumber, Dictionary<int, FamilySketchLine> lines)
        {
            if (curves.Length != 2 || curves.Any(curve => record.SlotClass(curve) != "GEllipse")) return null;
            return HalvesOfEllipse([.. curves.Select(curve =>
            {
                int tag = (int)record.Integer("GInfo.m_tag", curve);
                lines.TryGetValue(numbers.TryGetValue(tag, out long number) && elementsByNumber.TryGetValue(number, out int id)
                    ? id : 0, out var line);
                return (tag, Ellipse(record, curve), line);
            })]);
        }

        private FamilyExtrusionRecord Extrusion(int key, Dictionary<int, FamilySketchLine> lines, List<FamilySketchLine> all,
            List<FamilySketchJoint> joints)
        {
            var record = Own(key, "extrusion");
            if (record.Slots.Where(i => record.Find("ExtrusionHelper.m_sketchId", i) != null).ToArray() is not [var helper])
                throw new Unread($"sketch of {key}");
            var sketch = Own(Referenced(record.Integer("ExtrusionHelper.m_sketchId", helper)), "sketch of extrusion " + key);
            if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"sketch of {key}");
            var (origin, normal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));

            var offsets = new Dictionary<long, double>();
            double? value = null;
            foreach (var (name, item) in record.In(record.Pointer("Element.m_pParamValueSetDouble")))
            {
                if (name == "ParamValueDouble.m_value") value = item.Real;
                else if (name == "ParamValueDouble.m_paramId" && value is double offset)
                    (offsets[item.Integer], value) = (offset, null);
            }
            if (!offsets.TryGetValue((long)BuiltIns.BuiltInParameter.EXTRUSION_START_PARAM, out double start)
                || !offsets.TryGetValue((long)BuiltIns.BuiltInParameter.EXTRUSION_END_PARAM, out double end))
                throw new Unread($"start and end of {key}");

            var (faces, edges) = History(record);
            var numbers = CurveNumbers(sketch);
            var elementsByNumber = SketchElements(sketch);
            var loops = new List<IReadOnlyList<int>>();
            var profile = new Dictionary<int, FamilyProfileCurve>();
            foreach (int loop in record.Pointers("ElementExtrusionHelper.m_pCurveLoops", helper))
            {
                var tags = new List<int>();
                var curves = record.Pointers("CurveLoop.m_curves", loop);
                if ((SplitCircle(record, curves, numbers, elementsByNumber, lines)
                    ?? SplitEllipse(record, curves, numbers, elementsByNumber, lines)) is { } split)
                {
                    foreach (var (tag, half) in split)
                    {
                        tags.Add(tag);
                        profile.Add(tag, new(half.Id, false));
                        lines.Add(half.Id, half);
                        all.Add(half);
                    }
                    // The halves meet at both ends of the circle.
                    joints.Add(new(split[0].Half.Id, 1, split[1].Half.Id, 0));
                    joints.Add(new(split[1].Half.Id, 1, split[0].Half.Id, 0));
                    loops.Add(tags);
                    continue;
                }
                foreach (int curve in curves)
                {
                    int tag = (int)record.Integer("GInfo.m_tag", curve);
                    tags.Add(tag);
                    if (!numbers.TryGetValue(tag, out long number) || !elementsByNumber.TryGetValue(number, out int lineId)
                        || !lines.TryGetValue(lineId, out var line)) continue;
                    // The profile may hold a spline where the curve of the sketch holds its chord: that is no straight line.
                    if (line.IsStraight && record.SlotClass(curve) is "GHermiteSpline" or "GNurbSpline")
                        all[all.FindIndex(other => other.Id == lineId)] = lines[lineId] = line = line with { IsStraight = false };
                    // A curve that is none of a straight line, an arc and an ellipse is refused by what builds the model.
                    bool reversed = line.IsStraight && record.SlotClass(curve) == "GLine"
                        && Reversed(Ends(record, curve), line, normal, key)
                        || line.Arc != null && record.SlotClass(curve) == "GArc"
                        && Reversed(ArcEnds(Arc(record, curve)), line, normal, key)
                        // A whole ellipse has no ends to tell its sense by; the builder refuses it.
                        || line.Ellipse != null && Enumerable.Range(0, 3).Any(i => Math.Abs(line.Start[i] - line.End[i]) > 1e-9)
                        && (record.SlotClass(curve) == "GEllipse" && Ellipse(record, curve) is { } ellipse
                            ? Reversed((At(ellipse, ellipse.StartAngle), At(ellipse, ellipse.EndAngle)), line, normal, key)
                            : throw new Unread($"ellipse of profile {key}"));
                    if (!profile.TryAdd(tag, new(lineId, reversed))) throw new Unread($"profile of {key}");
                }
                loops.Add(tags);
            }

            var host = Host(sketch);
            var plane = PlaneOfSketch(sketch);
            var way = ExtrusionWay(normal, plane.Integer("SketchPlane.m_flipZ") != 0,
                record.Find("ExtrusionElem.m_alwaysRefPlaneNorm", -1)?.Integer is null or 0 ? null : Frame(plane))
                ?? throw new Unread($"frame of the sketch plane of {key}");
            return new(key, sketch.Key, start, end, origin, way, host, loops, profile, faces, edges,
                Materials(elements[key]), Facets(elements[key]))
            {
                PaintedFaces = Paint(record), SketchNormal = ReferenceEquals(way, normal) ? null : normal,
                CategoryId = record.Find("GenSweep.m_categoryId", -1)?.Integer, MaterialId = record.Find("GenSweep.m_materialId", -1)?.Integer,
            };
        }

        /// <summary>A blend (see <see cref="FamilyExtrusionRecord.Blend"/>): the closed loop of each of its two sketches, which lie
        /// on one plane, its top run so that its curve k is the one the side of bottom curve k goes to, the way the bottom turns;
        /// its offsets along the normal of that plane, and the way each of its end faces looks as the file stores it (a void,
        /// <paramref name="cutting"/>, is stored inside out).</summary>
        private FamilyExtrusionRecord Blend(int key, Dictionary<int, FamilySketchLine> lines, List<FamilySketchLine> all,
            List<FamilySketchJoint> joints, bool cutting)
        {
            var record = Own(key, "blend");
            // Corners paired otherwise than curve by curve (a circle blended into corners) are the pairs of corner numbers.
            var counts = record.Slots.Where(slot => record.SlotClass(slot) == "VtxConnections")
                .Select(slot => record.Find("VtxConnections.m_vtxPairSet#", slot)?.Integer).ToList();
            var cornerPairs = record.Values.Where(item => item.Name == "VertexPair.m_pp").Select(item => (int)item.Value.Integer)
                .Zip(record.Values.Where(item => item.Name == "VertexPair.m_qq").Select(item => (int)item.Value.Integer)).ToList();
            if (counts.Any(count => count is null) || counts.Sum() != cornerPairs.Count
                || record.Values.Count(item => item.Name is "VertexPair.m_pp" or "VertexPair.m_qq") != 2 * cornerPairs.Count)
                throw new Unread($"vertex connections of blend {key}");
            bool swept = record.ClassName == "SweptBlendElem";
            var sweptPath = swept ? SweptPath(record, all, joints) : null;
            Record[] sketches = [.. (swept ? sweptPath!.Sketches : [.. new[] { 0, 1 }.Select(end => Referenced(record.Integer($"BlendElem.m_sketchIds@{end}")))])
                .Select(id => Own(id, "sketch of blend " + key))];
            if (sketches.Any(sketch => !TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch"))) throw new Unread($"sketch of {key}");
            var (origin, normal) = Surface(sketches[0], sketches[0].Pointer("Sketch.m_pPlane"));
            var (topOrigin, topNormal) = Surface(sketches[1], sketches[1].Pointer("Sketch.m_pPlane"));
            static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            static double[] Cross(double[] a, double[] b) =>
                [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
            // Both profiles are drawn on one plane, which follows one thing; on a flipped one the blend runs against its normal. The
            // profiles of a swept blend stand across its path at its two ends, on parallel planes that follow what they stand on.
            if (Enumerable.Range(0, 3).Any(i => Math.Abs(normal[i] - topNormal[i]) > 1e-6)
                || !swept && (Math.Abs(Dot([.. topOrigin.Select((x, i) => x - origin[i])], normal)) > 1e-6 || Host(sketches[0]) != Host(sketches[1]))
                || !swept && PlaneOfSketch(sketches[0]).Integer("SketchPlane.m_flipZ") != PlaneOfSketch(sketches[1]).Integer("SketchPlane.m_flipZ")
                || swept && sketches.Any(sketch => PlaneOfSketch(sketch).Integer("SketchPlane.m_flipZ") != 0))
                throw new Unread($"sketch planes of blend {key}");

            // The ends of an arc are counted about the normal of the sketch, whichever way the blend runs.
            var sketchNormal = normal;
            if (!swept && PlaneOfSketch(sketches[0]).Integer("SketchPlane.m_flipZ") != 0) normal = [.. normal.Select(x => -x)];
            double start = 0, end;
            if (swept) end = Dot([.. topOrigin.Select((x, i) => x - origin[i])], normal);
            else
            {
                var offsets = new Dictionary<long, double>();
                double? value = null;
                foreach (var (name, item) in record.In(record.Pointer("Element.m_pParamValueSetDouble")))
                {
                    if (name == "ParamValueDouble.m_value") value = item.Real;
                    else if (name == "ParamValueDouble.m_paramId" && value is double offset)
                        (offsets[item.Integer], value) = (offset, null);
                }
                if (!offsets.TryGetValue((long)BuiltIns.BuiltInParameter.BLEND_START_PARAM, out start)
                    || !offsets.TryGetValue((long)BuiltIns.BuiltInParameter.BLEND_END_PARAM, out end))
                    throw new Unread($"start and end of {key}");
            }

            // Each profile is one closed chain of lines and arcs, by the tags its sketch gives its curves.
            var (faces, edges) = History(record, "GenSweepGStep");
            var loops = new List<List<(int Tag, FamilyProfileCurve Curve)>>();
            foreach (var sketch in sketches)
            {
                // A swept blend profile is drawn where its sketch plane is, which the path ends are tied to.
                var (sketchOrigin, _) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));
                if (swept && all.Where(line => line.SketchId == sketch.Key).Any(line => new[] { line.Start, line.End }
                        .Any(point => Math.Abs(Dot([.. point.Select((x, i) => x - sketchOrigin[i])], normal)) > 1e-6)))
                    throw new Unread($"profile plane of blend {key}");
                var numbers = CurveNumbers(sketch);
                var elementsByNumber = SketchElements(sketch);
                int[] curves = [.. sketch.Slots.Where(slot => sketch.SlotClass(slot) is "GArc" or "GLine"
                    && sketch.Find("GInfo.m_tag", slot) != null)];
                if (SplitCircle(sketch, curves, numbers, elementsByNumber, lines) is { } split)
                {
                    foreach (var (_, half) in split)
                    {
                        lines.Add(half.Id, half);
                        all.Add(half);
                    }
                    // The halves meet at both ends of the circle.
                    joints.Add(new(split[0].Half.Id, 1, split[1].Half.Id, 0));
                    joints.Add(new(split[1].Half.Id, 1, split[0].Half.Id, 0));
                    loops.Add([.. split.Select(part => (part.Tag, new FamilyProfileCurve(part.Half.Id, false)))]);
                    continue;
                }
                var drawn = all.Where(line => line.SketchId == sketch.Key).ToList();
                if (drawn.Any(line => !line.IsStraight && line.Arc == null)) throw new Unread($"curve of blend {key}");
                if (Chains(drawn, joints, $"profile of blend {key}") is not [{ Closed: true } chain])
                    throw new Unread($"profile of blend {key}");
                var tags = numbers.Where(pair => elementsByNumber.ContainsKey(pair.Value))
                    .GroupBy(pair => elementsByNumber[pair.Value]).ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).ToList());
                loops.Add([.. chain.Curves.Select(curve => tags.TryGetValue(curve.LineId, out var tag) && tag is [var only]
                    ? (only, curve) : throw new Unread($"profile of blend {key}"))]);
            }

            // The area a loop bounds, counter-clockwise about the normal above zero: that of its chords and of the arcs past them.
            double Area(List<(int Tag, FamilyProfileCurve Curve)> loop) => loop.Sum(item =>
            {
                var line = lines[item.Curve.LineId];
                var (from, to) = item.Curve.Reversed ? (line.End, line.Start) : (line.Start, line.End);
                double area = Dot(Cross([.. from.Select((v, i) => v - origin[i])], [.. to.Select((v, i) => v - origin[i])]), normal) / 2;
                if (line.Arc is not { } arc) return area;
                double side = Math.Sign(Dot(Cross(arc.XAxis, arc.YAxis), normal));
                if (side == 0) throw new Unread($"arc of blend {key}");
                double turn = (arc.EndAngle - arc.StartAngle) * side * (item.Curve.Reversed ? -1 : 1);
                return area + arc.Radius * arc.Radius / 2 * (turn - Math.Sin(turn));
            });
            var (bottom, top) = (loops[0], loops[1]);
            double bottomArea = Area(bottom), topArea = Area(top);
            if (bottomArea == 0 || topArea == 0 || bottom.Count != top.Count && cornerPairs.Count > 0) throw new Unread($"profiles of blend {key}");
            // The top is run the way the bottom turns, so that the sides join the corners of the one to those of the other.
            bool turned = Math.Sign(bottomArea) != Math.Sign(topArea);
            if (turned && cornerPairs.Count > 0) throw new Unread($"vertex connections of blend {key}");
            if (turned)
            {
                top.Reverse();
                top = [.. top.Select(item => (item.Tag, item.Curve with { Reversed = !item.Curve.Reversed }))];
            }

            var stored = TaggedFaces(FamilyRecordReader.Body(elements[key])?.Faces ?? []).ToList();
            // A side is in the history as 13, the tag of its bottom curve and that of its top one; an entry whose tags are not
            // those of the curves is left as it is (the file keeps some of earlier profiles).
            var partner = new Dictionary<int, int>();
            var sides = new Dictionary<int, int[]>(faces);
            // Each side with the tags of the curves it runs between, or of the one curve and a corner (no tag, -1).
            var joined = new List<(int Tag, int Lower, int Upper)>();
            List<FamilyBlendStep>? steps = null;
            double[] Corner(List<(int Tag, FamilyProfileCurve Curve)> loop, int k)
            {
                var line = lines[loop[k].Curve.LineId];
                return loop[k].Curve.Reversed ? line.End : line.Start;
            }
            if (cornerPairs.Count == 0 && bottom.Count != top.Count)
            {
                // Profiles of other curves (a rectangle blended into a rounded one): the history names each side by the curve of the
                // bottom, of the top or of both, and the corner of the other profile a side of one curve runs to is where the file
                // stores its corners; each curve of either profile has one side.
                if (cutting) throw new Unread($"vertex connections of a void blend {key}");
                steps = [];
                var used = (Bottom: new HashSet<int>(), Top: new HashSet<int>());
                foreach (var (tag, entry) in faces)
                {
                    int[] keys = entry;
                    // The history leaves out the -1 of a side of one curve, which is then a tag of either profile; an entry of curves
                    // neither profile has is one of earlier profiles, which the file keeps.
                    if (keys is [13, var one])
                    {
                        bool onBottom = bottom.Any(item => item.Tag == one), onTop = top.Any(item => item.Tag == one);
                        if (onBottom && onTop) throw new Unread($"history of {key}");
                        keys = onBottom ? [13, one, -1] : onTop ? [13, -1, one] : keys;
                    }
                    if (keys is not [13, var lower, var upper] || lower < 0 && upper < 0) continue;
                    int below = bottom.FindIndex(item => item.Tag == lower), above = top.FindIndex(item => item.Tag == upper);
                    if (lower >= 0 && below < 0 || upper >= 0 && above < 0) continue;
                    if (lower >= 0 && !used.Bottom.Add(lower) || upper >= 0 && !used.Top.Add(upper)) throw new Unread($"history of {key}");
                    sides[tag] = [3, lower >= 0 ? lower : ~upper];
                    joined.Add((tag, lower, upper));
                    if (lower >= 0 && upper >= 0)
                    {
                        steps.Add(new(true, below, -1, above));
                        continue;
                    }
                    // A side of one curve runs to a corner of the other profile: the one every corner the file stores for it is.
                    bool onStart = lower >= 0;
                    var other = onStart ? top : bottom;
                    double apexAt = onStart ? end : start, offAt = onStart ? start : end;
                    var vertices = stored.Where(face => face.GInfoTag == tag).SelectMany(face => face.OuterVertices ?? []).ToList();
                    double Along(double[] vertex) => Dot([.. vertex.Select((x, i) => x - origin[i])], normal);
                    var atApex = vertices.Where(vertex => Math.Abs(Along(vertex) - apexAt) <= 1e-6).ToList();
                    int apex = -1;
                    for (int k = 0; k < other.Count && atApex.Count > 0; k++)
                    {
                        double[] corner = [.. Corner(other, k).Select((x, i) => x + apexAt * normal[i])];
                        if (atApex.All(vertex => Enumerable.Range(0, 3).All(i => Math.Abs(vertex[i] - corner[i]) <= 1e-6)))
                            apex = apex < 0 ? k : -2;
                    }
                    if (apex < 0 || vertices.Any(vertex => Math.Abs(Along(vertex) - apexAt) > 1e-6 && Math.Abs(Along(vertex) - offAt) > 1e-6))
                        throw new Unread($"corners of blend {key}");
                    steps.Add(new(onStart, onStart ? below : above, apex));
                }
                if (used.Bottom.Count != bottom.Count || used.Top.Count != top.Count) throw new Unread($"sides of blend {key}");
                // A paint mark names a face by its tag, which no key of the model carries for a side from a corner.
                if ((Paint(record)?.Keys ?? Enumerable.Empty<int>()).Any(tag => joined.Any(face => face.Tag == tag && (face.Lower == -1 || face.Upper == -1))))
                    throw new Unread($"materials of blend {key}");
            }
            else if (cornerPairs.Count == 0)
            {
                foreach (var (tag, keys) in faces)
                    if (keys is [13, var lower, var upper] && bottom.Any(item => item.Tag == lower) && top.Any(item => item.Tag == upper))
                    {
                        if (!partner.TryAdd(lower, upper)) throw new Unread($"history of {key}");
                        sides[tag] = [3, lower];
                    }
                int shift = top.FindIndex(item => partner.TryGetValue(bottom[0].Tag, out int upper) && item.Tag == upper);
                if (shift < 0 || bottom.Select((item, k) => partner.TryGetValue(item.Tag, out int upper)
                        && top[(shift + k) % top.Count].Tag == upper).Any(paired => !paired))
                    throw new Unread($"sides of blend {key}");
                top = [.. top.Skip(shift).Concat(top.Take(shift))];
                joined.AddRange(faces.Where(face => face.Value is [13, var lower, var upper]
                    && partner.TryGetValue(lower, out int paired) && paired == upper).Select(face => (face.Key, face.Value[1], face.Value[2])));
            }
            else
            {
                steps = Staircase(cornerPairs, bottom.Count) ?? throw new Unread($"vertex connections of blend {key}");
                if (cutting) throw new Unread($"vertex connections of a void blend {key}");
                // Corner k of a profile is the start of its curve k. Each face is in the history as 13 and the tag of its one curve
                // (the history leaves out the -1 of the other), and the corners the file stores for it must be those the pairs give.
                if (bottom.Select(item => item.Tag).Intersect(top.Select(item => item.Tag)).Any()) throw new Unread($"history of {key}");
                foreach (var (onStart, segment, apex, _) in steps)
                {
                    var (own, other) = onStart ? (bottom, top) : (top, bottom);
                    int[] wanted = [13, own[segment].Tag];
                    var tags = faces.Where(face => face.Value.SequenceEqual(wanted)).Select(face => face.Key).ToList();
                    if (tags.Count != 1) throw new Unread($"history of {key}");
                    // The sketches lie in one plane; a corner of either is at the offset of its end along the normal.
                    double apexAt = onStart ? end : start, offAt = onStart ? start : end;
                    double[] corner = [.. Corner(other, apex).Select((x, i) => x + apexAt * normal[i])];
                    var vertices = stored.Where(face => face.GInfoTag == tags[0]).SelectMany(face => face.OuterVertices ?? []).ToList();
                    if (vertices.Count == 0 || !vertices.Any(vertex => Math.Abs(Dot([.. vertex.Select((x, i) => x - origin[i])], normal) - apexAt) <= 1e-6)
                        || vertices.Any(vertex =>
                        {
                            double along = Dot([.. vertex.Select((x, i) => x - origin[i])], normal);
                            return Math.Abs(along - apexAt) <= 1e-6 ? Enumerable.Range(0, 3).Any(i => Math.Abs(vertex[i] - corner[i]) > 1e-6)
                                : Math.Abs(along - offAt) > 1e-6;
                        }))
                        throw new Unread($"corners of blend {key}");
                    if (onStart) sides[tags[0]] = [3, own[segment].Tag];
                    joined.Add((tags[0], onStart ? own[segment].Tag : -1, onStart ? -1 : own[segment].Tag));
                }
                // A face on a segment of the top has no key of the model to carry a material or a paint, so it may have none.
                var fans = joined.Where(face => face.Lower == -1).Select(face => face.Tag).ToHashSet();
                if (Materials(elements[key]).Any(item => fans.Contains(item.Key) && item.Value != -1)
                    || (Paint(record)?.Keys ?? Enumerable.Empty<int>()).Any(fans.Contains))
                    throw new Unread($"materials of blend {key}");
            }

            // Revit cuts each arc of a blend into facets of its own, and its side into faces from each point where a facet of it
            // or of the arc it is joined to begins to the next (see FamilyExtrusionBuilder.Faces): the corners of the faces of the
            // side at the end of the arc that lie on its circle are the ends of its facets.
            var facets = new Dictionary<int, int>();
            var (lowerCurves, upperCurves) = (bottom.ToDictionary(item => item.Tag, item => item.Curve),
                top.ToDictionary(item => item.Tag, item => item.Curve));
            foreach (var (tag, lower, upper) in joined)
            {
                var joinedEnds = new List<(int ProfileKey, FamilyProfileCurve Curve, double Offset)>();
                if (lower != -1) joinedEnds.Add((lower, lowerCurves[lower], start));
                if (upper != -1) joinedEnds.Add((~upper, upperCurves[upper], end));
                foreach (var (profileKey, curve, offset) in joinedEnds)
                {
                    if (lines[curve.LineId].Arc is not { } arc) continue;
                    int cut = FacetsOf(arc, stored.Where(face => face.GInfoTag == tag).SelectMany(face => face.OuterVertices ?? []), origin, normal,
                        offset, swept);
                    if (cut > 0) facets.Add(profileKey, cut);
                }
            }

            // Each end face looks into the solid or out of it as the file stores it, a void turned the right way out; one not stored
            // looks out.
            bool Inward(int cap, double toOther)
            {
                var looks = stored.Where(face => faces.TryGetValue(face.GInfoTag, out var keys) && keys is [var only] && only == cap)
                    .Select(face => Dot(face.Normal, normal) * toOther).ToList();
                if (looks.Any(look => Math.Abs(look) < 1e-6) || looks.Select(look => look > 0).Distinct().Count() > 1)
                    throw new Unread($"end faces of blend {key}");
                return looks.Count > 0 && (looks[0] > 0) != cutting;
            }
            double up = Math.Sign(end - start);
            var profile = bottom.ToDictionary(item => item.Tag, item => item.Curve);
            foreach (var (tag, curve) in top) profile.Add(~tag, curve);
            return new(key, sketches[0].Key, start, end, origin, normal, swept ? null : Host(sketches[0]),
                [[.. bottom.Select(item => item.Tag)], [.. top.Select(item => ~item.Tag)]], profile, sides, edges,
                Materials(elements[key]), Facets(elements[key]))
            {
                PaintedFaces = Paint(record), SketchNormal = ReferenceEquals(sketchNormal, normal) ? null : sketchNormal,
                Blend = new(sketches[1].Key, Inward(1, up), Inward(2, -up), facets) { Steps = steps, Swept = sweptPath?.Path },
            };
        }

        /// <summary>The path of a swept blend: lines picked in 3D, or the lines of a sketch drawn for it.</summary>
        private SweepPath BlendPath(Record record, List<FamilySketchLine> all, List<FamilySketchJoint> joints)
        {
            int key = record.Key, path3d = Referenced(record.Integer("SweptBlendElem.m_path3dId")), pathSketch = Referenced(record.Integer("SweptBlendElem.m_pathSketchId"));
            if (path3d > 0 && pathSketch <= 0) return PickedPath(key, path3d, all, joints);
            if (pathSketch <= 0 || path3d > 0) throw new Unread($"path of swept blend {key}");
            var sketch = Own(pathSketch, "path of swept blend " + key);
            if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"path of swept blend {key}");
            var (sketchOrigin, sketchNormal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));
            if (Chains([.. all.Where(line => line.SketchId == sketch.Key).OrderBy(line => line.Id)], joints, $"path of swept blend {key}") is not [var run])
                throw new Unread($"path of swept blend {key}");
            return new(sketch, sketchOrigin, sketchNormal, run.Curves, run.Closed, Tagged(sketch), line => line);
        }

        /// <summary>The sketches of the two profiles of a swept blend and where it stands (see <see cref="FamilySweptPath"/>).</summary>
        private sealed record SweptBlendPath(IReadOnlyList<int> Sketches, FamilySweptPath Path);

        /// <summary>A swept blend whose 3D path is one straight line and whose profiles are sketches drawn across it, each on the
        /// plane that stands at an end of the line (the end the plane's attachment point is) and follows that plane. Anything
        /// else (a profile of a loaded family, an offset, a turn, a mirror, a path of more than a line or drawn in a sketch of its
        /// own) is not read.</summary>
        private SweptBlendPath SweptPath(Record record, List<FamilySketchLine> all, List<FamilySketchJoint> joints)
        {
            int key = record.Key;
            List<WideBlockWalker.Capture> Each(string name) => [.. record.Values.Where(item => item.Name == name).Select(item => item.Value)];
            var (sketchIds, symbols, planeIds) = (Each("ProfileData.m_profileSketchId"), Each("ProfileData.m_profileFamSymId"),
                Each("ProfileData.m_profileRefPlaneId"));
            if (sketchIds.Count != 2 || symbols.Count != 2 || planeIds.Count != 2 || sketchIds.Any(id => id.Integer <= 0) || symbols.Any(id => id.Integer > 0)
                || Each("ProfileData.m_thirdRefPlaneId").Count != 2 || Each("ProfileData.m_fourthRefPlaneId").Count != 2
                || new[] { "ProfileData.m_xOffset", "ProfileData.m_yOffset", "ProfileData.m_angle" }.Any(name => Each(name) is not [{ Real: 0 }, { Real: 0 }])
                || Each("ProfileData.m_flippedX") is not [{ Integer: 0 }, { Integer: 0 }])
                throw new Unread($"profiles of swept blend {key}");
            var path = BlendPath(record, all, joints);
            if (path is not { Closed: false, Copies: null, Curves: [var curve] } || all.FirstOrDefault(line => line.Id == curve.LineId) is not { IsStraight: true, Arc: null } line)
                throw new Unread($"path of swept blend {key}");
            var along = new List<FamilyPlaneRecord>();
            var stands = new List<int>();
            var ends = new int[2];
            for (int profile = 0; profile < 2; profile++)
            {
                var plane = Own(Referenced(planeIds[profile].Integer), "profile plane of swept blend " + key);
                if (plane.ClassName != "ProfileRefPlane" || Referenced(plane.Integer("ProfileRefPlane.m_masterPlaneId")) > 0
                    || path.OfPlane(Referenced(plane.Integer("ProfileRefPlane.m_curveElemId"))) != line.Id
                    || Host(Own(Referenced(sketchIds[profile].Integer), "sketch of swept blend " + key))?.ElementId != plane.Key)
                    throw new Unread($"profile plane of swept blend {key}");
                stands.Add(plane.Key);
                double[] at = plane.Vector("ProfileRefPlane.m_attachmentPoint", -1);
                bool Meets(double[] end) => Enumerable.Range(0, 3).All(i => Math.Abs(at[i] - end[i]) <= 1e-6);
                ends[profile] = Meets(line.Start) ? 0 : Meets(line.End) ? 1 : throw new Unread($"profile plane of swept blend {key} off its path");
                // The two planes along the profile are the two that follow the first one.
                foreach (var name in new[] { "ProfileData.m_thirdRefPlaneId", "ProfileData.m_fourthRefPlaneId" })
                {
                    var other = Own(Referenced(Each(name)[profile].Integer), "profile plane of swept blend " + key);
                    if (other.ClassName != "ProfileRefPlane" || Referenced(other.Integer("ProfileRefPlane.m_masterPlaneId")) != plane.Key)
                        throw new Unread($"profile planes of swept blend {key}");
                    along.Add(Plane(other));
                }
            }
            if (ends[0] == ends[1]) throw new Unread($"profile planes of swept blend {key}");
            return new([.. sketchIds.Select(id => Referenced(id.Integer))], new(line.Id, ends[0], along, stands));
        }

        /// <summary>A swept blend between two profiles that loaded families draw (null for any other form), along one straight
        /// line. Each profile is read as the profile of a sweep along that line (<see cref="LoadedSweep"/>), the first one with the
        /// id of the blend and the second one with <see cref="FamilyLoadedBlend.TopSweepId"/>. The faces of the blend join the curves of the two
        /// profiles by the pairs its history names; they must run once round both, one way or the other. Anything else (arcs in a
        /// profile, corners the file joins by pairs, a profile that is turned or mirrored, a path that is not one line) is not read.</summary>
        private (FamilyLoadedBlend Blend, FamilySweepRecord Bottom, FamilySweepRecord Top)? LoadedBlend(int key, List<FamilySketchLine> all,
            List<FamilySketchJoint> joints, bool cutting)
        {
            var record = Own(key, "blend");
            List<WideBlockWalker.Capture> Each(string name) => [.. record.Values.Where(item => item.Name == name).Select(item => item.Value)];
            var symbols = Each("ProfileData.m_profileFamSymId");
            if (record.ClassName != "SweptBlendElem" || symbols.Count != 2 || symbols.Any(id => id.Integer <= 0)) return null;
            var (sketchIds, planeIds, xs, ys) = (Each("ProfileData.m_profileSketchId"), Each("ProfileData.m_profileRefPlaneId"),
                Each("ProfileData.m_xOffset"), Each("ProfileData.m_yOffset"));
            if (cutting || sketchIds.Any(id => id.Integer > 0) || planeIds.Count != 2 || xs.Count != 2 || ys.Count != 2
                || Each("ProfileData.m_thirdRefPlaneId").Count != 2 || Each("ProfileData.m_fourthRefPlaneId").Count != 2
                || xs.Concat(ys).Any(offset => !double.IsFinite(offset.Real))
                || Each("ProfileData.m_angle") is not [{ Real: 0 }, { Real: 0 }] || Each("ProfileData.m_flippedX") is not [{ Integer: 0 }, { Integer: 0 }]
                || record.Values.Any(item => item.Name is "VertexPair.m_pp" or "VertexPair.m_qq"))
                throw new Unread($"profiles of swept blend {key}");

            // The path is one straight line, drawn in a sketch or picked in 3D.
            var path = BlendPath(record, all, joints);
            if (path is not { Closed: false, Copies: null, Curves: [var curve] }
                || all.FirstOrDefault(line => line.Id == curve.LineId) is not { IsStraight: true, Arc: null } line)
                throw new Unread($"path of swept blend {key}");

            var (faces, edges) = History(record, "GenSweepGStep");
            // Each profile stands across the line at one of its ends, which the point its plane is attached to says.
            var ends = new int[2];
            var sweeps = new FamilySweepRecord[2];
            for (int profile = 0; profile < 2; profile++)
            {
                var plane = Own(Referenced(planeIds[profile].Integer), "profile plane of swept blend " + key);
                double[] at = plane.Vector("ProfileRefPlane.m_attachmentPoint", -1);
                bool Meets(double[] end) => Enumerable.Range(0, 3).All(i => Math.Abs(at[i] - end[i]) <= 1e-6);
                ends[profile] = Meets(line.Start) ? 0 : Meets(line.End) ? 1 : throw new Unread($"profile plane of swept blend {key} off its path");
                int which = profile;
                // A side is in the history as 13, the tag of its curve of the bottom profile and that of its curve of the top one.
                (Dictionary<int, FamilySideFace>, Dictionary<int, bool>) Faces(Func<long, int?> ofTag)
                {
                    var sides = new Dictionary<int, FamilySideFace>();
                    foreach (var (tag, entry) in faces)
                        if (entry is [13, var lower, var upper] && ofTag(which == 0 ? lower : upper) is int onProfile)
                            sides.Add(tag, new(onProfile, line.Id));
                    return (sides, []);
                }
                bool offset = !(Math.Abs(xs[profile].Real) <= 1e-9) || !(Math.Abs(ys[profile].Real) <= 1e-9);
                sweeps[profile] = LoadedSweep(record, path, Referenced(symbols[profile].Integer), false, 0, offset ? (xs[profile].Real, ys[profile].Real) : (0, 0),
                    new(profile, profile == 0 ? key : FamilyLoadedBlend.TopSweepId(key), Faces));
            }
            if (ends[0] == ends[1]) throw new Unread($"profile planes of swept blend {key}");
            var (bottom, top) = (sweeps[0].Loaded!, sweeps[1].Loaded!);
            if (bottom.Loops.Count != 1 || top.Loops.Count != 1 || bottom.Loops[0].Count != top.Loops[0].Count || bottom.Loops[0].Count < 3)
                throw new Unread($"profiles of swept blend {key}");
            int count = bottom.Loops[0].Count;
            foreach (var profile in new[] { bottom, top })
                if (profile.Loops[0].Any(item => profile.Records.Lines.FirstOrDefault(own => own.Id == item.LineId) is not { IsStraight: true, Arc: null, Ellipse: null }))
                    throw new Unread($"curve of swept blend {key}");

            // Which curve of the top each curve of the bottom is joined to, by the history; each one has a side, and no two share one.
            var partner = Enumerable.Repeat(-1, count).ToArray();
            var (bottomTags, topTags, sideTags) = (new int[count], new int[count], new int[count]);
            var taken = new bool[count];
            foreach (var (tag, entry) in faces)
            {
                if (entry is not [13, var lower, var upper]) continue;
                int below = bottom.Loops[0].ToList().FindIndex(item => item.LineId == bottom.LineOfTag!(lower)),
                    above = top.Loops[0].ToList().FindIndex(item => item.LineId == top.LineOfTag!(upper));
                // The file keeps entries of earlier profiles, whose tags the curves no longer have.
                if (below < 0 || above < 0) continue;
                if (partner[below] >= 0 || taken[above]) throw new Unread($"history of swept blend {key}");
                (partner[below], taken[above]) = (above, true);
                (bottomTags[below], topTags[above], sideTags[below]) = ((int)lower, (int)upper, tag);
            }
            if (partner.Any(index => index < 0)) throw new Unread($"sides of swept blend {key}");

            double[] along = [.. line.End.Select((x, i) => x - line.Start[i])];
            double[] unit = [.. along.Select(x => x / Math.Sqrt(along.Sum(y => y * y)))];
            static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            // The way a loop turns about the line, as the profile family draws it and the file places its axes.
            double Turn(FamilyLoadedProfile profile)
            {
                var own = profile.Records.Lines.ToDictionary(item => item.Id);
                var corners = profile.Loops[0].Select(item => item.Reversed ? own[item.LineId].End : own[item.LineId].Start).ToList();
                double area = Enumerable.Range(0, count).Sum(i => corners[i][0] * corners[(i + 1) % count][1] - corners[(i + 1) % count][0] * corners[i][1]);
                double[] x = profile.PlaneX, y = profile.PlaneY;
                double[] cross = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]];
                return Math.Sign(area) * Math.Sign(Dot(cross, unit));
            }
            double turns = Turn(bottom), turnsTop = Turn(top);
            if (turns == 0 || turnsTop == 0) throw new Unread($"profiles of swept blend {key}");
            // The top is run the way the bottom turns, so that the sides join the corners of the one to those of the other.
            bool turned = turns != turnsTop;
            for (int k = 0; k < count; k++)
                if (partner[k] != (turned ? (partner[0] - k + count) % count : (partner[0] + k) % count))
                    throw new Unread($"sides of swept blend {key}");
            // Curve k of the bottom starts at corner k; a curve of the top run the other way starts at the corner after it.
            int[] topCorners = [.. partner.Select(index => turned ? (index + 1) % count : index)];

            // Each end face is where its profile stands and looks into the solid or out of it as the file stores it.
            var stored = TaggedFaces(FamilyRecordReader.Body(elements[key])?.Faces ?? []).ToList();
            double[] bottomAt = ends[0] == 0 ? line.Start : line.End, topAt = ends[0] == 0 ? line.End : line.Start;
            double[] toTop = [.. topAt.Select((x, i) => x - bottomAt[i])];
            bool Inward(int cap, double[] at, double toOther)
            {
                var looks = stored.Where(face => faces.TryGetValue(face.GInfoTag, out var keys) && keys is [var only] && only == cap).ToList();
                if (looks.Any(face => face.OuterVertices is not { Count: >= 3 } || face.Normal.Length != 3
                        || face.OuterVertices.Any(corner => Math.Abs(Dot([.. corner.Select((x, i) => x - at[i])], unit)) > 1e-6)
                        || Math.Abs(Dot(face.Normal, toTop)) < 1e-6)
                    || looks.Select(face => Dot(face.Normal, toTop) * toOther > 0).Distinct().Count() > 1)
                    throw new Unread($"end faces of blend {key}");
                return looks.Count > 0 && Dot(looks[0].Normal, toTop) * toOther > 0;
            }
            var curves = new Dictionary<int, FamilyProfileCurve>();
            var sides = new Dictionary<int, int[]>(faces);
            for (int k = 0; k < count; k++)
            {
                curves.Add(bottomTags[k], bottom.Loops[0][k]);
                var onTop = top.Loops[0][partner[k]];
                curves.Add(~topTags[partner[k]], turned ? onTop with { Reversed = !onTop.Reversed } : onTop);
                sides[sideTags[k]] = [3, bottomTags[k]];
            }
            var form = new FamilyExtrusionRecord(key, 0, 0, Math.Sqrt(toTop.Sum(x => x * x)), bottomAt, unit, null,
                [[.. bottomTags], [.. Enumerable.Range(0, count).Select(k => ~topTags[partner[k]])]], curves, sides, edges, Materials(elements[key]), Facets(elements[key]))
            {
                PaintedFaces = Paint(record),
                Blend = new(0, Inward(1, bottomAt, 1), Inward(2, topAt, -1)),
            };
            return (new(form, sweeps[0].Id, sweeps[1].Id, topCorners, line.Id, ends[0]), sweeps[0], sweeps[1]);
        }

        private static bool PaintsNoFace(Record record)
        {
            var marks = record.Slots.Where(slot => record.SlotClass(slot) == "GeomMaterialMarker")
                .Select(mark => record.Integer("GeomMaterialMarker.m_geomTag", mark)).ToList();
            return marks.Count == 0 || PaintsNothing(record.ClassName, marks, record.Slots.SelectMany(record.In)
                .Where(field => field.Name == "FaceHistEntry.m_id").Select(field => field.Value.Integer).ToHashSet());
        }

        /// <summary>The marks of a combination on pieces of split faces (<see cref="FamilyCombinationRecord.SplitMarks"/>). The history of
        /// a face names what a step made it of: <c>[5, ..]</c> a face of a member, <c>[20, piece, edge]</c> the part of a piece that has
        /// the edge, <c>[21, piece, -1]</c> what is left of it.</summary>
        private List<FamilySplitMark>? SplitMarks(Record record)
        {
            var made = new Dictionary<long, (List<long> Keys, int? Splitter)>();
            foreach (int slot in record.Slots)
            {
                var entries = new List<(long Tag, List<long> Keys)>();
                int? splitter = null;
                foreach (var (name, value) in record.In(slot))
                    if (name == "FaceHistEntry.m_id") entries.Add((value.Integer, []));
                    else if (name.StartsWith("FaceHist.m_keys@", StringComparison.Ordinal) && entries.Count > 0) entries[^1].Keys.Add(value.Integer);
                    else if (name == "FaceSplittingGStep.m_faceSplitterId") splitter = Referenced(value.Integer);
                foreach (var (tag, keys) in entries)
                    if (!made.TryAdd(tag, (keys, splitter))) return null;
            }
            return FamilyRelationReader.SplitMarks(made, [.. record.Slots.Where(slot => record.SlotClass(slot) == "GeomMaterialMarker").Select(mark =>
                (record.Integer("GeomMaterialMarker.m_geomTag", mark), Referenced(record.Integer("GeomMaterialMarker.m_materialId", mark))))]);
        }

        /// <summary>The material each paint mark of a form puts over a face, by the tag of the face; null when it has none.
        /// Marks that give one face two materials leave it without a known one.</summary>
        private Dictionary<int, int>? Paint(Record record)
        {
            Dictionary<int, int>? paint = null;
            foreach (int mark in record.Slots.Where(slot => record.SlotClass(slot) == "GeomMaterialMarker"))
            {
                int tag = (int)record.Integer("GeomMaterialMarker.m_geomTag", mark);
                int material = Referenced(record.Integer("GeomMaterialMarker.m_materialId", mark));
                paint ??= [];
                paint[tag] = paint.TryGetValue(tag, out int other) && other != material ? int.MinValue : material;
            }
            return paint;
        }

        /// <summary>A revolution: its sketch, the angles of its sweep, the loops of lines and arcs that are its profile (each
        /// closed by the joins of the curves, run from a curve's start or its end as the chain goes) and the line it turns
        /// about.</summary>
        private FamilyRevolutionRecord Revolution(int key, List<FamilySketchLine> all, List<FamilySketchJoint> joints)
        {
            var record = Own(key, "revolution");
            var sketch = Own(Referenced(record.Integer("RevolutionElem.m_sketchId")), "sketch of revolution " + key);
            if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"sketch of {key}");
            var (origin, normal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));

            var angles = new Dictionary<long, double>();
            double? value = null;
            foreach (var (name, item) in record.In(record.Pointer("Element.m_pParamValueSetDouble")))
            {
                if (name == "ParamValueDouble.m_value") value = item.Real;
                else if (name == "ParamValueDouble.m_paramId" && value is double angle)
                    (angles[item.Integer], value) = (angle, null);
            }
            if (!angles.TryGetValue((long)BuiltIns.BuiltInParameter.REVOLUTION_START_ANGLE, out double start)
                || !angles.TryGetValue((long)BuiltIns.BuiltInParameter.REVOLUTION_END_ANGLE, out double end))
                throw new Unread($"start and end angles of {key}");

            var lines = all.Where(line => line.SketchId == sketch.Key).ToList();
            if (lines.Where(line => line.IsRevolutionAxis).ToArray() is not [{ IsStraight: true } axis])
                throw new Unread($"axis of {key}");
            var profile = lines.Where(line => !line.IsRevolutionAxis).OrderBy(line => line.Id).ToList();
            if (profile.Any(line => !line.IsStraight && line.Arc == null && line.Ellipse == null))
                throw new Unread($"curve of revolution {key}");

            // A circle the sketch holds as one closed arc is turned as its two half arcs, as the profile of an extrusion has it.
            var circles = SplitProfileCircles(sketch, profile);
            var chains = Chains(circles.Lines, [.. joints, .. circles.Joints], $"profile of {key}");
            // A chain no join closes is a loop with one corner that none makes: the builder holds its ends together.
            if (chains.Count == 0) throw new Unread($"profile of {key}");
            // The halves join the lines only once the revolution is read: one that is not leaves none behind.
            all.AddRange(circles.Halves);
            joints.AddRange(circles.Joints);
            return new(key, sketch.Key, start, end, origin, normal, Host(sketch), [.. chains.Select(chain => chain.Curves)], axis.Id)
            {
                CircleEdges = CircleEdges(record, sketch, circles.Tags),
                SideFaces = SideFaces(record, sketch, key, circles.Lines, axis, normal, circles.Tags),
                CapFaces = CapFaces(record),
            };
        }

        // The faces [1] and [2] of the history of a revolution are its start and end caps; where the history does not read, there are none.
        private static Dictionary<int, int> CapFaces(Record record)
        {
            try { return History(record, "GenSweepGStep").Faces.Where(face => face.Value is [1] or [2]).ToDictionary(face => face.Key, face => face.Value[0]); }
            catch (Unread) { return []; }
        }

        // The faces [3, curve] of the history of a revolution are the ones its profile curves sweep; where it does not read there
        // are none, and a dimension to such a face refuses the family.
        private Dictionary<int, int> SideFaces(Record record, Record sketch, int owner, List<FamilySketchLine> profile, FamilySketchLine axis,
            double[] normal, Dictionary<int, int> halves)
        {
            var faces = new Dictionary<int, int>();
            try
            {
                var line = Tagged(sketch, halves);
                foreach (var (tag, entry) in History(record, "GenSweepGStep").Faces)
                    if (entry is [3, var curve] && line(curve) is int id) faces.Add(tag, id);
            }
            catch (Unread)
            {
                return [];
            }
            foreach (var (tag, curve) in RenumberedSides(record, owner, faces, profile, axis, normal)) faces.Add(tag, curve);
            return faces;
        }

        // The faces the file stores for a tag of a form: its own, and for a member that keeps none, those of the combinations that
        // name it and its tag.
        private List<GeoFace> ShownFaces(int owner, int tag)
        {
            var shown = (elements.TryGetValue(owner, out var member) ? TaggedFaces(FamilyRecordReader.Body(member)?.Faces ?? []) : [])
                .Where(face => face.GInfoTag == tag && face.OuterVertices != null).ToList();
            if (shown.Count == 0)
                shown = [.. _combinations.Where(combination => combination.Faces != null && combination.Members.Contains(owner))
                    .SelectMany(combination => elements.TryGetValue(combination.Id, out var holder)
                        ? TaggedFaces(FamilyRecordReader.Body(holder)?.Faces ?? [])
                            .Where(face => face.OuterVertices != null && combination.Faces!.GetValueOrDefault(face.GInfoTag) == new FamilyFaceOrigin(owner, tag))
                        : [])];
            return shown;
        }

        // A revolution that a combination keeps has a second history of its faces, whose curves the sketch does not number: [3, curve]
        // with a curve past its own. Each such face tag is the profile curve whose turned surface carries every corner the file stores
        // for the tag, when only one does.
        private Dictionary<int, int> RenumberedSides(Record record, int owner, Dictionary<int, int> known, List<FamilySketchLine> profile,
            FamilySketchLine axis, double[] normal)
        {
            var sides = new Dictionary<int, int>();
            List<int> tags;
            try { tags = [.. History(record, "GenSweepGStep").Faces.Where(face => face.Value is [3, _] && !known.ContainsKey(face.Key)).Select(face => face.Key)]; }
            catch (Unread) { return sides; }
            double[] along = [.. Enumerable.Range(0, 3).Select(i => axis.End[i] - axis.Start[i])];
            double reach = Math.Sqrt(along.Sum(x => x * x));
            if (!(reach > 0)) return sides;
            along = [.. along.Select(x => x / reach)];
            double[] across = [normal[1] * along[2] - normal[2] * along[1], normal[2] * along[0] - normal[0] * along[2], normal[0] * along[1] - normal[1] * along[0]];
            double span = Math.Sqrt(across.Sum(x => x * x));
            if (!(span > 0)) return sides;
            across = [.. across.Select(x => x / span)];
            foreach (int tag in tags)
            {
                var corners = ShownFaces(owner, tag).SelectMany(face => face.OuterVertices!).ToList();
                if (TurnedProfileCurve(corners, profile, axis.Start, along, across) is int line) sides.Add(tag, line);
            }
            return sides;
        }

        // The edges [12, curve, 0] of the history of a revolution are the circles the ends of its profile curves turn. Only a
        // dimension to one of them needs them: where the history does not read, there are none, and such a dimension refuses
        // the family.
        private Dictionary<int, int> CircleEdges(Record record, Record sketch, Dictionary<int, int> halves)
        {
            var circles = new Dictionary<int, int>();
            try
            {
                var line = Tagged(sketch, halves);
                foreach (var (tag, entry) in History(record, "GenSweepGStep").Edges)
                    if (entry is [12, var curve, 0] && line(curve) is int id) circles.Add(tag, id);
            }
            catch (Unread)
            {
                return [];
            }
            return circles;
        }

        /// <summary>The curves in the order the joins of their ends run them, each chain closed or open at both its ends: from a
        /// curve's start or its end as the chain goes. A join is listed from one curve or both.</summary>
        private static List<(IReadOnlyList<FamilyProfileCurve> Curves, bool Closed)> Chains(List<FamilySketchLine> curves,
            List<FamilySketchJoint> joints, string what)
        {
            var ids = curves.Select(curve => curve.Id).ToHashSet();
            var follows = new Dictionary<(int Line, int End), (int Line, int End)>();
            foreach (var joint in joints.Where(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1
                         && ids.Contains(j.LineId) && ids.Contains(j.OtherLineId)))
            {
                var (one, other) = ((joint.LineId, joint.End), (joint.OtherLineId, joint.OtherEnd));
                foreach (var (from, to) in new[] { (one, other), (other, one) })
                    if (!follows.TryAdd(from, to) && follows[from] != to) throw new Unread(what);
            }

            var used = new HashSet<int>();
            var chains = new List<(IReadOnlyList<FamilyProfileCurve>, bool)>();
            void Run(int first, int entered)
            {
                var chain = new List<FamilyProfileCurve>();
                var (current, from) = (first, entered);
                while (true)
                {
                    if (!used.Add(current)) throw new Unread(what);
                    chain.Add(new(current, from == 1));
                    if (!follows.TryGetValue((current, 1 - from), out var next)) break;
                    if (next.Line == first)
                    {
                        if (next.End != entered) throw new Unread(what);
                        chains.Add((chain, true));
                        return;
                    }
                    (current, from) = next;
                }
                chains.Add((chain, false));
            }
            // The open chains first, each from an end nothing joins; what is left runs round.
            foreach (var curve in curves)
                for (int end = 0; end < 2; end++)
                    if (!used.Contains(curve.Id) && !follows.ContainsKey((curve.Id, end))) Run(curve.Id, end);
            foreach (var curve in curves)
                if (!used.Contains(curve.Id)) Run(curve.Id, 0);
            return chains;
        }

        /// <summary>A sweep: the sketch of its path, which is one chain of curves, or the lines of one sketch the curves of its 3D
        /// path were picked from; the sketch of its profile, loops of curves of which one may be left open where two of its curves
        /// end together without a join; the planes the profile is drawn from, the one it is drawn in standing on a curve of the
        /// path; and the side faces the two make. A profile that a loaded family draws has no sketch here
        /// (see <see cref="LoadedSweep"/>).</summary>
        private FamilySweepRecord Sweep(int key, List<FamilySketchLine> all, List<FamilySketchJoint> joints)
        {
            var record = Own(key, "sweep");
            long symbol = record.Integer("ProfileData.m_profileFamSymId");
            bool flipped = record.Integer("ProfileData.m_flippedX") != 0;
            double angle = record.Real("ProfileData.m_angle", -1);
            // Offsets and a path cut into segments are not computed, nor a sketched profile that is turned or mirrored.
            // An offset the profile was placed with leaves float noise behind when it is none (a bit above 1e-14 feet seen).
            // An offset that is not a number is no offset to ignore.
            double xOffset = record.Real("ProfileData.m_xOffset", -1), yOffset = record.Real("ProfileData.m_yOffset", -1);
            bool offset = !(Math.Abs(xOffset) <= 1e-9) || !(Math.Abs(yOffset) <= 1e-9);
            // A path cut into segments keeps the largest angle a piece of an arc of it may turn; one without that angle is not read.
            double segment = record.Integer("SweepElem.m_isTrajSegmented") != 0 ? record.Real("SweepElem.m_maxSegmentAngle", -1) : 0;
            if (record.Integer("SweepElem.m_isTrajSegmented") != 0 && !(segment > 0 && segment < Math.PI) || offset && symbol <= 0
                || symbol <= 0 && (flipped || angle != 0) || !double.IsFinite(xOffset) || !double.IsFinite(yOffset))
                throw new Unread($"profile or path of sweep {key}");
            (Record Sketch, double[] Origin, double[] Normal, List<FamilySketchLine> Lines) Drawn(string field)
            {
                var sketch = Own(Referenced(record.Integer(field)), "sketch of sweep " + key);
                if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"sketch of {key}");
                var (origin, normal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));
                return (sketch, origin, normal, all.Where(line => line.SketchId == sketch.Key).OrderBy(line => line.Id).ToList());
            }
            // The path of a 3D path names no sketch: its curves were picked from lines of one.
            int path3d = Referenced(record.Integer("SweepElem.m_path3dId"));
            SweepPath path;
            if (path3d > 0)
            {
                if (Referenced(record.Integer("SweepElem.m_pathSketchId")) > 0) throw new Unread($"path of sweep {key}");
                path = PickedPath(key, path3d, all, joints);
            }
            else
            {
                var drawn = Drawn("SweepElem.m_pathSketchId");
                if (Chains(drawn.Lines, joints, $"path of {key}") is not [var run]) throw new Unread($"path of {key}");
                path = new(drawn.Sketch, drawn.Origin, drawn.Normal, run.Curves, run.Closed, Tagged(drawn.Sketch), line => line);
            }
            // A closed path has no start: it is taken from a straight leg, so that each arc that rounds a corner follows the leg before it.
            if (path.Closed && path.Curves.Count > 1)
            {
                bool Arc(FamilyProfileCurve curve) => (path.Copies?.Lines.FirstOrDefault(line => line.Id == curve.LineId)
                    ?? all.First(line => line.Id == curve.LineId)).Arc != null;
                int first = path.Curves.ToList().FindIndex(curve => !Arc(curve));
                if (first > 0 && Arc(path.Curves[0])) path = path with { Curves = [.. path.Curves.Skip(first), .. path.Curves.Take(first)] };
            }
            // The lines a path took from the edges of an extrusion join the others only once the sweep is read.
            void Keep()
            {
                if (path.Copies is not { } copies) return;
                // A drawn member is a line of the file already; the path gives it its sketch.
                all.RemoveAll(line => copies.Lines.Any(copy => copy.Id == line.Id));
                all.AddRange(copies.Lines);
                joints.AddRange(copies.Joints);
                foreach (var (line, copy) in copies.Edges) _edgeCopies.Add(line, copy);
                foreach (var (line, edge) in copies.SweepEdges ?? new Dictionary<int, FamilySweepEdge>()) _sweepEdges.Add(line, edge);
                foreach (var (line, edge) in copies.SideEdges ?? new Dictionary<int, FamilySideEdge>()) _sideEdges.Add(line, edge);
            }
            if (symbol > 0)
            {
                var loaded = LoadedSweep(record, path, Referenced(symbol), flipped, angle, offset ? (xOffset, yOffset) : (0, 0));
                Keep();
                return loaded with { MaxSegment = segment };
            }
            var profile = Drawn("ProfileData.m_profileSketchId");
            var circles = SplitProfileCircles(profile.Sketch, profile.Lines);
            var loops = Chains(circles.Lines, [.. joints, .. circles.Joints], $"profile of {key}");
            if (loops.Count == 0 || loops.Count(loop => !loop.Closed) > 1) throw new Unread($"profile of {key}");

            var planes = new[] { "ProfileData.m_profileRefPlaneId", "ProfileData.m_thirdRefPlaneId", "ProfileData.m_fourthRefPlaneId" }
                .Select(field => Own(Referenced(record.Integer(field)), "profile plane of sweep " + key)).ToArray();
            // The first is the plane of the profile, and the other two are its own.
            if (planes.Any(plane => plane.ClassName != "ProfileRefPlane")
                || Referenced(planes[0].Integer("ProfileRefPlane.m_masterPlaneId")) > 0
                || planes.Skip(1).Any(plane => Referenced(plane.Integer("ProfileRefPlane.m_masterPlaneId")) != planes[0].Key)
                || Host(profile.Sketch)?.ElementId != planes[0].Key)
                throw new Unread($"profile planes of {key}");

            // The plane of the profile stands on a curve of the path; of a 3D path it names the member that stands for it.
            int on = path.OfPlane(Referenced(planes[0].Integer("ProfileRefPlane.m_curveElemId")))
                ?? throw new Unread($"profile plane of sweep {key}");
            var (sides, ends) = SideFaces(record, Tagged(profile.Sketch, circles.Tags), path.ByTag);
            var read = new FamilySweepRecord(key, path.Sketch.Key, path.Origin, path.Normal, path.Copies == null ? Host(path.Sketch) : null,
                path.Curves, path.Closed, profile.Sketch.Key, profile.Origin, profile.Normal, [.. loops.Select(loop => loop.Curves)], on, [.. planes.Select(Plane)],
                sides, ends, Facets(elements[key])) {
                Levels = Levels(elements[key]), EdgeRuns = EdgeRuns(record, path, path3d > 0),
                CategoryId = record.Find("GenSweep.m_categoryId", -1)?.Integer, MaterialId = record.Find("GenSweep.m_materialId", -1)?.Integer,
            };
            // The halves of a circle join the lines only once the sweep is read: one that is not leaves none behind.
            all.AddRange(circles.Halves);
            joints.AddRange(circles.Joints);
            Keep();
            return read with { MaxSegment = segment };
        }

        /// <summary>The profile <c>Profile</c> (0 or 1) of a swept blend that a sweep stands for (see <see cref="LoadedBlend"/>): the id
        /// of that sweep, and the side faces and end faces its history gives, from the tags of the profile family.</summary>
        private sealed record LoadedSweepOf(int Profile, int Id,
            Func<Func<long, int?>, (Dictionary<int, FamilySideFace> Sides, Dictionary<int, bool> Ends)> Faces);

        /// <summary>A sweep whose profile a loaded profile family draws: the sweep keeps one plane across its path, standing at a
        /// point of it, and the symbol of the family holds the values of the profile and what drives them.</summary>
        private FamilySweepRecord LoadedSweep(Record sweep, SweepPath path, int symbolKey, bool flipped, double angle, (double X, double Y) shift,
            LoadedSweepOf? ofBlend = null)
        {
            int key = sweep.Key;
            // Of a swept blend the sweep record holds the data of both profiles, one after the other.
            long Data(string field)
            {
                if (ofBlend == null) return sweep.Integer(field);
                long[] values = [.. sweep.Values.Where(item => item.Name == field).Select(item => item.Value.Integer)];
                if (values.Length != 2 || ofBlend.Profile is not (0 or 1)) throw new Unread($"profile planes of {key}");
                return values[ofBlend.Profile];
            }
            var plane = Own(Referenced(Data("ProfileData.m_profileRefPlaneId")), "profile plane of sweep " + key);
            if (plane.ClassName != "ProfileRefPlane" || plane.Integer("ProfileRefPlane.m_masterPlaneId") > 0
                || Data("ProfileData.m_thirdRefPlaneId") > 0 || Data("ProfileData.m_fourthRefPlaneId") > 0)
                throw new Unread($"profile planes of {key}");
            int on = path.OfPlane(Referenced(plane.Integer("ProfileRefPlane.m_curveElemId")))
                ?? throw new Unread($"profile plane of sweep {key}");
            int surface = plane.Pointer("DatumPlane.m_pSurface");
            double[] x = plane.Vector("Plane.m_xVec", surface), y = plane.Vector("Plane.m_yVec", surface);
            double[] at = plane.Vector("ProfileRefPlane.m_attachmentPoint", -1);

            var symbol = Symbol(_symbols.GetValueOrDefault(symbolKey) ?? throw new Unread($"profile symbol of sweep {key}"));
            var (family, link) = ProfileFamily(symbol.FamilyId, key);
            var (formulas, notRead) = ProfileFormulas(link, family.Records);
            var parameters = new Dictionary<long, long>();
            foreach (var association in symbol.Associations)
                if (!link.HostToNested.TryGetValue(association.ElementPropertyId, out long driven)
                    || !parameters.TryAdd(driven, association.FamilyParameterId))
                    throw new Unread($"association {association.ElementPropertyId} of the profile of sweep {key}");
            var values = new Dictionary<long, double>();
            foreach (long id in symbol.Values.Keys)
                if (link.HostToNested.TryGetValue(id, out long own)) values[own] = symbol.NumberOf(id, formulas?.Wholes.Contains(own) == true);

            // The history of a face names the curve of the profile family by its tag there.
            var (sides, ends) = ofBlend == null ? SideFaces(sweep, family.OfTag, path.ByTag) : ofBlend.Faces(family.OfTag);
            double[] normal = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]];
            return new(ofBlend?.Id ?? key, path.Sketch.Key, path.Origin, path.Normal, path.Copies == null ? Host(path.Sketch) : null, path.Curves,
                path.Closed, 0, at, normal, [], on, [Plane(plane)], new Dictionary<int, FamilySideFace>(), ends, Facets(elements[key]))
            {
                Loaded = new(family.Records, family.SketchId, family.Loops, at, x, y, flipped, angle, parameters, values) { Formulas = formulas, FormulasNotRead = notRead, Sides = sides, UnjoinedCorners = family.Unjoined, Shift = shift, LineOfTag = family.OfTag },
                EdgeHistory = ofBlend == null ? EdgeHistoryOf(sweep) : new Dictionary<int, int[]>(),
            };
        }

        /// <summary>The edges of a sweep that run along a segment of its path, by tag, with the curve of the path they run along: the
        /// history gives them as 1, the curve of the profile whose end is swept, which end, and the segment (the way it gives the
        /// side faces of that curve, which these edges bound). None where it holds none to read.</summary>
        private static IReadOnlyDictionary<int, FamilyProfileCurve> EdgeRuns(Record sweep, SweepPath path, bool picked)
        {
            var runs = new Dictionary<int, FamilyProfileCurve>();
            // A picked path stores the direction of each curve itself; a sketched path's chain is reconstructed from its lines.
            var directions = picked ? path.Curves.ToDictionary(curve => curve.LineId, curve => curve.Reversed) : null;
            try
            {
                foreach (var (tag, keys) in History(sweep, "GenSweepGStep").Edges)
                    if (keys is [1, _, 0 or 1, var along] && path.ByTag(along) is int run)
                        runs.Add(tag, new(run, directions?.GetValueOrDefault(run) == true));
            }
            catch (Unread) { runs.Clear(); }
            return runs;
        }

        /// <summary>The keys the history of a sweep gives each of its edges; none where it holds none to read.</summary>
        private static IReadOnlyDictionary<int, int[]> EdgeHistoryOf(Record sweep)
        {
            try { return History(sweep, "GenSweepGStep").Edges; }
            catch (Unread) { return new Dictionary<int, int[]>(); }
        }

        /// <summary>The document of the one loaded family <paramref name="hostFamily"/> stands for, read as a profile.</summary>
        private ((FamilyRecords Records, int SketchId, IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops, Func<long, int?> OfTag, int Unjoined) Family,
            LoadedFamily Link) ProfileFamily(long hostFamily, int sweep)
        {
            _links ??= NestedFamilies.Read(root, currentCopies, ownerId, block).Families;
            if (_links.Where(link => link.HostFamilyId == hostFamily).ToList() is not [var link])
                throw new Unread($"profile family of sweep {sweep} has no document of its own");
            try
            {
                // Two documents can have the same block number.
                if (!_profiles.TryGetValue((link.Block, link.OwnerId), out var family))
                    _profiles.Add((link.Block, link.OwnerId), family = new Reader(root, new Dictionary<int, Element>(), null,
                        link.OwnerId, currentCopies, link.Block, profile: true).ReadProfile());
                return (family, link);
            }
            catch (Exception ex) when (ex is RvtWriteRefusedException or Unread || MalformedInput.Is(ex))
            {
                throw new Unread($"profile family of sweep {sweep}: {ex.Message}");
            }
        }

        /// <summary>The formulas and size tables of a profile family that has formulas, as they calculate, or why they are not read
        /// exactly (its profile is then held as saved, whatever the host drives, and the reason is told by the refusal); both null
        /// for one that has none. A parameter the host does not give is never taken from the document, which may hold another type
        /// than the symbol the sweep uses.</summary>
        private (FamilyLoadedFormulas? Formulas, string? NotRead) ProfileFormulas(LoadedFamily link, FamilyRecords records)
        {
            if (records.FormulaParameterIds.Count == 0) return (null, null);
            if (_profileFormulas.TryGetValue((link.Block, link.OwnerId), out var known)) return known;
            (FamilyLoadedFormulas?, string?) result;
            try
            {
                var (formulas, error) = FamilyFormulas.Read(root, link.OwnerId, ids, currentCopies, link.Block);
                result = formulas == null ? (null, error ?? "no formulas") : (new FamilyLoadedFormulas(
                    (given, text) => formulas.Evaluate(given, text: text, givenOnly: true), formulas.Reporting)
                    { Bends = formulas.Bends, CalculatedFrom = formulas.CalculatedFrom,
                        Wholes = formulas.Declarations.Values.Where(row => row.Storage == StorageType.Integer).Select(row => row.Id).ToHashSet() }, null);
            }
            catch (Exception ex) when (ex is RvtWriteRefusedException or Unread || MalformedInput.Is(ex))
            {
                result = (null, ex.Message);
            }
            _profileFormulas.Add((link.Block, link.OwnerId), result);
            return result;
        }

        /// <summary>The records of the document of a profile family and the closed loops of the one sketch it draws.</summary>
        private (FamilyRecords Records, int SketchId, IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops, Func<long, int?> OfTag, int Unjoined) ReadProfile()
        {
            var records = Read([]) ?? throw new Unread("the document is not read");
            var drawn = records.Lines.Where(line => line.SketchId > 0).OrderBy(line => line.Id).ToList();
            var madeJoints = new List<FamilySketchJoint>();
            // A family placed in it would draw what its own sketch does not.
            if (records.Instances is { Count: > 0 } || drawn.Select(line => line.SketchId).Distinct().ToArray() is not [var sketch])
                throw new Unread("the profile is not one sketch");
            var circles = SplitProfileCircles(Own(sketch, "sketch"), drawn);
            List<FamilySketchJoint> joints = [.. records.Joints, .. circles.Joints];
            var loops = Chains(circles.Lines, joints, "loops");
            int unjoined = 0;
            if (loops.Any(loop => !loop.Closed))
            {
                // Lines that end together and no join says so (the sketch holds none for them) close a loop all the same, where each
                // such end meets one other and nothing else.
                var made = JoinByEnds(circles.Lines, loops) ?? throw new Unread("a loop is open");
                joints.AddRange(made);
                madeJoints.AddRange(made);
                unjoined = made.Count;
                loops = Chains(circles.Lines, joints, "loops");
            }
            if (loops.Any(loop => !loop.Closed)) throw new Unread("a loop is open");
            return (records with { Lines = [.. records.Lines, .. circles.Halves], Joints = joints, MadeJoints = madeJoints }, sketch,
                [.. loops.Select(loop => loop.Curves)], Tagged(Own(sketch, "sketch"), circles.Tags), unjoined);
        }

        /// <summary>The lines of the profile of a sweep with each circle the sketch holds as one closed arc taken for its two half
        /// arcs (as the profile of an extrusion has them), which meet at both ends, and the line each half has by its tag.</summary>
        private sealed record ProfileCircles(List<FamilySketchLine> Lines, List<FamilySketchLine> Halves, List<FamilySketchJoint> Joints,
            Dictionary<int, int> Tags);

        private ProfileCircles SplitProfileCircles(Record sketch, List<FamilySketchLine> lines)
        {
            var found = new ProfileCircles([.. lines], [], [], []);
            var closed = lines.Where(line => (line.Arc != null || line.Ellipse != null)
                && Enumerable.Range(0, 3).All(i => Math.Abs(line.Start[i] - line.End[i]) <= 1e-6)).ToList();
            // Only curves that need splitting depend on the sketch's history table.
            if (closed.Count == 0) return found;
            var numbers = CurveNumbers(sketch);
            var elementsByNumber = SketchElements(sketch);
            var byId = lines.ToDictionary(line => line.Id);
            var arcs = sketch.Slots.Where(slot => sketch.SlotClass(slot) == "GArc").ToArray();
            foreach (var circle in closed.Where(line => line.Arc != null))
            {
                // The two arcs of the sketch about the centre of the closed arc and of its radius are its halves.
                var halves = arcs.Where(slot => Arc(sketch, slot) is var arc && Math.Abs(arc.Radius - circle.Arc!.Radius) <= 1e-6
                    && Enumerable.Range(0, 3).All(i => Math.Abs(arc.Center[i] - circle.Arc.Center[i]) <= 1e-6)).ToArray();
                // Anything else stays one closed arc, which what builds the model refuses.
                if (SplitCircle(sketch, halves, numbers, elementsByNumber, byId) is not { } split) continue;
                found.Lines.Remove(circle);
                foreach (var (tag, half) in split)
                {
                    if (!found.Tags.TryAdd(tag, half.Id)) throw new Unread($"circle of sketch {sketch.Key}");
                    found.Lines.Add(half);
                    found.Halves.Add(half);
                }
                found.Joints.Add(new(split[0].Half.Id, 1, split[1].Half.Id, 0));
                found.Joints.Add(new(split[1].Half.Id, 1, split[0].Half.Id, 0));
            }
            // A whole ellipse the sketch holds as one closed curve is two halves in the same way.
            var ovals = sketch.Slots.Where(slot => sketch.SlotClass(slot) == "GEllipse").ToArray();
            foreach (var oval in closed.Where(line => line.Ellipse != null))
            {
                var halves = ovals.Where(slot => Ellipse(sketch, slot) is { } part && Math.Abs(part.XRadius - oval.Ellipse!.XRadius) <= 1e-6
                    && Math.Abs(part.YRadius - oval.Ellipse.YRadius) <= 1e-6
                    && Enumerable.Range(0, 3).All(i => Math.Abs(part.Center[i] - oval.Ellipse.Center[i]) <= 1e-6)).ToArray();
                if (SplitEllipse(sketch, halves, numbers, elementsByNumber, byId) is not { } split) continue;
                found.Lines.Remove(oval);
                foreach (var (tag, half) in split)
                {
                    if (!found.Tags.TryAdd(tag, half.Id)) throw new Unread($"ellipse of sketch {sketch.Key}");
                    found.Lines.Add(half);
                    found.Halves.Add(half);
                }
                found.Joints.Add(new(split[0].Half.Id, 1, split[1].Half.Id, 0));
                found.Joints.Add(new(split[1].Half.Id, 1, split[0].Half.Id, 0));
            }
            return found;
        }

        /// <summary>The path of a sweep: the sketch it lies in (where its plane is and its normal), its curves in order and whether
        /// they close, the sketch line of each curve tag of the path, and the sketch line a plane of the profile stands on by the
        /// element it names.</summary>
        private sealed record SweepPath(Record Sketch, double[] Origin, double[] Normal, IReadOnlyList<FamilyProfileCurve> Curves,
            bool Closed, Func<long, int?> ByTag, Func<int, int?> OfPlane, PathCopies? Copies = null);

        /// <summary>The lines of a path picked from the edges of a cap of an extrusion, which no sketch holds, the joins of their
        /// ends, and what each is the edge of (<see cref="FamilyEdgeCopy"/>), by the id of the line.</summary>
        private sealed record PathCopies(IReadOnlyList<FamilySketchLine> Lines, IReadOnlyList<FamilySketchJoint> Joints,
            IReadOnlyDictionary<int, FamilyEdgeCopy> Edges, IReadOnlyDictionary<int, FamilySweepEdge>? SweepEdges = null,
            IReadOnlyDictionary<int, FamilySideEdge>? SideEdges = null);

        /// <summary>What a member of a 3D path was picked from: a line (<c>Edge</c> null), or the edge of an extrusion with that
        /// tag (<c>Element</c> is the extrusion).</summary>
        private readonly record struct PickedMember(int Element, int? Edge = null, bool Free = false);

        private Dictionary<long, int> PathMembers(Record path) =>
            path.Slots.Where(i => path.SlotClass(i) == "Path3dGroupHelper").ToArray() is [var helper]
                ? Elements(path, path.Pointer("GroupHelper.m_pElemIdsPairSet", helper))
                : throw new Unread($"members of path {path.Key}");

        // Even when the sweep itself is not read, the curve tags say which members were used. A membership backlink alone
        // does not; nor does a table entry whose tag is not used by a curve. When the curve tags cannot be resolved, which
        // members the curves use is not known, so any line that a linked member names may be picked.
        private Dictionary<int, IReadOnlySet<int>> ReadPathPicks(IEnumerable<FamilyReferrer> referrers,
            Dictionary<int, FamilySketchLine> lines)
        {
            var backlinks = referrers.Where(r => r.Field == "Path3dMembership.GroupMembership.m_groupId")
                .ToLookup(r => r.TargetId, r => r.RecordId);
            var sources = referrers.Where(r => r.Field == "EdgeRefCurveData.GeomRef.m_elemId" && lines.ContainsKey(r.TargetId))
                .ToLookup(r => r.RecordId, r => r.TargetId);
            var result = new Dictionary<int, IReadOnlySet<int>>();
            foreach (var path in _own.Values.Where(record => record.ClassName == "Path3d"))
            {
                var picks = new HashSet<int>();
                var linked = backlinks[path.Key].ToHashSet();
                try
                {
                    var members = PathMembers(path);
                    foreach (int loop in path.Pointers("Path3d.m_curveLoops", -1))
                        foreach (int curve in path.Pointers("CurveLoop.m_curves", loop))
                        {
                            long tag = path.Integer("GInfo.m_tag", curve);
                            if (!members.TryGetValue(tag, out int member) || !linked.Contains(member))
                                throw new Unread($"member of curve {tag} of path {path.Key}");
                            picks.UnionWith(sources[member].Where(source => !members.ContainsValue(source)));
                        }
                }
                // The path need not be computable when its sweep is not used; then any line a linked member names may be picked.
                catch (Unread) { picks.UnionWith(linked.SelectMany(member => sources[member])); }
                if (picks.Count > 0) result.Add(path.Key, picks);
            }
            return result;
        }

        /// <summary>The path of a sweep along a 3D path: its record holds the curves (straight lines, in the order the path runs)
        /// and names, by the index of each, the member element that stands for it, which names the line it was picked from. The
        /// lines are those of one sketch that lie where their curves do, and the path is as they are drawn. A path picked from
        /// the edges of one cap of an extrusion lies in the plane of that cap, and its lines are copies of the lines of the profile
        /// (<see cref="FamilyCapEdge"/>).</summary>
        private SweepPath PickedPath(int sweep, int key, List<FamilySketchLine> all, List<FamilySketchJoint> joints)
        {
            var path = Own(key, "path of sweep " + sweep);
            if (path.ClassName != "Path3d" || Referenced(path.Integer("SketchBase.m_userId")) != sweep
                || path.Pointers("Path3d.m_curveLoops", -1) is not [var loop]
                || path.Integer("CurveLoop.m_open", loop) is not (0 or 1))
                throw new Unread($"path of sweep {sweep}");
            var members = PathMembers(path);
            var curves = new List<(int Tag, double[] Start, double[] End)>();
            var arcs = new HashSet<int>();
            var picks = new Dictionary<int, int>();
            var ofMember = new Dictionary<int, int>();
            var copies = new Dictionary<int, FamilyEdgeCopy>();
            var sweepEdges = new Dictionary<int, FamilySweepEdge>();
            var sideEdges = new Dictionary<int, FamilySideEdge>();
            int edgeNormal = -1;
            var copied = new List<FamilySketchLine>();
            var drawn = new List<FamilySketchLine>();
            var curveSlots = path.Pointers("CurveLoop.m_curves", loop);
            if (path.Integer("CurveLoop.m_open", loop) == 0 && WholeCircle(sweep, key, path, curveSlots, members, all) is { } whole) return whole;
            foreach (int curve in curveSlots)
            {
                // A spline and what else a path may be need more than the lines and arcs of a sketch.
                bool arc = path.SlotClass(curve) == "GArc";
                if (!arc && path.SlotClass(curve) != "GLine") throw new Unread($"path of sweep {sweep} is no row of lines and arcs");
                int tag = (int)path.Integer("GInfo.m_tag", curve);
                if (!members.TryGetValue(tag, out int member)) throw new Unread($"member of curve {tag} of the path of sweep {sweep}");
                var (start, end) = arc ? ArcEnds(Arc(path, curve)) : Ends(path, curve);
                curves.Add((tag, start, end));
                if (arc) arcs.Add(tag);
                var pick = PickedLine(member, key, sweep, members.Values);
                int line = pick.Element;
                if (pick.Free)
                {
                    if (arc) throw new Unread($"path of sweep {sweep} has a drawn arc");
                    drawn.Add(new(member, key, true, start, end));
                }
                else if (pick.Edge is int edge)
                {
                    // The id of a copy is the id of no element and of no half of a circle, whether that is made yet or only when the
                    // profile of this sweep is read, and no other copy has it.
                    int copy = FamilyCapEdge.CopyIdBelow(all.Select(existing => existing.Id), [.. _edgeCopies.Keys, .. copies.Keys, .. sideEdges.Keys], 1)
                        ?? throw new Unread($"ids of the path of sweep {sweep}");
                    if (_readSweeps.TryGetValue(pick.Element, out var swept))
                    {
                        var onSweep = FamilyCapEdge.PickOnSweep(swept, edge, all, copy, key, member, start, end, out string? notOnSweep)
                            ?? throw new Unread($"path of sweep {sweep}: {notOnSweep}");
                        line = onSweep.Line.Id;
                        copied.Add(onSweep.Line);
                        sweepEdges.Add(line, onSweep.Edge);
                        edgeNormal = onSweep.Normal;
                    }
                    else if (_readExtrusions[pick.Element].EdgeHistory.GetValueOrDefault(edge) is [2, ..])
                    {
                        var side = FamilyCapEdge.PickSide(_readExtrusions[pick.Element], edge, all, joints, copy, key, member, start, end,
                            out string? notSide) ?? throw new Unread($"path of sweep {sweep}: {notSide}");
                        line = side.Line.Id;
                        copied.Add(side.Line);
                        sideEdges.Add(line, side.Edge);
                    }
                    else
                    {
                        var made = FamilyCapEdge.Pick(_readExtrusions[pick.Element], edge, all, copy, key, member, start, end, out string? reason)
                            ?? throw new Unread($"path of sweep {sweep}: {reason}");
                        line = made.Line.Id;
                        copied.Add(made.Line);
                        copies.Add(line, made.Copy);
                    }
                }
                if (!picks.TryAdd(tag, line)) throw new Unread($"path of sweep {sweep}");
                ofMember[member] = line;
            }
            if (copies.Count > 0 && copies.Count + sideEdges.Count != picks.Count) throw new Unread($"path of sweep {sweep} of edges and lines");
            // The one edge of a sweep is the whole path; the corner of a path of several is not read.
            if (sweepEdges.Count > 0 && (sweepEdges.Count != picks.Count || picks.Count != 1 || copies.Count > 0))
                throw new Unread($"path of sweep {sweep} of edges of a sweep");
            if (drawn.Count > 0 && drawn.Count != picks.Count) throw new Unread($"path of sweep {sweep} of drawn curves and picks");
            // A drawn curve takes the place of the line the member has, which is no line of a sketch.
            if (FamilyPickedPath.From(curves, path.Integer("CurveLoop.m_open", loop) == 0, picks,
                    all.Where(line => drawn.All(made => made.Id != line.Id)).Concat(copied).Concat(drawn).ToDictionary(line => line.Id), arcs,
                    out string? why) is not { } picked)
                throw new Unread($"path of sweep {sweep}: {why}");
            if (drawn.Count > 0)
            {
                var flat = FamilyPickedPath.Plane(curves, out string? scattered) ?? throw new Unread($"path of sweep {sweep}: {scattered}");
                return new(path, flat.Origin, flat.Normal, picked.Curves, picked.Closed, tag => picks.TryGetValue((int)tag, out int line) ? line : null,
                    member => ofMember.TryGetValue(member, out int line) ? line : null,
                    new PathCopies(drawn, FamilyPickedPath.Joins(picked.Curves, picked.Closed), new Dictionary<int, FamilyEdgeCopy>()));
            }
            // Side edges, with cap edges between them: round one side face of one extrusion, in the plane the curves of the path lie in.
            if (sideEdges.Count > 0)
            {
                if (copies.Count + sideEdges.Count != picks.Count || picks.Count < 2 || arcs.Count > 0
                    || sideEdges.Values.Select(side => side.ExtrusionId).Concat(copies.Values.Select(copy => copy.ExtrusionId)).Distinct().Count() != 1
                    || !FamilyCapEdge.FaceCorners(picked.Curves, picked.Closed, copies, sideEdges, joints))
                    throw new Unread($"path of sweep {sweep}: edges round no side face");
                var face = FamilyPickedPath.Plane(curves, out string? bent) ?? throw new Unread($"path of sweep {sweep}: {bent}");
                return new(path, face.Origin, face.Normal, picked.Curves, picked.Closed, tag => picks.TryGetValue((int)tag, out int line) ? line : null,
                    member => ofMember.TryGetValue(member, out int line) ? line : null,
                    new PathCopies(copied, FamilyPickedPath.Joins(picked.Curves, picked.Closed), copies, SideEdges: sideEdges));
            }
            if (sweepEdges.Count > 0)
            {
                var edgeOrigin = new double[3];
                edgeOrigin[edgeNormal] = curves[0].Start[edgeNormal];
                var edgeAxis = new double[3];
                edgeAxis[edgeNormal] = 1;
                return new(path, edgeOrigin, edgeAxis, picked.Curves, picked.Closed, tag => picks.TryGetValue((int)tag, out int line) ? line : null,
                    member => ofMember.TryGetValue(member, out int line) ? line : null,
                    new PathCopies(copied, [], new Dictionary<int, FamilyEdgeCopy>(), sweepEdges));
            }
            if (copies.Count > 0)
            {
                var one = FamilyCapEdge.OneCap(copies.Values, out string? several) ?? throw new Unread($"path of sweep {sweep}: {several}");
                var joined = FamilyCapEdge.Joins(picked.Curves, picked.Closed, copies, joints, out string? apart)
                    ?? throw new Unread($"path of sweep {sweep}: {apart}");
                var extrusion = _readExtrusions[one.ExtrusionId];
                return new(path, FamilyCapEdge.CapOrigin(extrusion, one.EndCap), extrusion.PlaneNormal, picked.Curves, picked.Closed,
                    tag => picks.TryGetValue((int)tag, out int line) ? line : null,
                    member => ofMember.TryGetValue(member, out int line) ? line : null, new PathCopies(copied, joined, copies));
            }
            var sketch = Own(picked.SketchId, "sketch of the path of sweep " + sweep);
            if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"sketch of {sweep}");
            var (origin, normal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));
            return new(sketch, origin, normal, picked.Curves, picked.Closed, tag => picks.TryGetValue((int)tag, out int line) ? line : null,
                member => ofMember.TryGetValue(member, out int line) ? line : null);
        }

        /// <summary>The path that is one whole circle of a sketch picked as one member: Revit keeps it as two arcs, of which only one
        /// names the member (the table of members has no entry for the tag of the other). Both lie on the circle the line is, run
        /// between them once round it, and meet end to end. The path is then the line, closed. Null for any other path.</summary>
        private SweepPath? WholeCircle(int sweep, int key, Record path, IReadOnlyList<int> slots, Dictionary<long, int> members,
            List<FamilySketchLine> all)
        {
            if (slots.Count != 2 || slots.Any(slot => path.SlotClass(slot) != "GArc")) return null;
            var named = slots.Where(slot => members.ContainsKey(path.Integer("GInfo.m_tag", slot))).ToList();
            if (named.Count != 1) return null;
            long tag = path.Integer("GInfo.m_tag", named[0]), other = path.Integer("GInfo.m_tag", slots.Single(slot => slot != named[0]));
            int member = members[tag];
            if (PickedLine(member, key, sweep, members.Values) is not { Edge: null } pick
                || all.FirstOrDefault(line => line.Id == pick.Element) is not { Arc: { } circle } line
                || !Enumerable.Range(0, 3).All(i => Math.Abs(line.Start[i] - line.End[i]) <= 1e-6))
                return null;
            var (first, second) = (Arc(path, slots[0]), Arc(path, slots[1]));
            double[] Normal(FamilyArc arc) => [arc.XAxis[1] * arc.YAxis[2] - arc.XAxis[2] * arc.YAxis[1],
                arc.XAxis[2] * arc.YAxis[0] - arc.XAxis[0] * arc.YAxis[2], arc.XAxis[0] * arc.YAxis[1] - arc.XAxis[1] * arc.YAxis[0]];
            bool OnCircle(FamilyArc arc) => Math.Abs(arc.Radius - circle.Radius) <= 1e-6
                && Enumerable.Range(0, 3).All(i => Math.Abs(arc.Center[i] - circle.Center[i]) <= 1e-6)
                && Math.Abs(Math.Abs(Enumerable.Range(0, 3).Sum(i => Normal(arc)[i] * Normal(circle)[i])) - 1) <= 1e-9;
            var ((start, stop), (next, last)) = (ArcEnds(first), ArcEnds(second));
            bool Meet(double[] one, double[] two) => Enumerable.Range(0, 3).All(i => Math.Abs(one[i] - two[i]) <= 1e-6);
            if (!OnCircle(first) || !OnCircle(second) || !Meet(stop, next) || !Meet(last, start)
                || Math.Abs(Math.Abs(first.EndAngle - first.StartAngle) + Math.Abs(second.EndAngle - second.StartAngle) - 2 * Math.PI) > 1e-6)
                return null;
            var sketch = Own(line.SketchId, "sketch of the path of sweep " + sweep);
            if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"sketch of {sweep}");
            var (origin, normal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));
            return new(sketch, origin, normal, [new(line.Id, false)], true, tagged => tagged == tag || tagged == other ? line.Id : null,
                picked => picked == member ? line.Id : null);
        }

        /// <summary>The line a member of a 3D path was picked from: the data of its curve refers to three things, the member before
        /// it and the member after it in the path (when it has them) and the line, a whole curve of an element no member of the path
        /// is. A member picked from an edge of an extrusion read names that extrusion, with the tag of the edge as its geometry tag.</summary>
        private PickedMember PickedLine(int member, int path, int sweep, IReadOnlyCollection<int> members)
        {
            var element = Own(member, "member of the path of sweep " + sweep);
            if (element.ClassName != "CurveElem"
                || !element.Values.Any(item => item.Name == "GroupMembership.m_groupId" && element.SlotClass(item.Slot) == "Path3dMembership"
                    && Referenced(item.Value.Integer) == path)
                || element.Slots.Where(i => element.SlotClass(i) == "EdgeRefCurveData").ToArray() is not [var data])
                throw new Unread($"member {member} of the path of sweep {sweep}");
            var references = new List<FamilyReference>();
            foreach (var (name, value) in element.In(data))
            {
                if (name == "GeomRef.m_elemId") references.Add(new(Referenced(value.Integer), -1, -1));
                else if (name == "GeomRef.m_geomTag" && references.Count > 0) references[^1] = references[^1] with { GeometryTag = (int)value.Integer };
                else if (name == "GeomRef.m_subTag" && references.Count > 0) references[^1] = references[^1] with { SubTag = (int)value.Integer };
            }
            var outside = references.Where(reference => reference.ElementId > 0 && !members.Contains(reference.ElementId)).ToArray();
            // A member that refers to nothing but the members next to it was drawn, not picked: no relation of the file moves it but
            // those that name it.
            if (outside.Length == 0) return new(member, Free: true);
            if (outside is [{ SubTag: -1 } picked])
            {
                if (_readExtrusions.ContainsKey(picked.ElementId)) return new(picked.ElementId, picked.GeometryTag);
                if (picked.GeometryTag == 0) return new(picked.ElementId);
                // An edge of a sweep of a loaded profile.
                if (_readSweepOnDemand(picked.ElementId) is { Loaded: not null }) return new(picked.ElementId, picked.GeometryTag);
                // An edge of a combination that is the edge of an extrusion it joins.
                if (_own.TryGetValue(picked.ElementId, out var combination) && combination.ClassName == "FamilyGeomCombination"
                    && CombinationEdge(combination, picked.GeometryTag) is { } from
                    && (_readExtrusions.ContainsKey(from.Member) || _readSweepOnDemand(from.Member) is { Loaded: not null }))
                    return new(from.Member, from.Edge);
            }
            throw new Unread($"member {member} of the path of sweep {sweep}");
        }

        /// <summary>The member of a combination an edge of it is, and the tag the edge has in that member. The step that adds a member
        /// lists the edges it makes with the keys 3, the tag of the edge in the member, a number that names the step (the same for all
        /// its edges and its faces), and -1; an edge of a step that cuts has other keys, and one that two steps list is no edge of one
        /// member. Null when the combination holds no such edge.</summary>
        private (int Member, int Edge)? CombinationEdge(Record combination, int tag)
        {
            (int Member, int Edge)? found = null;
            foreach (int step in combination.Slots.Where(slot => combination.SlotClass(slot) == "AddGeomToCombinationGStep"))
            {
                var entries = new List<(int Tag, List<long> Keys)>();
                int? member = null;
                foreach (var (name, value) in combination.In(step))
                {
                    if (name == "EdgeHistEntry.m_id") entries.Add(((int)value.Integer, []));
                    else if (name.StartsWith("EdgeHist.m_keys@", StringComparison.Ordinal) && entries.Count > 0) entries[^1].Keys.Add(value.Integer);
                    else if (name == "AddGeomToCombinationGStep.m_memberId") member = Referenced(value.Integer);
                }
                if (entries.Where(entry => entry.Tag == tag).ToList() is not [var edge]) continue;
                if (found != null || member is not int owner || edge.Keys is not [3, >= 0 and < int.MaxValue and var memberTag, var place, -1]
                    || entries.Any(entry => entry.Keys is not [3, _, _, -1] || entry.Keys[2] != place))
                    return null;
                found = (owner, (int)memberTag);
            }
            return found;
        }

        /// <summary>The line of a sketch for each tag of its curves; the halves of a circle (by their tags) are lines of their own.</summary>
        private Func<long, int?> Tagged(Record sketch, Dictionary<int, int>? halves = null)
        {
            var numbers = CurveNumbers(sketch);
            var held = SketchElements(sketch);
            return tag => halves?.TryGetValue((int)tag, out int half) == true ? half
                : numbers.TryGetValue((int)tag, out long number) && held.TryGetValue(number, out int id) ? id : null;
        }

        /// <summary>The side faces of a sweep by their geometry tags: the history of a face names the curve of the profile and
        /// the curve of the path it is swept along by their tags. A tag of a curve its sketch no longer holds names no face. The faces
        /// at the ends of a path that does not close name neither (keys 1 and 2, the way the caps of an extrusion are named): the
        /// one at its start (false) and the one at its end (true). Their second key is -1, or numbers the region of the profile
        /// the face closes.</summary>
        private (Dictionary<int, FamilySideFace> Sides, Dictionary<int, bool> Ends) SideFaces(Record sweep, Func<long, int?> ofProfile,
            Func<long, int?> ofPath)
        {
            if (sweep.Slots.Where(i => sweep.SlotClass(i) == "GenSweepGStep").ToArray() is not [var step])
                throw new Unread($"history of {sweep.Key}");
            var history = new List<(int Tag, List<long> Keys)>();
            foreach (var (name, value) in sweep.In(step))
            {
                if (name == "FaceHistEntry.m_id") history.Add(((int)value.Integer, []));
                else if (name.StartsWith("FaceHist.m_keys@", StringComparison.Ordinal) && history.Count > 0)
                    history[^1].Keys.Add(value.Integer);
            }
            var sides = new Dictionary<int, FamilySideFace>();
            var ends = new Dictionary<int, bool>();
            foreach (var (tag, keys) in history)
                if (keys is [3, var across, var along] && ofProfile(across) is int line && ofPath(along) is int run
                        && !sides.TryAdd(tag, new(line, run))
                    || keys is [1 or 2, _, -1] && !ends.TryAdd(tag, keys[0] == 2))
                    throw new Unread($"history of {sweep.Key}");
            return (sides, ends);
        }

        /// <summary>The face tags whose stored faces are all flat and lie in one plane square to an axis: the axis and the plane of each.</summary>
        private static Dictionary<int, (int Axis, double At)> Levels(Element element)
        {
            var levels = new Dictionary<int, (int Axis, double At)>();
            foreach (var group in TaggedFaces(FamilyRecordReader.Body(element)?.Faces ?? []).GroupBy(face => face.GInfoTag))
            {
                var faces = group.ToList();
                if (faces.Any(face => face.CurvedSurface || face.Surface != null || face.OuterVertices is not { Count: >= 3 } || face.Normal.Length != 3
                        || face.OuterVertices.Any(point => point.Length != 3)))
                    continue;
                int axis = Enumerable.Range(0, 3).FirstOrDefault(i => faces.All(face => Math.Abs(Math.Abs(face.Normal[i]) - 1) <= 1e-6), -1);
                if (axis < 0) continue;
                double at = faces[0].OuterVertices![0][axis];
                if (faces.All(face => face.OuterVertices!.All(point => Math.Abs(point[axis] - at) <= 1e-6))) levels[group.Key] = (axis, at);
            }
            return levels;
        }

        /// <summary>How many facets the file stores for each face tag (<see cref="FacetCounts"/>): a curved side is a row of flat facets. The faces counted
        /// are those the saved state is compared with, which leave out the faces of untaken geometry nodes.</summary>
        private static Dictionary<int, int> Facets(Element element) => FacetCounts(TaggedFaces(FamilyRecordReader.Body(element)?.Faces ?? []));

        /// <summary>The face of a member that each face of a combination is, by the tag of the face of the combination (see
        /// <see cref="MemberFaces"/>).</summary>
        private IReadOnlyDictionary<int, FamilyFaceOrigin>? CombinationFaces(Record record, IReadOnlyList<int> members) =>
            CombinationSteps(record, "Face", out var numbers) is { } steps ? MemberFaces(steps, members, numbers) : null;

        /// <summary>The edge of a member that each edge of a combination is, read as <see cref="CombinationFaces"/> reads faces.</summary>
        private IReadOnlyDictionary<int, FamilyFaceOrigin>? CombinationEdges(Record record, IReadOnlyList<int> members) =>
            CombinationSteps(record, "Edge", out var numbers) is { } steps ? MemberEdges(steps, members, numbers) : null;

        /// <summary>The steps that add a member to a combination, each with the member and the faces or edges (<paramref name="kind"/>
        /// "Face" or "Edge") it lists with their keys; null when the group of the combination does not read.</summary>
        private List<(int? Member, List<(int Tag, List<long> Keys)> Entries)>? CombinationSteps(Record record, string kind,
            out Dictionary<int, long>? numbers)
        {
            numbers = null;
            if (record.Values.Where(item => item.Name == "GroupHelper.m_pElemIdsPairSet").ToList() is [var helper])
            {
                numbers = [];
                try
                {
                    foreach (var (number, element) in Elements(record, record.Pointer(helper.Name, helper.Slot)))
                        if (!numbers.TryAdd(element, number)) return null;
                }
                // A group that does not read so names no face; the combination is read all the same.
                catch (Unread) { return null; }
            }
            var steps = new List<(int? Member, List<(int Tag, List<long> Keys)> Entries)>();
            foreach (int step in record.Slots.Where(slot => record.SlotClass(slot) == "AddGeomToCombinationGStep"))
            {
                var entries = new List<(int Tag, List<long> Keys)>();
                int? member = null;
                foreach (var (name, value) in record.In(step))
                {
                    if (name == kind + "HistEntry.m_id") entries.Add(((int)value.Integer, []));
                    else if (name.StartsWith(kind + "Hist.m_keys@", StringComparison.Ordinal) && entries.Count > 0)
                        entries[^1].Keys.Add(value.Integer);
                    else if (name == "AddGeomToCombinationGStep.m_memberId") member = Referenced(value.Integer);
                }
                steps.Add((member, entries));
            }
            return steps;
        }

        private static (Dictionary<int, int[]> Faces, Dictionary<int, int[]> Edges) History(Record record,
            string stepClass = "ExtrusionGStep")
        {
            if (record.Slots.Where(i => record.SlotClass(i) == stepClass).ToArray() is not [var step])
                throw new Unread($"history of {record.Key}");
            var faces = new Dictionary<int, List<int>>();
            var edges = new Dictionary<int, List<int>>();
            List<int>? current = null;
            foreach (var (name, value) in record.In(step))
            {
                if (name is "FaceHistEntry.m_id" or "EdgeHistEntry.m_id")
                {
                    var table = name == "FaceHistEntry.m_id" ? faces : edges;
                    if (!table.TryAdd((int)value.Integer, current = [])) throw new Unread($"history of {record.Key}");
                }
                else if (name.StartsWith("FaceHist.m_keys", StringComparison.Ordinal)
                    || name.StartsWith("EdgeHist.m_keys", StringComparison.Ordinal))
                {
                    if (!name.EndsWith('#') && value.Integer != -1) current?.Add((int)value.Integer);
                }
            }
            return (faces.ToDictionary(p => p.Key, p => p.Value.ToArray()),
                edges.ToDictionary(p => p.Key, p => p.Value.ToArray()));
        }

        /// <summary>The number of the sketch element of each profile curve tag, by the step that rebuilds the curves.</summary>
        private static Dictionary<int, long> CurveNumbers(Record sketch)
        {
            var keys = new Dictionary<int, List<long>>();
            foreach (int step in sketch.Slots.Where(i => sketch.SlotClass(i) == "RegenSketchCurvesGStep"))
            {
                List<long>? current = null;
                foreach (var (name, value) in sketch.In(step))
                {
                    if (name == "CurveHistEntry.m_id")
                    {
                        if (!keys.TryGetValue((int)value.Integer, out current)) keys.Add((int)value.Integer, current = []);
                    }
                    else if (name.StartsWith("CurveHist.m_keys@", StringComparison.Ordinal) && value.Integer != -1)
                        current?.Add(value.Integer);
                }
            }
            return keys.Where(p => p.Value is [1, _]).ToDictionary(p => p.Key, p => p.Value[1]);
        }

        private Dictionary<long, int> SketchElements(Record sketch) => Elements(sketch, sketch.Pointer("Sketch.m_elemIdsPairSet"));

        /// <summary>The element of each index of a set of elements and their indexes (of a sketch, or of a 3D path).</summary>
        private Dictionary<long, int> Elements(Record record, int set)
        {
            var found = record.In(set).Where(i => i.Name == "ElementIdPlusIndex.m_elementId").Select(i => i.Value.Integer).ToList();
            var numbers = record.In(set).Where(i => i.Name == "ElementIdPlusIndex.m_index").Select(i => i.Value.Integer).ToList();
            if (found.Count != numbers.Count || numbers.Distinct().Count() != numbers.Count)
                throw new Unread($"elements of {record.ClassName} {record.Key}");
            return numbers.Zip(found).ToDictionary(p => p.First, p => Referenced(p.Second));
        }

        /// <summary>Whether a profile curve runs from the end of its sketch line to the start; their ends differ only along
        /// the normal of the sketch. The link between them is already recorded.</summary>
        private static bool Reversed((double[] Start, double[] End) curve, FamilySketchLine line, double[] normal,
            int extrusion)
        {
            bool Same(double[] a, double[] b)
            {
                double along = Enumerable.Range(0, 3).Sum(i => (a[i] - b[i]) * normal[i]);
                return Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - b[i] - along * normal[i]) <= 1e-6);
            }
            if (Same(curve.Start, line.Start) && Same(curve.End, line.End)) return false;
            if (Same(curve.Start, line.End) && Same(curve.End, line.Start)) return true;
            throw new Unread($"profile curve of {extrusion} off its line {line.Id}");
        }

        /// <summary>What the sketch plane of a sketch follows; null when it follows nothing.</summary>
        private FamilyReference? Host(Record sketch) => Follows(PlaneOfSketch(sketch));

        private Record PlaneOfSketch(Record sketch) =>
            Own(Referenced(sketch.Integer("Sketch.m_sketchPlaneId")), "sketch plane of sketch " + sketch.Key);

        /// <summary>What a sketch plane follows; null when it follows nothing.</summary>
        private FamilyReference? Follows(Record plane)
        {
            int reference = plane.Pointer("SketchPlane.m_oPlaneRef");
            switch (plane.SlotClass(reference))
            {
                case "DummyPlaneRef" when plane.Integer("GeomRef.m_elemId", reference) <= 0:
                    return null;
                // The plane of a plan view of the family: no dimension measures a view, so nothing moves it.
                case "OnDBViewPlaneRef" when _own.GetValueOrDefault(Referenced(plane.Integer("OneElementMovablePlaneRef.m_datumPlaneId", reference)))
                        is { ClassName: "DBViewPlan" }:
                    return null;
                case "OnDatumPlaneRef":
                    return new(Referenced(plane.Integer("OneElementMovablePlaneRef.m_datumPlaneId", reference)), -1, -1);
                case "GeomOnPlaneRef":
                    return new(Referenced(plane.Integer("GeomRef.m_elemId", reference)),
                        (int)plane.Integer("GeomRef.m_geomTag", reference),
                        (int)plane.Integer("GeomRef.m_subTag", reference));
                default:
                    throw new Unread($"{plane.SlotClass(reference)} of sketch plane {plane.Key}");
            }
        }

        private static Dictionary<int, int> Materials(Element element)
        {
            var materials = new Dictionary<int, int>();
            foreach (var face in FamilyRecordReader.Body(element)?.Faces ?? [])
                if (face.GInfoFlags != null && face.RenderStyleId is int material
                    && !materials.TryAdd(face.GInfoTag, material) && materials[face.GInfoTag] != material)
                    throw new Unread($"materials of {element.Id}");
            return materials;
        }
    }
}
