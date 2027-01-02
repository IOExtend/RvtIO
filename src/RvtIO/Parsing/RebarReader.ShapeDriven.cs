using System.Runtime.InteropServices;
using System.Globalization;
using RvtIO.BuiltIns;

namespace RvtIO.Parsing;

/// <summary>Shape driven bars that the file stores no curves for (Revit 2020 and 2022): what the RebarInstance, the RebarShape, the hook
/// types and the bar type hold is read here and the curves are rebuilt by <see cref="RebarShapeSolver"/>.</summary>
internal static partial class RebarReader
{
    /// <summary>The key of the Trf that follow the last counted array of a RebarInstance (m_shapeInstTrf: the frame of the shape).</summary>
    private const string Trailing = "trailing";

    /// <summary>The inclusion flags of the bar positions (RebarInstBase.m_includedBars), empty when the walk captured none.</summary>
    private static List<long> IncludedFlags(List<WideBlockWalker.Capture> captures)
    {
        // a span loop: LINQ over the capture struct runs in the interpreter of the browser build
        const string prefix = WideBlockWalker.AllItemsKeyPrefix + "RebarInstBase.m_includedBars@";
        var flags = new List<long>();
        foreach (ref readonly var c in CollectionsMarshal.AsSpan(captures)) if (c.Key.StartsWith(prefix, StringComparison.Ordinal)) flags.Add(c.Integer);
        return flags;
    }

    /// <summary>Whether every index lies in [0, count).</summary>
    private static bool AllBelow(List<int> indexes, int count)
    {
        foreach (int i in CollectionsMarshal.AsSpan(indexes)) if (i < 0 || i >= count) return false;
        return true;
    }

    /// <summary>The real value captured under the key, null when the walk captured none.</summary>
    private static double? RealOf(List<WideBlockWalker.Capture>? captures, string key)
    {
        // a span loop has no try/finally, which keeps the browser build from compiling this method without inlining
        foreach (ref readonly var c in CollectionsMarshal.AsSpan(captures)) if (c.Key == key && c.Kind == WideBlockWalker.CaptureKind.Real) return c.Real;
        return null;
    }

    /// <summary>The integer captured under the key, null when the walk captured none (unlike <c>Integer</c>, which yields 0).</summary>
    private static long? IntegerOf(List<WideBlockWalker.Capture>? captures, string key)
    {
        foreach (ref readonly var c in CollectionsMarshal.AsSpan(captures)) if (c.Key == key && c.Kind == WideBlockWalker.CaptureKind.Integer) return c.Integer;
        return null;
    }

    /// <summary>Bend diameters of a bar type and its hook length settings (hook, offset, tangent length; -1 for none) by hook type id.</summary>
    internal sealed record BarKind(double StandardBend, double StandardHookBend, double StirrupTieBend,
        IReadOnlyDictionary<int, (double Hook, double Offset, double Tangent)> HookLengths);

    internal sealed record HookKind(double Angle, double Multiplier, int Style);

    /// <summary>The shape of a shape driven bar: per edge its direction in the plane and the id of the parameter that holds its dimension,
    /// per vertex its turn, the style (0 standard, 1 stirrup / tie) and the orientation of the two hooks (1 left, 3 right).
    /// The middle edge of a joggle of three edges may be given by its length and two projections (the id of the parameter that holds the length
    /// of its projection and the direction projected on): it has no fixed direction (a zero vector in <c>Directions</c>) and <c>Projections</c> are its two.</summary>
    internal sealed record ShapeDefinition(IReadOnlyList<double[]> Directions, IReadOnlyList<long> ParameterIds, IReadOnlyList<int> Turns,
        int Style, IReadOnlyList<long> HookOrientation, IReadOnlyList<(long ParameterId, double[] Direction)>? Projections = null);

    /// <summary>A shape driven bar with no cached curves: what its RebarInstance holds to rebuild them. <c>Stepped</c> is true when the file stores
    /// no bar positions and they are the steps of the layout: <see cref="RebarBars.ModelPaths"/> (one move) is where each bar stands.</summary>
    internal sealed record PendingBar(int BarTypeId, int ShapeId, int HookId0, int HookId1, long HookOrientation0, long HookOrientation1, double BarLength,
        IReadOnlyDictionary<long, int> ParameterIndex, IReadOnlyList<double> Doubles, IReadOnlyList<double[]> Positions, IReadOnlyList<long> Included,
        double[] Frame, bool InAssembly, bool Held = false, bool Stepped = false,
        IReadOnlyList<(IReadOnlyDictionary<long, int> Index, IReadOnlyList<double> Doubles)>? PerBar = null)
    {
        internal RebarSetValues? Values { get; init; }
        /// <summary>The bars of a varying set whose step placement would ignore their own transforms: they are kept for their values, not drawn.</summary>
        internal bool Unplaced { get; init; }
        /// <summary>The RebarInSystem a held instance names (HeldRebarInstance.m_rebarInSystemId); null when the record does not name one.</summary>
        internal long? HeldMember { get; init; }
    }

    /// <summary>True when the queued objects from <paramref name="first"/> on are the constraints of the edges of a shape and their values
    /// are those of constraints: unit directions in the plane, small reference types, positive parameter ids. A start position of the read
    /// that is off by a few bytes yields none of these.</summary>
    private static bool ConstraintsValid(WideBlockWalker walker, WideBlockWalker.Walk walk, int first)
    {
        var byQueue = ByQueue(walk);
        for (int q = first; q < walk.Queue.Count; q++)
        {
            var caps = byQueue.GetValueOrDefault(q);
            switch (walker.Class(walk.Queue[q])?.Name)
            {
                case "RebarShapeConstraintFixedEdgeDir":
                    if (RealOf(caps, "XYZ.m_xyz@0") is not double x || RealOf(caps, "XYZ.m_xyz@1") is not double y || RealOf(caps, "XYZ.m_xyz@2") is not double z
                        || z != 0 || Math.Abs(x * x + y * y - 1) > 1e-9) return false;
                    break;
                case "RebarShapeConstraintEdgeLength":
                    if (IntegerOf(caps, "RebarShapeConstraintEdgeLength.m_paramId") is not > 0 and < 1_000_000_000
                        || IntegerOf(caps, "RebarShapeConstraintEdgeLength.m_refType@0") is not >= 0 and < 16
                        || IntegerOf(caps, "RebarShapeConstraintEdgeLength.m_refType@1") is not >= 0 and < 16) return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private static BarKind? ReadBarKind(Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        var root = byQueue.GetValueOrDefault(-1);
        if (root == null || RealOf(root, "RebarBarType.m_standardBendDiam") is not double standard || RealOf(root, "RebarBarType.m_standardHookBendDiam") is not double hook
            || RealOf(root, "RebarBarType.m_stirrupTieBendDiam") is not double stirrup) return null;
        var lengths = new Dictionary<int, (double, double, double)>();
        int id = 0;
        double length = -1, offset = -1;
        foreach (var c in root)
        {
            if (c.Key == "std::pair< ElementId, HookLengthSettings >.first") id = (int)c.Integer;
            else if (c.Key == "HookLengthSettings.m_hookLength") length = c.Real;
            else if (c.Key == "HookLengthSettings.m_offsetLength") offset = c.Real;
            else if (c.Key == "HookLengthSettings.m_tangentLength") lengths[id] = (length, offset, c.Real);
        }
        return new BarKind(standard, hook, stirrup, lengths);
    }

    /// <summary>The definition by segments of a RebarShape (null for anything but straight edges with a fixed direction and a length
    /// parameter between plain bend vertices of a planar shape, the only kind supported).</summary>
    private static ShapeDefinition? ReadShapeDefinition(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        var root = byQueue.GetValueOrDefault(-1);
        int definition = walk.Queue.FindIndex(c => walker.Class(c)?.Name == "RebarShapeDefinitionBySegments");
        if (root == null || definition < 0 || !byQueue.TryGetValue(definition, out var caps)) return null;
        // the pointer is captured as a class tag: 0 for none
        if (root.Where(c => c.Key == "RebarShape.m_oMultiplanarDefinition").Select(c => (long?)c.Integer).FirstOrDefault() != 0) return null;
        if (IntegerOf(root, "RebarShape.m_stirrupTieAttachment") != 0 || IntegerOf(root, "RebarShape.m_higherEnd") != 0
            || (RealOf(root, "RebarShape.m_orientationAngle@0") ?? 0) != 0 || (RealOf(root, "RebarShape.m_orientationAngle@1") ?? 0) != 0) return null;
        if (IntegerOf(root, "RebarShape.m_style") is not long style || IntegerOf(root, "RebarShape.m_hookOri@0") is not long ori0 || IntegerOf(root, "RebarShape.m_hookOri@1") is not long ori1)
            return null;
        long edgeCount = IntegerOf(caps, "RebarShapeDefinitionBySegments.m_edges#") ?? -1, vertexCount = IntegerOf(caps, "RebarShapeDefinitionBySegments.m_vertices#") ?? -1;
        var children = Children(walk, definition).ToList();
        // an edge has two constraints (length and fixed direction); the middle edge of a joggle has three (length and two projections)
        var constraintCounts = caps.Where(c => c.Key == "RebarShapeEdge.m_constraints#" && c.Kind == WideBlockWalker.CaptureKind.Integer).Select(c => (int)c.Integer).ToList();
        if (edgeCount < 1 || vertexCount != edgeCount + 1 || constraintCounts.Count != edgeCount
            || constraintCounts.Where((n, i) => n != 2 && !(n == 3 && edgeCount == 3 && i == 1)).Any() || children.Count != constraintCounts.Sum()) return null;
        IEnumerable<long> Values(string key) => caps.Where(c => c.Key == key && c.Kind == WideBlockWalker.CaptureKind.Integer).Select(c => c.Integer);
        if (Values("RebarShapeEdge.m_type").Any(t => t != 0)
            || Values("RebarShapeEdge.m_arcHeightParamId").Any(v => v != -1) || Values("RebarShapeEdge.m_radiusParamId").Any(v => v != -1)
            || Values("RebarShapeVertex.m_constraints#").Any(n => n != 0) || Values("RebarShapeVertex.m_bendAngle").Any(a => a is not (1 or 3))) return null;
        var turns = Values("RebarShapeVertex.m_turn").Select(t => (int)t).ToList();
        if (turns.Count != vertexCount || turns.Any(t => t is < -1 or > 1)) return null;
        var directions = new List<double[]>();
        var parameters = new List<long>();
        var projections = new List<(long, double[])>();
        int offset = 0;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            long? parameter = null;
            double[]? direction = null;
            var edgeProjections = new List<(long, double[])>();
            foreach (int child in children.Skip(offset).Take(constraintCounts[edge]))
            {
                if (!byQueue.TryGetValue(child, out var childCaps)) return null;
                switch (walker.Class(walk.Queue[child])?.Name)
                {
                    case "RebarShapeConstraintEdgeLength":
                        // both reference types 1: the dimension runs between outer surfaces
                        if (IntegerOf(childCaps, "RebarShapeConstraintEdgeLength.m_refType@0") != 1 || IntegerOf(childCaps, "RebarShapeConstraintEdgeLength.m_refType@1") != 1) return null;
                        parameter = IntegerOf(childCaps, "RebarShapeConstraintEdgeLength.m_paramId");
                        break;
                    case "RebarShapeConstraintFixedEdgeDir":
                        if (RealOf(childCaps, "XYZ.m_xyz@0") is double x && RealOf(childCaps, "XYZ.m_xyz@1") is double y && RealOf(childCaps, "XYZ.m_xyz@2") is double z)
                            direction = [x, y, z];
                        break;
                    case "RebarShapeConstraintProjEdgeLength":
                        // the length of the projection of the edge on a direction, between outer surfaces too
                        if (IntegerOf(childCaps, "RebarShapeConstraintProjEdgeLength.m_refType@0") != 1 || IntegerOf(childCaps, "RebarShapeConstraintProjEdgeLength.m_refType@1") != 1
                            || IntegerOf(childCaps, "RebarShapeConstraintProjEdgeLength.m_paramId") is not long projected
                            || RealOf(childCaps, "XYZ.m_xyz@0") is not double px || RealOf(childCaps, "XYZ.m_xyz@1") is not double py || RealOf(childCaps, "XYZ.m_xyz@2") is not double pz
                            || !double.IsFinite(px) || !double.IsFinite(py) || pz != 0 || Math.Abs(px * px + py * py - 1) > 1e-9) return null;
                        edgeProjections.Add((projected, [px, py, pz]));
                        break;
                }
            }
            offset += constraintCounts[edge];
            if (constraintCounts[edge] == 3)
            {
                if (parameter == null || direction != null || edgeProjections.Count != 2) return null;
                projections = edgeProjections;
                direction = [0, 0, 0];
            }
            if (parameter == null || direction == null) return null;
            parameters.Add(parameter.Value);
            directions.Add(direction);
        }
        return new ShapeDefinition(directions, parameters, turns, (int)style, [ori0, ori1], projections.Count == 0 ? null : projections);
    }

    /// <summary>The RebarInstance of a Rebar that has no cache: its shape, hooks, parameter values and bar positions.</summary>
    private static PendingBar? ReadPending(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        int instance = walk.Queue.FindIndex(c => walker.Class(c)?.Name == "RebarInstance");
        return instance < 0 || !byQueue.TryGetValue(instance, out var caps) ? null : ReadPending(caps, InAssembly(walker, walk, byQueue));
    }

    /// <summary>The bars of a RebarSystem of Revit 2020 and 2021, whose layers hold no curves: the RebarSystemGStep keeps one held instance per
    /// RebarInSystem, a HeldRebarInstanceKey (m_index, m_layer) followed by the RebarInstBase of its bars. The result is by (layer, index).</summary>
    /// <param name="captures">The captures of the walk of the system.</param>
    /// <param name="stepsWhenEmpty">Revit 2022 and later: a held instance stores an empty array of positions, and its bars are
    /// the steps of its layout.</param>
    internal static Dictionary<(int Layer, int Index), PendingBar> ReadHeld(IEnumerable<WideBlockWalker.Capture> captures, bool stepsWhenEmpty = false)
    {
        var groups = new List<(int Layer, int Index, int Queue, List<WideBlockWalker.Capture> Caps, long? Member)>();
        long? index = null;
        bool closed = false;
        foreach (var c in captures)
        {
            if (c.Key == "HeldRebarInstanceKey.m_index") index = c.Integer;
            else if (c.Key == "HeldRebarInstanceKey.m_layer" && index is long i) { groups.Add(((int)c.Integer, (int)i, c.QueueIndex, [], null)); index = null; closed = false; }
            // the id of its RebarInSystem names the member the instance holds; for Revit 2022 and later it also ends the instance
            else if (c.Key == "HeldRebarInstance.m_rebarInSystemId" && groups.Count > 0 && !closed)
            {
                groups[^1] = groups[^1] with { Member = c.Integer };
                if (stepsWhenEmpty) closed = true;
            }
            else if (!closed && groups.Count > 0 && c.QueueIndex == groups[^1].Queue) groups[^1].Caps.Add(c);
        }
        var result = new Dictionary<(int, int), PendingBar>();
        foreach (var (layer, held, _, caps, member) in groups)
            // the instances of Revit 2020 and 2021 go to the exports, which are not given bars of varying length
            if (ReadPending(caps, false, stepsWhenEmpty: stepsWhenEmpty) is { } bar && (stepsWhenEmpty || bar.PerBar == null))
                result.TryAdd((layer, held), bar with { Held = true, HeldMember = member });
        return result;
    }

    /// <summary>True when a held instance belongs to the member: it names no other RebarInSystem.</summary>
    internal static bool HeldBy(PendingBar held, uint member) => held.HeldMember is not { } named || named == member;

    /// <param name="containerItem">The item of a RebarContainer: one bar at the position of the shape frame (the position arrays hold nothing).</param>
    private static PendingBar? ReadPending(List<WideBlockWalker.Capture> caps, bool inAssembly, bool containerItem = false, bool stepsWhenEmpty = false)
    {
        if (IntegerOf(caps, "RebarInstBase.m_shapeId") is not long shape || IntegerOf(caps, "RebarInstBase.m_barTypeId") is not long barType
            || IntegerOf(caps, "RebarInstBase.m_hookTypeId0") is not long hook0 || IntegerOf(caps, "RebarInstBase.m_hookTypeId1") is not long hook1
            || IntegerOf(caps, "RebarInstBase.m_hookOrient0") is not long orient0 || IntegerOf(caps, "RebarInstBase.m_hookOrient1") is not long orient1
            || RealOf(caps, "RebarInstBase.m_barLength") is not double barLength || IntegerOf(caps, "RebarInstBase.m_numberOfBarPositions") is not long count) return null;
        // no end treatment, coupler or orientation angle: the plain shape only
        // (Revit 2020 has no end treatment and no orientation angle fields)
        if ((IntegerOf(caps, "RebarInstBase.m_endTreatmentTypeId0") ?? -1) != -1 || (IntegerOf(caps, "RebarInstBase.m_endTreatmentTypeId1") ?? -1) != -1
            || IntegerOf(caps, "RebarInstBase.m_couplerId@0") != -1 || IntegerOf(caps, "RebarInstBase.m_couplerId@1") != -1
            || (RealOf(caps, "RebarInstBase.m_orientationAngleAtStart") ?? 0) != 0 || (RealOf(caps, "RebarInstBase.m_orientationAngleAtEnd") ?? 0) != 0) return null;
        // a count from the file sizes the lists below
        if (count is < 1 or > MaxBarPositions) return null;
        // A set of varying bars stores the parameters and a Trf of each bar behind its own values; the bar positions include that Trf.
        int varying = caps.FindIndex(c => c.Key == "RebarVarDistribData.m_arrVarianceData#" && c.Integer > 0);
        var own = varying < 0 ? caps : caps.GetRange(0, varying);
        if (ParameterValues(own) is not var (index, doubles)) return null;
        var trfs = Transforms(own);
        List<(IReadOnlyDictionary<long, int>, IReadOnlyList<double>)>? perBar = null;
        List<double[]>? barTrfs = null;
        List<double>? barLengths = null;
        bool unplaced = false;
        List<double[]>? frame;
        if (varying < 0)
        {
            if (!trfs.TryGetValue(Trailing, out frame) || frame.Count != 1) return null;
        }
        else
        {
            if (containerItem || caps[varying].Integer != count) return null;
            var tail = caps.GetRange(varying + 1, caps.Count - varying - 1);
            // two vectors a bar: the other parameters (none) and the parameters of the shape; then one Trf a bar and the frame
            var starts = Enumerable.Range(0, tail.Count).Where(i => tail[i].Key == "ParamVectorIdMap.m_map#").ToList();
            var all = Transforms(tail)[Trailing];
            if (starts.Count != 2 * count || all.Count != count + 1) return null;
            perBar = [];
            barLengths = [];
            for (int i = 0; i < count; i++)
            {
                // the other parameters are built-in ones (negative ids), none of them a dimension of the shape
                for (int k = starts[2 * i]; k < starts[2 * i + 1]; k++)
                    if (tail[k].Key == "std::pair< ElementId, ParamVectorIterator >.first" && tail[k].Integer >= 0) return null;
                if (ParameterValues(tail.GetRange(starts[2 * i], starts[2 * i + 1] - starts[2 * i])) is var (otherIndex, otherDoubles)
                    && otherIndex.TryGetValue((long)BuiltInParameter.REBAR_ELEM_LENGTH, out int stored))
                    barLengths.Add(otherDoubles[stored]);
                int from = starts[2 * i + 1], to = 2 * i + 2 < starts.Count ? starts[2 * i + 2] : tail.Count;
                if (ParameterValues(tail.GetRange(from, to - from)) is not { } values) return null;
                perBar.Add(values);
            }
            frame = [all[^1]];
            barTrfs = all.GetRange(0, (int)count);
        }
        List<double[]> positions;
        List<long> included;
        bool stepped = false;
        if (containerItem)
        {
            if (count != 1 || trfs.GetValueOrDefault(Positions) is not { Count: 0 }) return null;
            positions = [[1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]];
            included = [1];
        }
        else if (trfs.TryGetValue(Positions, out var stored) && !(stepsWhenEmpty && stored.Count == 0))
        {
            positions = stored;
            included = IncludedFlags(caps);
        }
        else
        {
            // Revit 2020 stores no positions: bar k lies k steps along the normal of the shape plane (third column of the frame); the step is
            // the stored spacing signed by the set length for a fixed number with spacing (layout 3), else the set length over the gaps
            // (layout 4, a minimum clear spacing, stores a count and a set length and no spacing that applies: the bars are evenly spread over the set)
            // Revit 2022 and later store the flags of all positions (m_includedBars) instead of the two of the end bars
            if (IntegerOf(caps, "RebarInstBase.m_layoutRule") is not long layout || layout is < 0 or > 4) return null;
            double? step = 0;
            if (count > 1)
            {
                double? length = RealOf(caps, "RebarInstBase.m_endPar");
                double? spacing = RealOf(caps, "RebarInstBase.m_maxSpacing");
                step = length is not double setLength || !Model.Parameter.IsSetDouble(setLength) ? null
                    : layout != 3 ? setLength / (count - 1)
                    : spacing is double gap && Model.Parameter.IsSetDouble(gap) ? Math.CopySign(gap, setLength) : null;
            }
            // An unset layout distance is not a coordinate. Keep the set values without synthesizing its positions.
            positions = step is double distance
                ? Enumerable.Range(0, (int)count).Select(k => new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1,
                    k * distance * frame[0][2], k * distance * frame[0][5], k * distance * frame[0][8] }).ToList() : [];
            if (stepsWhenEmpty) included = IncludedFlags(caps);
            else
            {
                if (IntegerOf(caps, "RebarInstBase.m_includeFirstBar") is not long first || IntegerOf(caps, "RebarInstBase.m_includeLastBar") is not long last) return null;
                included = Enumerable.Repeat(1L, (int)count).ToList();
                if (count > 1) { included[0] = first; included[^1] = last; }
            }
            stepped = true;
            // a bar moved on its own does not stand at its step
            if (stepsWhenEmpty && trfs.GetValueOrDefault("m_individualBarsTrf") is { } moved && !moved.TrueForAll(IsIdentity)) return null;
            // the steps do not carry the placement of the varying bars: a bar moved by its own transform is kept for its values, not drawn
            unplaced = step == null || barTrfs != null && !barTrfs.TrueForAll(IsIdentity);
        }
        if (stepped && included.Count != count || !unplaced && positions.Count != count || included.Count != 0 && included.Count != count) return null;
        return new PendingBar((int)barType, (int)shape, (int)hook0, (int)hook1, orient0, orient1, barLength,
            index, doubles, positions, included, frame[0], inAssembly, Stepped: stepped, PerBar: perBar)
        {
            Values = SetValuesOf(caps, own, index, doubles, perBar) with
            {
                // a length of every position gives those of the included bars
                IncludedLengths = barLengths?.Count == count && included.Count == count
                    ? barLengths.Where((_, i) => included[i] != 0).ToList() : null,
            },
            Unplaced = unplaced,
        };
    }

    /// <summary>The set values of an instance. Bars of varying length that all store the shape parameters of the instance are
    /// one length, which the set then lists.</summary>
    private static RebarSetValues SetValuesOf(List<WideBlockWalker.Capture> caps, List<WideBlockWalker.Capture> own,
        IReadOnlyDictionary<long, int> index, IReadOnlyList<double> doubles,
        List<(IReadOnlyDictionary<long, int> Index, IReadOnlyList<double> Doubles)>? perBar)
    {
        var values = ReadSetValues(caps);
        if (perBar == null || !perBar.TrueForAll(bar => bar.Index.Count == index.Count
            && index.All(pair => bar.Index.TryGetValue(pair.Key, out int at) && bar.Doubles[at] == doubles[pair.Value]))) return values;
        return values with { BarsAlike = true, Dimensions = ReadSetValues(own).Dimensions };
    }

    private static bool IsIdentity(double[] trf) =>
        trf.Select((value, i) => Math.Abs(value - (i is 0 or 4 or 8 ? 1 : 0))).All(difference => difference < 1e-9);

    /// <summary>The values of a ParamVector: the index of each parameter id into its doubles; null when they do not add up.</summary>
    private static (IReadOnlyDictionary<long, int> Index, IReadOnlyList<double> Doubles)? ParameterValues(List<WideBlockWalker.Capture> caps)
    {
        var ids = new List<long>();
        var indexes = new List<int>();
        var doubles = new List<double>();
        const string doublesPrefix = WideBlockWalker.AllItemsKeyPrefix + "ParamVectorValues.m_doubles@";
        foreach (ref readonly var c in CollectionsMarshal.AsSpan(caps))
        {
            if (c.Key == "std::pair< ElementId, ParamVectorIterator >.first") ids.Add(c.Integer);
            if (c.Key == "ParamVectorIterator.m_index") indexes.Add((int)c.Integer);
            if (c.Key.StartsWith(doublesPrefix, StringComparison.Ordinal) && c.Kind == WideBlockWalker.CaptureKind.Real) doubles.Add(c.Real);
        }
        if (ids.Count != indexes.Count || ids.Count == 0 || new HashSet<long>(ids).Count != ids.Count || !AllBelow(indexes, doubles.Count)) return null;
        return (ids.Zip(indexes).ToDictionary(pair => pair.First, pair => pair.Second), doubles);
    }

    private const long MaxBarPositions = 100_000;

    /// <summary>A hook of a shape driven bar; null when the bar has none at that end, <paramref name="unsupported"/> set when it has one
    /// that is not supported (an orientation of the instance that is not 0, -1 or the shape's own left, a hook length setting that is not a plain tangent length).</summary>
    private static RebarShapeSolver.Hook? HookOf(int hookId, long instanceOrientation, int end, ShapeDefinition shape,
        Dictionary<int, HookKind> hookKinds, BarKind barKind, double diameter, ref bool unsupported)
    {
        if (hookId < 0) return null;
        // An instance orientation of 1 (left) is read only where it is the orientation the shape gives that end (both hooked bars of the Revit 2021
        // sample store it so, on the end the shape orients to the left); one that contradicts the shape is not read
        if (!hookKinds.TryGetValue(hookId, out var kind) || instanceOrientation is not (0 or -1)
            && !(instanceOrientation == 1 && end < shape.HookOrientation.Count && shape.HookOrientation[end] == 1)) { unsupported = true; return null; }
        // the shape orients the hooks seen from the end of the bar towards its inside (1 left, 3 right); along the bar the end hook is mirrored.
        int side = (shape.HookOrientation[end], end) switch { (1, 0) => 1, (3, 0) => -1, (1, 1) => -1, (3, 1) => 1, _ => 0 };
        double radius = ((kind.Style == 1 ? barKind.StirrupTieBend : barKind.StandardHookBend) + diameter) / 2;
        double? tangent = null, leg = null;
        if (barKind.HookLengths.TryGetValue(hookId, out var setting) && (setting.Hook > 0 || setting.Offset > 0 || setting.Tangent > 0))
        {
            if (setting.Hook > 0 && setting.Offset < 0 && setting.Tangent < 0 && Math.Abs(kind.Angle - Math.PI / 2) < 1e-9)
                // a quarter turn hook with a hook length only: the length reaches from the outer surface of the bar on the far side of the
                // edge to the end of the leg, so it is the radius of the outer surface of the bend (bend radius plus half a diameter) and the leg
                leg = setting.Hook - radius - diameter / 2;
            else
            {
                if (setting.Hook != setting.Tangent || setting.Offset >= 0) unsupported = true;
                tangent = setting.Tangent;
            }
        }
        if (side == 0) { unsupported = true; return null; }
        return new RebarShapeSolver.Hook(kind.Angle, radius, side, tangent, kind.Multiplier, leg);
    }

    /// <summary>The bars of a shape driven bar with no cache, from <see cref="RebarShapeSolver"/> (null when the shape is outside what it
    /// covers). The bar positions move the first bar twice, as for the cached bars; the positions of a held instance are
    /// the bar steps themselves and move it once (<see cref="RebarBars.ModelPaths"/> always holds the single move).</summary>
    internal static RebarBars? SolveShapeDriven(PendingBar bar, ShapeDefinition shape, Dictionary<int, HookKind> hookKinds, BarKind barKind, double diameter)
    {
        if (bar.Unplaced) return null;
        var first = bar.PerBar == null ? SolveBar(bar, bar.ParameterIndex, bar.Doubles, shape, hookKinds, barKind, diameter) : null;
        if (bar.PerBar == null && first == null) return null;
        var bars = new List<IReadOnlyList<RebarSegment>>();
        List<IReadOnlyList<RebarSegment>>? modelPaths = bar.Held ? null : [];
        var positionIndexes = new List<int>();
        for (int i = 0; i < bar.Positions.Count; i++)
        {
            if (bar.Included.Count != 0 && bar.Included[i] == 0) continue;
            var own = first ?? SolveBar(bar, bar.PerBar![i].Index, bar.PerBar[i].Doubles, shape, hookKinds, barKind, diameter);
            if (own == null) return null;
            var placed = own.Select(s => s.Moved(bar.Positions[i])).ToList();
            modelPaths?.Add(placed);
            positionIndexes.Add(i);
            bars.Add(bar.Held ? placed : placed.Select(s => s.Moved(bar.Positions[i])).ToList());
        }
        return new RebarBars(bar.BarTypeId, 0, bar.PerBar == null ? bar.BarLength : null, bars,
            ShapeName: bar.ShapeId.ToString(CultureInfo.InvariantCulture), InAssembly: bar.InAssembly, ShapeId: bar.ShapeId, ModelPaths: modelPaths,
            PositionIndexes: positionIndexes, PositionCount: bar.Positions.Count, Stepped: bar.Stepped)
        {
            SetValues = bar.Values,
        };
    }

    /// <summary>The centre line of one bar of the set, placed by the frame of the shape.</summary>
    private static List<RebarSegment>? SolveBar(PendingBar bar, IReadOnlyDictionary<long, int> parameterIndex, IReadOnlyList<double> doubles,
        ShapeDefinition shape, Dictionary<int, HookKind> hookKinds, BarKind barKind, double diameter)
    {
        var lengths = new List<double>();
        foreach (long parameter in shape.ParameterIds)
        {
            if (!parameterIndex.TryGetValue(parameter, out int index)) return null;
            lengths.Add(doubles[index]);
        }
        // the middle edge of a joggle given by projections: the vector between its outer corners is the sum of the projections
        double[]? joggle = null;
        if (shape.Projections != null)
        {
            joggle = [0, 0, 0];
            foreach (var (parameter, direction) in shape.Projections)
            {
                if (!parameterIndex.TryGetValue(parameter, out int index)) return null;
                for (int k = 0; k < 3; k++) joggle[k] += doubles[index] * direction[k];
            }
            // its length parameter must say the same
            if (Math.Abs(Math.Sqrt(joggle[0] * joggle[0] + joggle[1] * joggle[1]) - lengths[1]) > 1e-6) return null;
        }
        bool unsupported = false;
        // the two hooks of one bar do not mix the orientations 1 and -1
        if (bar.HookId0 >= 0 && bar.HookId1 >= 0 && bar.HookOrientation0 * bar.HookOrientation1 == -1) return null;
        var start = HookOf(bar.HookId0, bar.HookOrientation0, 0, shape, hookKinds, barKind, diameter, ref unsupported);
        var end = HookOf(bar.HookId1, bar.HookOrientation1, 1, shape, hookKinds, barKind, diameter, ref unsupported);
        if (unsupported) return null;
        double corner = ((shape.Style == 1 ? barKind.StirrupTieBend : barKind.StandardBend) + diameter) / 2;
        var pieces = joggle != null
            ? RebarShapeSolver.SolveJoggle(shape.Directions[0], shape.Directions[2], joggle, [lengths[0], lengths[2]], shape.Turns, diameter, corner, start == null && end == null)
            : RebarShapeSolver.Solve(shape.Directions, lengths, shape.Turns, diameter, corner, start, end);
        if (pieces == null) return null;
        return pieces.Select(piece => piece.Moved(bar.Frame)).ToList();
    }
}
