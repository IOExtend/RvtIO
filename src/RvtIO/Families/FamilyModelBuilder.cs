using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Parsing;

namespace RvtIO.Families;

/// <summary>
/// Makes the model of the forms of a family and the relations that place them from its records. Anything not read or not
/// understood refuses the whole family, and equal coordinates alone never join two records.
/// </summary>
internal static class FamilyModelBuilder
{
    private const double Tolerance = 1e-6; // feet

    public static (FamilyModel? Model, RvtFamilyRefusal? Refusal) Build(FamilyRecords records)
    {
        try { return (new Builder(records).Build(), null); }
        catch (Refused refused) { return (null, refused.Refusal); }
    }

    private sealed class Refused(string code, string detail) : Exception
    {
        public RvtFamilyRefusal Refusal { get; } = new(code, detail);
    }

    private static Refused Unsupported(string detail) => new("unsupported-construct", detail);

    private static Refused Unrecognized(string detail) => new("unrecognized-reference", detail);

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The axis a direction runs along, or null for a slanted or empty one.</summary>
    private static int? AxisOf(double[] direction)
    {
        double length = Math.Sqrt(direction.Sum(component => component * component));
        if (!(length > Tolerance)) return null;
        for (int axis = 0; axis < 3; axis++)
            if (Math.Abs(Math.Abs(direction[axis]) / length - 1) <= Tolerance) return axis;
        return null;
    }

    /// <summary>The axis a straight line runs along, or null for a curve or a slanted line.</summary>
    private static int? Direction(FamilySketchLine line) =>
        line.IsStraight ? AxisOf([.. Enumerable.Range(0, 3).Select(axis => line.End[axis] - line.Start[axis])]) : null;

    private sealed class Builder(FamilyRecords records)
    {
        // A coordinate; the coordinates the records join share the root of one tree.
        private sealed class Node
        {
            public int Parent;
            public double Stored;
            public bool Anchored;
            public List<int> Elements = [];
        }

        private sealed record Equation(List<(int Node, int Coefficient)> Terms, long? Parameter, int Sign, double Constant,
            int Source, bool IsWeak, bool IsOffset = false);

        private readonly Dictionary<int, FamilySketchLine> _lines = records.Lines.ToDictionary(line => line.Id);
        private readonly Dictionary<int, FamilyPlaneRecord> _planes = records.Planes.ToDictionary(plane => plane.ElementId);
        private readonly Dictionary<int, FamilyExtrusionRecord> _extrusions =
            records.Extrusions.ToDictionary(extrusion => extrusion.Id);
        private readonly List<Node> _nodes = [];
        private readonly Dictionary<object, int> _keys = [];
        private readonly List<Equation> _equations = [];
        private readonly HashSet<int> _heldCaps = [];

        public FamilyModel Build()
        {
            if (records.UnsupportedContent.Count > 0)
                throw Unsupported(string.Join(", ", records.UnsupportedContent.Distinct()));
            var axes = _extrusions.Values.ToDictionary(extrusion => extrusion.Id, CheckProfile);

            var dimensions = records.Dimensions.Select(dimension => (Record: dimension, Nodes: Measured(dimension))).ToList();
            Join();
            var referencedLines = records.Dimensions.SelectMany(d => d.References).Select(r => r.ElementId)
                .Where(_lines.ContainsKey).ToHashSet();
            var modelLines = _extrusions.Values
                .SelectMany(e => e.Loops.SelectMany(loop => loop).Select(key => e.ProfileCurves[key].LineId))
                .Concat(referencedLines).ToHashSet();
            CheckConstraints(modelLines);
            CheckAssociations(modelLines);
            CheckReferrers(modelLines);
            CheckFormulas();

            PlaceHostFaces(dimensions);
            foreach (var (record, nodes) in dimensions) Relate(record, nodes);
            var caps = _extrusions.Values.ToDictionary(e => e.Id, e => PlaceCaps(e, axes[e.Id]));
            var vertices = _extrusions.Values.ToDictionary(e => e.Id, e => Vertices(e, axes[e.Id]));
            Anchor(vertices.Values.SelectMany(loops => loops.SelectMany(loop => loop.SelectMany(v => v)))
                .Where(node => node >= 0).Concat(caps.Values.SelectMany(pair => new[] { pair.Low, pair.High })));
            return Assemble(axes, caps, vertices);
        }

        /// <summary>The axis of an extrusion whose profile is straight lines along the two other axes.</summary>
        private int CheckProfile(FamilyExtrusionRecord extrusion)
        {
            if (AxisOf(extrusion.PlaneNormal) is not int axis) throw Unsupported($"sketch plane of {extrusion.Id}");
            foreach (var loop in extrusion.Loops)
            {
                if (loop.Count < 3) throw Unsupported($"profile of {extrusion.Id}");
                foreach (int key in loop)
                {
                    if (!extrusion.ProfileCurves.TryGetValue(key, out var curve)
                        || !_lines.TryGetValue(curve.LineId, out var line) || line.SketchId != extrusion.SketchId)
                        throw Unrecognized($"profile curve {key} of {extrusion.Id}");
                    if (Direction(line) is not int along || along == axis) throw Unsupported($"curve {line.Id}");
                }
            }
            if (extrusion.Loops.Count == 0) throw Unsupported($"profile of {extrusion.Id}");
            return axis;
        }

        private int[] Measured(FamilyDimensionRecord dimension)
        {
            string id = Text(dimension.Id);
            int segments = dimension.SegmentFlags.Count;
            if (!FamilyRules.IsKnownDimensionFlags(dimension.IsAlignment, dimension.Flags))
                throw Unrecognized($"flags {dimension.Flags} of dimension {id}");
            bool equality = !dimension.IsAlignment && (dimension.Flags & FamilyRules.EqualityDimensionFlag) != 0;
            bool known = dimension.References.Count == segments + 1 && dimension.ParameterIds.Count == segments
                && dimension.SegmentValues.Count == segments
                && Enumerable.Range(0, segments).All(i =>
                {
                    long flags = dimension.SegmentFlags[i];
                    bool labelled = dimension.ParameterIds[i] != -1;
                    return dimension.IsAlignment ? !labelled && flags == FamilyRules.LockedSegmentFlag
                        : equality ? !labelled && flags == FamilyRules.EqualSegmentFlag
                        : flags is FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag;
                });
            if (!known) throw Unrecognized($"segments of dimension {id}");
            if (AxisOf(dimension.Axis) is not int axis) throw Unsupported($"slanted dimension {id}");
            return [.. dimension.References.Select(reference => Resolve(reference, axis, dimension.Id))];
        }

        /// <summary>The coordinate along <paramref name="axis"/> of what a reference names.</summary>
        private int Resolve(FamilyReference reference, int axis, int source)
        {
            int id = reference.ElementId;
            if (_planes.TryGetValue(id, out var plane))
            {
                // A host has a face for every tag; where it is comes from what is aligned to it.
                if (plane.Origin.Length == 0)
                    return Keyed(("host", reference.ElementId, reference.GeometryTag, reference.SubTag, axis),
                        double.NaN, id);
                if (AxisOf(plane.Normal) != axis) throw Unsupported($"plane {id} measured by {source}");
                int datum = Keyed(("datum", id), plane.Origin[axis], id);
                _nodes[datum].Anchored |= plane.ClassName == "Level" || plane.Pinned;
                return datum;
            }
            if (_lines.TryGetValue(id, out var line) && reference.GeometryTag == 0)
            {
                if (reference.SubTag == -1)
                    return Direction(line) is int along && along != axis ? Slot(line, -1, axis)
                        : throw Unsupported($"line {id} measured by {source}");
                if (reference.SubTag is 0 or 1)
                    return Direction(line) != null ? Slot(line, reference.SubTag, axis)
                        : throw Unsupported($"curve {id} measured by {source}");
            }
            if (_extrusions.TryGetValue(id, out var extrusion)) return OnExtrusion(extrusion, reference, axis, source);
            throw Unrecognized($"reference of {source} to element {id}");
        }

        private int OnExtrusion(FamilyExtrusionRecord extrusion, FamilyReference reference, int axis, int source)
        {
            int ext = AxisOf(extrusion.PlaneNormal)!.Value;
            var unknown = Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {extrusion.Id}");
            FamilySketchLine Line(int key) => extrusion.ProfileCurves.TryGetValue(key, out var curve)
                && _lines.TryGetValue(curve.LineId, out var line) ? line : throw unknown;
            bool Across(int key) => Direction(Line(key)) is int along && along != axis;

            if (extrusion.FaceHistory.TryGetValue(reference.GeometryTag, out var face))
            {
                if (reference.SubTag != -1) throw unknown;
                return face switch
                {
                    [1] when axis == ext => Cap(extrusion, false),
                    [2] when axis == ext => Cap(extrusion, true),
                    [3, var key] when axis != ext && Across(key) => Slot(Line(key), -1, axis),
                    _ => throw unknown,
                };
            }
            if (!extrusion.EdgeHistory.TryGetValue(reference.GeometryTag, out var edge)) throw unknown;
            switch (edge)
            {
                // The edge of a profile curve on the end cap (0) or the start cap (1).
                case [1, var key, var cap and (0 or 1)]:
                    if (axis == ext) return Cap(extrusion, cap == 0);
                    var line = Line(key);
                    if (Across(key)) return Slot(line, -1, axis);
                    if (reference.SubTag is not (0 or 1)) throw unknown;
                    // An edge of the start cap runs against its profile curve.
                    int profileEnd = cap == 0 ? reference.SubTag : 1 - reference.SubTag;
                    return Slot(line, extrusion.ProfileCurves[key].Reversed ? 1 - profileEnd : profileEnd, axis);
                // The edge along the extrusion where the sides of two curves meet.
                case [2, var first, var second] when axis != ext:
                    return (Across(first), Across(second)) switch
                    {
                        (true, false) => Slot(Line(first), -1, axis),
                        (false, true) => Slot(Line(second), -1, axis),
                        _ => throw unknown,
                    };
                default:
                    throw unknown;
            }
        }

        private int Cap(FamilyExtrusionRecord extrusion, bool end)
        {
            int axis = AxisOf(extrusion.PlaneNormal)!.Value;
            double stored = extrusion.PlaneOrigin[axis]
                + Math.Sign(extrusion.PlaneNormal[axis]) * (end ? extrusion.End : extrusion.Start);
            return Keyed(("cap", extrusion.Id, end), stored, extrusion.Id);
        }

        /// <summary>The coordinate of an end of a curve, or of a whole line (<paramref name="end"/> -1). Along an axis
        /// across a straight line both its ends and the line itself are one coordinate.</summary>
        private int Slot(FamilySketchLine line, int end, int axis)
        {
            if (Direction(line) is int along && along != axis) end = -1;
            return Keyed(("slot", line.Id, end, axis), end == 1 ? line.End[axis] : line.Start[axis], line.Id);
        }

        private int Keyed(object key, double stored, int element)
        {
            if (!_keys.TryGetValue(key, out int node))
            {
                node = Add(stored);
                _nodes[node].Elements.Add(element);
                _keys.Add(key, node);
            }
            return Root(node);
        }

        private int Add(double stored, bool anchored = false)
        {
            _nodes.Add(new Node { Parent = _nodes.Count, Stored = stored, Anchored = anchored });
            return _nodes.Count - 1;
        }

        private int Root(int node)
        {
            while (_nodes[node].Parent != node) node = _nodes[node].Parent = _nodes[_nodes[node].Parent].Parent;
            return node;
        }

        private void Merge(int first, int second, int source)
        {
            (first, second) = (Root(first), Root(second));
            if (first == second) return;
            if (!(Math.Abs(_nodes[first].Stored - _nodes[second].Stored) <= Tolerance))
                throw new Refused("inconsistent", Text(source));
            _nodes[second].Parent = first;
            _nodes[first].Anchored |= _nodes[second].Anchored;
            _nodes[first].Elements.AddRange(_nodes[second].Elements);
        }

        // Joins of curves that are not straight lines along an axis add nothing: what such a curve would hold stays free.
        private void Join()
        {
            foreach (var joint in records.Joints)
            {
                if (!_lines.TryGetValue(joint.LineId, out var line) || !_lines.TryGetValue(joint.OtherLineId, out var other)
                    || Direction(line) == null || Direction(other) is not int along) continue;
                if (joint.End is not (0 or 1) || joint.OtherEnd is not (-1 or 0 or 1))
                    throw Unrecognized($"join of curve {line.Id}");
                for (int axis = 0; axis < 3; axis++)
                    if (joint.OtherEnd >= 0 || axis != along)
                        Merge(Slot(line, joint.End, axis), Slot(other, joint.OtherEnd, axis), line.Id);
            }
        }

        private void CheckConstraints(HashSet<int> modelLines)
        {
            var profiles = _extrusions.Values.Select(e => e.SketchId).ToHashSet();
            var sketches = profiles.Concat(modelLines.Select(id => _lines[id].SketchId)).ToHashSet();
            foreach (var group in records.Constraints.Where(c => sketches.Contains(c.SketchId))
                .GroupBy(c => (c.SketchId, c.ClassName)))
            {
                var (sketch, name) = group.Key;
                // Why each may stay: point-point is the join of two curves (read in Join), horizontal/vertical is the axis a
                // line keeps (Direction), perpendicular lines is the corner of two axis lines; an arc end angle concerns an
                // arc, never a straight line read here (an arc in a profile is refused in CheckProfile).
                bool known = name is "VarSketchPPConstrObj" or "VarSketchHorVerConstrObj" or "VarSketchArcEndAngleConstrObj"
                    or "VarSketchLSegPerpToLSegConstrObj"
                    // The point and the line of this one are read from the joins of the curves.
                    || name == "VarSketchPtOnLSegConstrObj" && !profiles.Contains(sketch) && group.Count() <= records.Joints
                        .Count(j => j.OtherEnd == -1 && _lines.TryGetValue(j.LineId, out var l) && l.SketchId == sketch);
                if (!known) throw Unrecognized($"{name} of sketch {sketch}");
            }
        }

        private void CheckAssociations(HashSet<int> modelLines)
        {
            foreach (var association in records.Associations)
            {
                bool onExtrusion = _extrusions.ContainsKey(association.ElementId);
                if (!onExtrusion && !modelLines.Contains(association.ElementId)
                    && !_planes.ContainsKey(association.ElementId)) continue;
                if (!onExtrusion || (BuiltInParameter)association.ElementPropertyId is not (BuiltInParameter.MATERIAL_ID_PARAM
                    or BuiltInParameter.IS_VISIBLE_PARAM or BuiltInParameter.EXTRUSION_START_PARAM
                    or BuiltInParameter.EXTRUSION_END_PARAM))
                    throw Unrecognized($"association {association.ElementPropertyId} of element {association.ElementId}");
            }
        }

        // Every record that refers to what takes part is either a relation read here or one that moves nothing.
        private void CheckReferrers(HashSet<int> modelLines)
        {
            var model = _extrusions.Keys.Concat(_extrusions.Values.Select(e => e.SketchId)).Concat(modelLines)
                .Concat(modelLines.Select(id => _lines[id].SketchId))
                .Concat(records.Dimensions.SelectMany(d => d.References).Select(r => r.ElementId))
                .Concat(_extrusions.Values.Where(e => e.PlaneHost != null).Select(e => e.PlaneHost!.Value.ElementId))
                .Where(id => id > 0).ToHashSet();
            foreach (var referrer in records.Referrers)
            {
                if (!model.Contains(referrer.TargetId) || referrer.RecordId == referrer.TargetId
                    || referrer.Field == "Element.m_assocLevelId") continue;
                // Why each class may stay: dimensions and alignments are the relations read in Dimensions; a sketch, an
                // extrusion and a sketch plane are the forms themselves; a curve is checked below; views and their companions
                // (extents, sun settings) only look at the form; a host, its openings and the connectors, warnings and
                // imports on it have their own level or cut the host, and move none of the family's forms.
                bool known = referrer.ClassName switch
                {
                    "LinearDimString" or "Alignment" or "VarSketch" or "ExtrusionElem" or "SketchPlane" => true,
                    "CurveElem" => !modelLines.Contains(referrer.RecordId) || referrer.Field is
                        "CurveElemDriver.EndInfo.m_elemId" or "CurveElem.m_sketchPlaneId"
                        or "SketchMembership.GroupMembership.m_groupId"
                        // The side of a line records the ends that lie on it; each must be the join of that end.
                        || referrer.Field == "CDJoinInfo.EndInfo.m_elemId" && records.Joints.Any(j =>
                            j.LineId == referrer.TargetId && j.OtherLineId == referrer.RecordId && j.OtherEnd == -1),
                    "ExtentElem" or "DBViewPlan" or "DBViewSection" or "DBView3d" or "SunAndShadowSettings" or "Opening"
                        or "ComplexOpening" or "ConnectorElem" or "PostedWarningElem" or "ImportInstance" => true,
                    var name => TfClassNames.IsSubclassOf(name, "HostObj"),
                };
                if (!known) throw Unrecognized($"{referrer.ClassName} {referrer.RecordId}");
            }
        }

        private void CheckFormulas()
        {
            var driving = records.Dimensions.SelectMany(d => d.ParameterIds)
                .Concat(records.Associations.Where(a => _extrusions.ContainsKey(a.ElementId)
                    && a.ElementPropertyId != (long)BuiltInParameter.MATERIAL_ID_PARAM).Select(a => a.FamilyParameterId));
            var formulas = driving.Where(records.FormulaParameterIds.Contains).Distinct().Order().ToList();
            if (formulas.Count > 0) throw Unsupported("formula of parameter " + string.Join(", ", formulas));
        }

        private void PlaceHostFaces(List<(FamilyDimensionRecord Record, int[] Nodes)> dimensions)
        {
            for (bool placed = true; placed;)
            {
                placed = false;
                foreach (var (_, nodes) in dimensions.Where(d => d.Record.IsAlignment))
                {
                    var known = nodes.Select(Root).Where(node => !double.IsNaN(_nodes[node].Stored)).ToList();
                    if (known.Count == 0) continue;
                    foreach (int node in nodes.Select(Root).Where(node => double.IsNaN(_nodes[node].Stored)))
                    {
                        _nodes[node].Stored = _nodes[known[0]].Stored;
                        placed = true;
                    }
                }
            }
            foreach (var (record, nodes) in dimensions)
                if (nodes.Any(node => double.IsNaN(_nodes[Root(node)].Stored)))
                    throw Unrecognized($"host face measured by {record.Id}");
        }

        private void Relate(FamilyDimensionRecord dimension, int[] nodes)
        {
            double Stored(int i) => _nodes[Root(nodes[i])].Stored;
            // 1 or -1 for the way segment i runs along the axis, 0 for one without a length.
            int Way(int i) => Math.Abs(Stored(i + 1) - Stored(i)) <= Tolerance ? 0 : Math.Sign(Stored(i + 1) - Stored(i));
            void Hold(long? parameter, int sign, double constant, bool weak, params (int Node, int Coefficient)[] terms)
            {
                _equations.Add(new([.. terms], parameter, sign, constant, dimension.Id, weak));
                if (!weak) _heldCaps.UnionWith(terms.Select(term => Root(term.Node)));
            }

            int segments = dimension.SegmentFlags.Count;
            if (!dimension.IsAlignment && (dimension.Flags & FamilyRules.EqualityDimensionFlag) != 0)
            {
                for (int i = 0; i + 1 < segments; i++)
                {
                    var (first, second) = (Way(i), Way(i + 1));
                    if (first == 0 || second == 0) throw Unrecognized($"empty segment of dimension {dimension.Id}");
                    Hold(null, 1, 0, false, (nodes[i], -first), (nodes[i + 1], first + second), (nodes[i + 2], -second));
                }
                return;
            }
            for (int i = 0; i < segments; i++)
            {
                (int, int)[] length = [(nodes[i + 1], 1), (nodes[i], -1)];
                double value = dimension.IsAlignment ? 0
                    : (Stored(i + 1) < Stored(i) ? -1 : 1) * Math.Abs(dimension.SegmentValues[i]);
                if (dimension.ParameterIds[i] is var parameter && parameter != -1)
                {
                    if (Way(i) == 0) throw Unrecognized($"empty segment of dimension {dimension.Id}");
                    Hold(parameter, Way(i), 0, false, length);
                }
                else if (dimension.SegmentFlags[i] == FamilyRules.LockedSegmentFlag) Hold(null, 1, value, false, length);
                else if (!dimension.DrivenSegments.Contains(i)) Hold(null, 1, value, true, length);
            }
        }

        /// <summary>The coordinates of the two ends of an extrusion, the lower one first, and the relations that place them
        /// from the sketch plane. An end that a strong relation holds keeps no offset of its own.</summary>
        private (int Low, int High, bool Swapped) PlaceCaps(FamilyExtrusionRecord extrusion, int axis)
        {
            int way = Math.Sign(extrusion.PlaneNormal[axis]);
            int plane;
            if (extrusion.PlaneHost is { } host)
            {
                int followed = Resolve(host, axis, extrusion.Id);
                if (double.IsNaN(_nodes[followed].Stored)) _nodes[followed].Stored = extrusion.PlaneOrigin[axis];
                plane = Add(extrusion.PlaneOrigin[axis]);
                _equations.Add(new([(plane, 1), (followed, -1)], null, 1,
                    extrusion.PlaneOrigin[axis] - _nodes[followed].Stored, extrusion.Id, false));
            }
            else plane = Add(extrusion.PlaneOrigin[axis], anchored: true);

            int start = Cap(extrusion, false), end = Cap(extrusion, true);
            foreach (var (cap, offset, property) in new[]
            {
                (start, extrusion.Start, BuiltInParameter.EXTRUSION_START_PARAM),
                (end, extrusion.End, BuiltInParameter.EXTRUSION_END_PARAM),
            })
            {
                long? bound = records.Associations.Where(a => a.ElementId == extrusion.Id
                    && a.ElementPropertyId == (long)property).Select(a => (long?)a.FamilyParameterId).FirstOrDefault();
                if (bound != null || !_heldCaps.Contains(cap))
                    _equations.Add(new([(cap, 1), (plane, -1)], bound, bound != null ? way : 1,
                        bound != null ? 0 : way * offset, extrusion.Id, false, IsOffset: true));
            }
            return _nodes[start].Stored <= _nodes[end].Stored ? (start, end, false) : (end, start, true);
        }

        /// <summary>[loop][i] is the corner between curves i - 1 and i of the loop; its coordinate along the extrusion is
        /// -1. A corner without a join is free.</summary>
        private int[][][] Vertices(FamilyExtrusionRecord extrusion, int axis) =>
            [.. extrusion.Loops.Select(loop => Enumerable.Range(0, loop.Count).Select(i =>
            {
                var before = _lines[extrusion.ProfileCurves[loop[(i + loop.Count - 1) % loop.Count]].LineId];
                var curve = extrusion.ProfileCurves[loop[i]];
                var line = _lines[curve.LineId];
                var join = records.Joints.Where(j => j.OtherEnd >= 0).Select(j =>
                        j.LineId == before.Id && j.OtherLineId == line.Id ? (int?)j.End
                        : j.LineId == line.Id && j.OtherLineId == before.Id ? j.OtherEnd : null)
                    .FirstOrDefault(end => end != null);
                var corner = curve.Reversed ? line.End : line.Start;
                return Enumerable.Range(0, 3).Select(c => c == axis ? -1
                    : join is int end ? Slot(before, end, c) : Add(corner[c])).ToArray();
            }).ToArray())];

        // A group of related coordinates without a level or a pinned plane is held by its oldest element, when that is a
        // centre or origin plane or a host.
        private void Anchor(IEnumerable<int> shown)
        {
            var parent = new Dictionary<int, int>();
            int Find(int node)
            {
                if (!parent.TryGetValue(node, out int up)) parent[node] = up = node;
                return up == node ? node : parent[node] = Find(up);
            }
            foreach (var equation in _equations)
            {
                int first = Find(Root(equation.Terms[0].Node));
                foreach (var (node, _) in equation.Terms) parent[Find(Root(node))] = Find(first);
            }
            var used = shown.Select(node => Find(Root(node))).ToHashSet();
            foreach (var group in parent.Keys.ToList().GroupBy(Find).Where(g => used.Contains(g.Key) && g.Count() > 1))
            {
                if (group.Any(node => _nodes[node].Anchored)) continue;
                var elements = group.SelectMany(node => _nodes[node].Elements).ToList();
                if (elements.Count == 0) continue;
                int oldest = elements.Min();
                bool holds = _planes.TryGetValue(oldest, out var plane) && (plane.Origin.Length == 0
                    || FamilyRules.IsCentreReferenceName(plane.ReferenceName) || plane.DefinesOrigin);
                if (!holds) throw new Refused("unverified-anchor", Text(oldest));
                foreach (int node in group.Where(node => _nodes[node].Elements.Contains(oldest)))
                    _nodes[node].Anchored = true;
            }
        }

        private FamilyModel Assemble(Dictionary<int, int> axes, Dictionary<int, (int Low, int High, bool Swapped)> caps,
            Dictionary<int, int[][][]> vertices)
        {
            var variables = new List<FamilyVariable>();
            var index = new Dictionary<int, int>();
            int Variable(int node)
            {
                int root = Root(node);
                if (!index.TryGetValue(root, out int variable))
                {
                    index.Add(root, variable = variables.Count);
                    variables.Add(new(_nodes[root].Stored, _nodes[root].Anchored));
                }
                return variable;
            }
            var equations = _equations.Select(e => new FamilyEquation(
                [.. e.Terms.Select(term => new FamilyTerm(Variable(term.Node), term.Coefficient))],
                e.Parameter, e.Sign, e.Constant, e.Source, e.IsWeak, e.IsOffset)).ToList();

            var extrusions = records.Extrusions.Select(extrusion =>
            {
                var (low, high, swapped) = caps[extrusion.Id];
                int lower = Variable(low);
                var loops = vertices[extrusion.Id].Select(loop => (IReadOnlyList<FamilyVertex>)loop.Select(corner =>
                {
                    int Component(int axis) => corner[axis] < 0 ? lower : Variable(corner[axis]);
                    return new FamilyVertex(Component(0), Component(1), Component(2));
                }).ToList()).ToList();
                long? Bound(BuiltInParameter property) => records.Associations
                    .Where(a => a.ElementId == extrusion.Id && a.ElementPropertyId == (long)property)
                    .Select(a => (long?)a.FamilyParameterId).FirstOrDefault();
                return new FamilyExtrusion(extrusion.Id, loops, axes[extrusion.Id], lower, Variable(high),
                    Materials(extrusion, swapped), Bound(BuiltInParameter.MATERIAL_ID_PARAM),
                    Bound(BuiltInParameter.IS_VISIBLE_PARAM));
            }).ToList();
            return new(variables, equations, extrusions);
        }

        /// <summary>The stored materials by the faces of the model, whose start cap is the lower one.</summary>
        private static Dictionary<FamilyFaceKey, int> Materials(FamilyExtrusionRecord extrusion, bool swapped)
        {
            var materials = new Dictionary<FamilyFaceKey, int>();
            foreach (var (tag, material) in extrusion.FaceMaterials)
            {
                if (!extrusion.FaceHistory.TryGetValue(tag, out var face))
                    throw Unrecognized($"face tag {tag} of element {extrusion.Id}");
                for (int loop = 0; loop < extrusion.Loops.Count; loop++)
                {
                    FamilyFaceKey? key = face switch
                    {
                        [1] or [2] => new((face[0] == 1) != swapped ? FamilyFaceKind.StartCap : FamilyFaceKind.EndCap, loop),
                        [3, var curve] when extrusion.Loops[loop].ToList().IndexOf(curve) is >= 0 and var segment =>
                            new(FamilyFaceKind.Side, loop, segment),
                        _ => null,
                    };
                    // Two faces at one end with different materials cannot be told apart by their loops.
                    if (key is { } found && !materials.TryAdd(found, material) && materials[found] != material)
                        throw Unsupported($"materials of element {extrusion.Id}");
                }
            }
            return materials;
        }
    }
}
