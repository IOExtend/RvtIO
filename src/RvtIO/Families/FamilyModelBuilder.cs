using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Families;

/// <summary>
/// Makes the model of the forms of a family and the relations that place them from its records. Anything not read or not
/// understood refuses the whole family, and equal coordinates alone never join two records.
/// </summary>
internal static class FamilyModelBuilder
{
    private const double Tolerance = 1e-6; // feet

    /// <param name="records">The records of the family.</param>
    /// <param name="loaded">Whether the family is loaded into another one, which may ask where a plane of it goes that no form of
    /// it follows: a guide sketch could place such a plane, so none is read there.</param>
    public static (FamilyModel? Model, RvtFamilyRefusal? Refusal) Build(FamilyRecords records, bool loaded = false)
    {
        var pruned = FamilyEmptyContent.Prune(loaded ? records with { IsLoadedFamily = true } : records);
        var read = BuildPruned(pruned, loaded);
        // A loaded family keeps no member the file stores whole: its saved state is not checked against the faces it stores.
        var unread = new RvtFamilyRefusal("unsupported-construct", string.Join(", ", pruned.UnsupportedContent.Distinct()));
        if (loaded && read.Model?.Frozen.Count > 0) return (null, unread);
        if (read.Model != null) return read;
        // A leaning branch is turned to the axes only for a family refused as the file has it, so no family built without that is
        // read another way. What is still refused keeps the reason of the records as they are.
        var turned = FamilyTurnedFrame.Apply(pruned);
        if (!ReferenceEquals(turned, pruned) && BuildPruned(turned, loaded) is { Model: not null } leaning)
            return loaded && leaning.Model.Frozen.Count > 0 ? (null, unread) : leaning;
        // What is still refused takes forms whose shape it cannot rebuild as the file stores them, where nothing a type gives may move
        // them: a family built before is read as before. A loaded family keeps none (its saved state is not checked).
        return !loaded && BuildStored(pruned) is { } stored ? stored : (read.Model, read.Refusal);
    }

    /// <summary>The model of a family refused as the file has it, with the forms it could not build kept as the file stores them
    /// (<see cref="FamilyRecords.StoredForms"/>): the form that the refusal came from is left out of the forms and its sketches are
    /// kept as places, until the family is built or a form that cannot be stored is what refuses it. Null where none builds.</summary>
    private static (FamilyModel? Model, RvtFamilyRefusal? Refusal)? BuildStored(FamilyRecords records)
    {
        var stored = new Dictionary<int, FamilyStoredForm>();
        var current = records;
        while (true)
        {
            var (model, refusal, form) = BuildPrunedBy(current, false);
            if (model != null) return stored.Count > 0 ? (model, null) : null;
            // Each round takes one more form, so this ends.
            if (form is not int failed || stored.ContainsKey(failed) || !CanStore(records, failed, refusal!, out var keep)) return null;
            stored[failed] = keep;
            current = records with
            {
                Extrusions = [.. records.Extrusions.Where(extrusion => !stored.ContainsKey(extrusion.Id))],
                Revolutions = [.. (records.Revolutions ?? []).Where(revolution => !stored.ContainsKey(revolution.Id))],
                Sweeps = [.. (records.Sweeps ?? []).Where(sweep => !stored.ContainsKey(sweep.Id))],
                StoredForms = new Dictionary<int, FamilyStoredForm>(stored),
            };
        }
    }

    /// <summary>Whether the form <paramref name="id"/> that a refusal came from may be kept as the file stores it, and its record.
    /// The refusal has to name a curve of the form whose shape is not built: a spline or an ellipse the builder refuses, or an arc
    /// of a path picked from the edge of a cap, which the curve it copies places. Any other refusal is of relations or records that
    /// are not understood, and they may move a form in a way that no place of it shows.
    /// An extrusion without a blend, a revolution or a sweep of its own profile, that no parameter gives anything but whether it is shown
    /// or its material, that no instance cuts, and no face of which a dimension or an alignment names (a place this keeps no variable of).
    /// A sweep also needs a path drawn on a plane that stays, or picked from the edges of a cap (PlaceStored): nothing else places its
    /// curves off their own plane.</summary>
    private static bool CanStore(FamilyRecords records, int id, RvtFamilyRefusal why, out FamilyStoredForm stored)
    {
        stored = null!;
        var extrusion = records.Extrusions.FirstOrDefault(form => form.Id == id);
        var revolution = (records.Revolutions ?? []).FirstOrDefault(form => form.Id == id);
        var sweep = (records.Sweeps ?? []).FirstOrDefault(form => form.Id == id);
        if (extrusion == null && revolution == null && sweep == null || extrusion?.Blend != null || sweep?.Loaded != null) return false;
        var curve = records.Lines.FirstOrDefault(line => why.Detail == $"curve {line.Id}");
        if (why.Code != "unsupported-construct" || curve == null || !(curve is { IsStraight: false, Arc: null }
                || curve.Arc != null && records.EdgeCopies.ContainsKey(curve.Id))) return false;
        if (records.CutForms.ContainsKey(id)) return false;
        if (sweep != null && (sweep.PathHost is { } host && !(host is { GeometryTag: -1, SubTag: -1 }
                    && records.Planes.Any(plane => plane.ElementId == host.ElementId && plane.Stays))
                || sweep.Path.Any(curve => records.SweepEdges.ContainsKey(curve.LineId) || records.SideEdges.ContainsKey(curve.LineId)))) return false;
        // What a parameter gives the form besides these is not followed.
        if (records.Associations.Any(a => a.ElementId == id
                && a.ElementPropertyId is not ((long)BuiltInParameter.IS_VISIBLE_PARAM or (long)BuiltInParameter.MATERIAL_ID_PARAM))) return false;
        // No dimension or alignment names a face of the form: it is a place this keeps no variable of.
        if (records.Dimensions.Any(d => d.References.Any(reference => reference.ElementId == id))) return false;
        stored = new FamilyStoredForm(id, why, extrusion, revolution, sweep);
        return true;
    }

    /// <summary>The model of the records. A free line of a profile that an unlocked dimension meets (see
    /// <see cref="Builder.FreeLines"/>) is built to turn where that is the only model that holds the type; a family whose
    /// second model is refused keeps the first.</summary>
    private static FamilyModel BuildTurning(FamilyRecords records)
    {
        var first = new Builder(records, false);
        var model = first.Build();
        if (first.MeetingLines.Count == 0) return model;
        try { return new Builder(records, false, turning: first.MeetingLines).Build(); }
        catch (Refused) { return model; }
    }

    private static (FamilyModel? Model, RvtFamilyRefusal? Refusal) BuildPruned(FamilyRecords records, bool loaded)
    {
        var (model, refusal, _) = BuildPrunedBy(records, loaded);
        return (model, refusal);
    }

    /// <summary>The model of the records, or why there is none and the form whose own check refused, where one did.</summary>
    private static (FamilyModel? Model, RvtFamilyRefusal? Refusal, int? Form) BuildPrunedBy(FamilyRecords records, bool loaded)
    {
        try
        {
            // A profile that stands elsewhere on the arc of its path is the one at the end the sketch holds, turned about the centre.
            var slid = FamilyProfileSlide.Apply(records, out string? unsupported);
            if (unsupported != null) throw Unsupported(unsupported);
            slid = FamilyProfileLevel.Apply(slid, out unsupported);
            if (unsupported != null) throw Unsupported(unsupported);
            try { return (BuildTurning(slid), null, null); }
            // An angle that nothing reads stops the family: the guide sketches that carry it are read on a second pass, which
            // only a family refused for such an angle takes, so no family built before is read another way. What it still
            // refuses keeps the reason of the first pass.
            catch (Refused first) when (first.Refusal is { Code: "unrecognized-reference" }
                && (first.Refusal.Detail.StartsWith("AngularDim ", StringComparison.Ordinal) || first.Refusal.Detail.StartsWith("VarSketchDistConstrObj ", StringComparison.Ordinal)))
            {
                try { return (new Builder(slid, true, loaded).Build(), null, null); }
                catch (Refused) { throw first; }
            }
        }
        catch (Refused refused) { return (null, refused.Refusal, refused.Form); }
    }

    /// <summary>The root of the group of <paramref name="node"/> in a forest of parents, with the path halved; a node not yet in
    /// the forest is a root. No recursion: a file can chain a group as long as it has nodes.</summary>
    internal static int FindGroup(Dictionary<int, int> parent, int node)
    {
        while (true)
        {
            if (!parent.TryGetValue(node, out int up)) parent[node] = up = node;
            if (up == node) return node;
            if (!parent.TryGetValue(up, out int grand)) grand = up;
            parent[node] = grand;
            node = grand;
        }
    }

    private sealed class Refused(string code, string detail) : Exception
    {
        public RvtFamilyRefusal Refusal { get; } = new(code, detail);

        /// <summary>The form whose own check refused, where one did (see <c>Builder.Checking</c>).</summary>
        public int? Form { get; set; }
    }

    private static Refused Unsupported(string detail) => new("unsupported-construct", detail);

    private static Refused Unrecognized(string detail) => new("unrecognized-reference", detail);

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The direction of a dimension along no axis is stored with the rounding of its own computation: two dimensions of
    /// one side differ in the last bit of their components, and exact elimination takes the two relations that come of it for
    /// two. Rounded to a grid of 2^-30, the same direction is the same numbers, and a back dimension is the front one negated.</summary>
    internal const double DirectionGrid = 1073741824.0;

    // Whether the dimension's references, labels and values are one per segment, and every segment has the flag this
    // reads for the kind of dimension.
    internal static bool KnownSegments(FamilyDimensionRecord dimension)
    {
        int segments = dimension.SegmentFlags.Count;
        bool equality = dimension.IsEquality;
        return dimension.References.Count == segments + 1 && dimension.ParameterIds.Count == segments
            && dimension.SegmentValues.Count == segments
            && Enumerable.Range(0, segments).All(i =>
            {
                long flags = dimension.SegmentFlags[i];
                bool labelled = dimension.ParameterIds[i] != -1;
                return dimension.IsAlignment ? !labelled && flags is FamilyRules.LockedSegmentFlag or FamilyRules.UnlockedSegmentFlag
                    : equality ? !labelled && (flags == FamilyRules.EqualSegmentFlag || dimension.IsLockedEquality)
                    : flags is FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag;
            });
    }

    /// <summary>The axis a direction runs along, or null for a slanted or empty one.</summary>
    internal static int? AxisOf(double[] direction)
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

    /// <summary>Whether a line of a sketch square to <paramref name="normal"/> is straight, runs along no axis and stays in the
    /// plane of the sketch.</summary>
    private static bool Slants(FamilySketchLine line, int normal) => line.IsStraight && Direction(line) == null
        && Math.Abs(line.End[normal] - line.Start[normal]) <= Tolerance
        && Math.Abs(line.End[(normal + 1) % 3] - line.Start[(normal + 1) % 3]) > Tolerance;

    /// <summary>The way a path that is one arc leaves the end the sketch holds at an angle, and the way to the centre of the arc
    /// across that, for an arc in a plane square to <paramref name="normal"/>. <paramref name="turn"/> is the sign of the normal of
    /// its frame (x crossed with y) along that axis, <paramref name="runs"/> the sign of its end angle less its start angle,
    /// <paramref name="end"/> the held end (0 at the start angle) and <paramref name="radial"/> the direction from the centre to
    /// it in the two axes that follow the normal.</summary>
    internal static (FamilyStep Tangent, FamilyStep Centre) TurnFrame(int normal, int turn, int runs, int end, (int U, int V) radial)
    {
        int way = turn * runs * (end == 0 ? 1 : -1);
        return radial.V != 0
            ? (new FamilyStep((normal + 1) % 3, -way * radial.V), new FamilyStep((normal + 2) % 3, -radial.V))
            : (new FamilyStep((normal + 2) % 3, way * radial.U), new FamilyStep((normal + 1) % 3, -radial.U));
    }

    private sealed class Builder(FamilyRecords records, bool readGuides, bool loaded = false, IReadOnlyDictionary<int, int>? turning = null)
    {
        /// <summary>The lines of profiles that a second pass lets turn (line id to the axis across the line) and that this pass
        /// found to meet an unlocked dimension at their one place: see <see cref="FreeLines"/>.</summary>
        public Dictionary<int, int> MeetingLines { get; } = [];

        // A coordinate; the coordinates the records join share the root of one tree.
        private sealed class Node
        {
            public int Parent;
            public double Stored;
            public bool Anchored;
            // A radius: a length, not a place, so it does not tie the coordinates along the axes together.
            public bool Length;
            public List<int> Elements = [];
        }

        /// <summary>The arc of a profile curve in the two axes that follow the axis of its extrusion: the way its own
        /// direction (from its start to its end) turns, the whole quarter turns it makes, and the direction from the centre
        /// to each of its ends (U, V components of 1, 0 or -1).</summary>
        private sealed record ArcShape(int Way, int Quarters, (int U, int V) StartDirection, (int U, int V) EndDirection);

        /// <summary>An arc of any turn whose ends are at half the angle <paramref name="Angle"/> measures either side of the direction
        /// <paramref name="Mid"/> (radians, from the first axis towards the second), turning the way <paramref name="Way"/> says.</summary>
        private sealed record SpanArc(FamilyAngularDimension Angle, double Mid, int Way);

        // IsSlope: the run of a line along one axis against its run along the other, which ties the two ends along each axis, not the
        // axes. IsMixed: a place along a direction that is along no axis, against the two coordinates it is made of (PlaceAlong): it
        // ties no group of a coordinate to another, but settles one of them where the other two are settled (see Anchor).
        // SlopeParameter: the label that gives the slope of the line in each type, saved beyond a right angle when SlopeObtuse.
        // IsGuide: a slope of a line of a guide sketch, which is no equation of the model but a check of it (see Assemble).
        private sealed record Equation(List<(int Node, double Coefficient)> Terms, long? Parameter, int Sign, double Constant,
            int Source, bool IsWeak, bool IsOffset = false, bool IsAssumed = false, bool IsSlope = false, bool IsMixed = false, bool MustHold = false,
            (int Tag, int Axis, int? End)? Held = null, bool WorkPlane = false, long? SlopeParameter = null, bool SlopeObtuse = false, bool IsGuide = false,
            long? TrigParameter = null, bool TrigSine = false, bool IsLevel = false, bool KeepsShape = false,
            FamilySlopeFunction SlopeFunction = FamilySlopeFunction.Tangent);

        // Pairs of coordinates that a type may not give one value (see FamilyModel.Apart), with the element that needs them apart.
        private readonly List<(int First, int Second, int Source)> _apart = [];
        // The slopes of the lines of guide sketches (see FamilyModel.Guides).
        private readonly List<Equation> _guides = [];
        // The ends of arcs of a profile that the sketch holds at no angle.
        private readonly HashSet<(int Line, int End)> _unheldEnds = [];
        // The arcs of a circle of quarters of several such ends (see FreeEndsJoinHeldEnds and CheckUnheldEnds).
        private readonly HashSet<int> _severalUnheld = [];

        // The arcs of profiles of extrusions and revolutions that turn no whole quarters from the axes through their centres, and
        // their ends, which lie on their circles (see FamilyArcEnd): the coordinates of the end, of the centre and the radius.
        private readonly HashSet<int> _anyTurn = [];
        // The two ends, as nodes, of each corner of a revolution that no join makes.
        private readonly List<(int Revolution, int[] Stop, int[] Start)> _openCorners = [];
        // The ellipses of the profiles of revolutions, each of whole quarters on axes of its plane (see EllipseShape).
        private readonly HashSet<int> _ellipses = [];
        private readonly List<(int U, int V, int CentreU, int CentreV, int Radius, double? Angle, int Source,
            (int Node, double Base, double Factor)? Span)> _arcEnds = [];

        /// <summary>The bend <see cref="ReadTurned"/> reads: the arc, the leg along an axis and its end it holds, the leg a label
        /// turns, that label and the way it turns (1 or -1, the sign of the cross product of the held end by the other end).
        /// <c>Line</c> is set for an arc that no constraint holds tangent (see <see cref="ReadPressLine"/>).</summary>
        private sealed record TurnedBend(int Arc, FamilySketchLine Axis, int Held, FamilySketchLine Leg, FamilyAngularDimension Angle, int Sense,
            PressLine? Line = null);

        /// <summary>The reference line a bend that no constraint holds tangent is checked against: the line its leg is aligned to, that
        /// alignment, the planes that stay (across the axis after the normal of the plane of the path, and across the one after that) that
        /// hold the corner the line starts at, and which end of the line that is.</summary>
        private sealed record PressLine(FamilySketchLine Reference, FamilyDimensionRecord Alignment, FamilyReference First, FamilyReference Second,
            int Corner);

        private readonly Dictionary<int, TurnedBend> _turned = [];
        private readonly HashSet<int> _turnedLegs = [];

        // The arcs of any turn that an angle of their own between their ends turns about their centre, by the arc (SpanOf), and
        // the angles that do it.
        private readonly Dictionary<int, SpanArc> _spanArcs = [];
        private readonly HashSet<FamilyAngularDimension> _spanAngles = [];

        // The arcs of any turn neither end of which the sketch holds at its angle (see KeepShapes).
        private readonly List<(FamilySketchLine Line, int Axis)> _looseArcs = [];
        // Those of a sweep profile that the sketch holds at one end.
        private readonly List<(FamilySketchLine Line, int Axis)> _halfHeldArcs = [];
        // Those of the profile of a revolution.
        private readonly List<(FamilySketchLine Line, int Axis)> _halfHeldTurned = [];
        // The angle the axis line of a revolution leans from the axis of the family it runs nearer to, where it leans.
        private readonly Dictionary<int, double> _axisLean = [];
        // The places of the two ends of each such axis, which its slope ties together.
        private readonly List<int[]> _axisNodes = [];

        // The groups that stay where they are stored, by their nodes, and the oldest element of each, which holds it. A group whose
        // oldest is of a kind Revit was seen to hold it (Verified) stays where it is stored all the same but refuses no type.
        private readonly List<(List<int> Nodes, int Oldest, bool Verified)> _stays = [];
        // The stays that hold only the place of a profile on its path (by the list of its node): they take no bends with them.
        private readonly HashSet<List<int>> _stationStays = new(ReferenceEqualityComparer.Instance);
        // The stays of unlocked alignments, each dropped where other relations place both its sides.
        private readonly HashSet<List<int>> _unlocked = [];
        // Those of the profiles of loaded families, laid into the model (see Lay); the sweep holds each.
        private readonly List<FamilyStay> _laidStays = [];
        private readonly Dictionary<int, FamilyHeldPlane> _heldPlanes = [];
        private readonly List<FamilyProfileFormulas> _profileFormulas = [];
        private readonly Dictionary<(int Sweep, long Own), long> _calculated = [];
        // The parameters that give the offsets, the turn or the flip of the profile of a sweep, by sweep.
        private readonly Dictionary<int, SortedSet<long>> _offsetInputs = [];

        /// <summary>The normal of the plane of the path of a sweep, the leg its profile is drawn on, and the way each leg runs.
        /// A leg is a line of the path (<c>Legs</c> is the index of its curve) or, where an arc starts or ends the path or follows
        /// another, the rest of the way to the corner the arc rounds (-1). <c>Bends[i]</c> is the index of the arc curve that rounds
        /// corner i, or -1. <c>OnEnd</c> is the end of the arc the profile stands at, when it stands on an arc (-1 on a line).</summary>
        private sealed record SweepShape(int Normal, int On, IReadOnlyList<FamilyStep> Steps, IReadOnlyList<int> Legs,
            IReadOnlyList<int> Bends, int OnEnd)
        {
            public int Along => Steps[On].Axis;

            public TurnShape? Turn { get; init; }

            /// <summary>Per step, whether the leg runs along no axis (see <see cref="FamilySweep.Slants"/>).</summary>
            public IReadOnlyList<bool> Slants { get; init; } = [];

            /// <summary>Per curve of the path: the arcs of any turn that round a corner next to a slanted leg.</summary>
            public IReadOnlySet<int> Tangent { get; init; } = new HashSet<int>();

            /// <summary>The slanted legs that no arc rounds: they have no line but their own corners (see <see cref="FamilySlant.Own"/>).</summary>
            public IReadOnlySet<int> Own { get; init; } = new HashSet<int>();

            /// <summary>The slanted legs of an open path that an arc rounds at the end only, and that start at a mitre with an axis
            /// leg: the leg runs from that corner tangent to the circle of the arc (see <see cref="FamilySlantTangent"/>).</summary>
            public IReadOnlySet<int> Pointed { get; init; } = new HashSet<int>();
        }

        /// <summary>An arc that is the whole path of a sweep and turns through the angle of a dimension of its own: the curve of the
        /// arc, the end <c>Held</c> the sketch holds at its angle (where the profile stands), the direction <c>Radial</c> from the centre
        /// to that end, the dimension <c>Angle</c> that places the other end, and the way the path leaves the held end (<c>Tangent</c>)
        /// and the direction from there to the centre (<c>Centre</c>). An arc that no end of is held (<c>Held</c> -1) turns about its
        /// centre by the angle between its ends (<c>Span</c>, see <see cref="SpanOf"/>): the profile stands at its middle, in the
        /// direction <c>Radial</c> from the centre.</summary>
        private sealed record TurnShape(int Arc, int Held, (int U, int V) Radial, FamilyAngularDimension Angle, FamilyStep Tangent,
            FamilyStep Centre, SpanArc? Span = null)
        {
            /// <summary>Set where no constraint holds the end <c>Held</c> at its angle: the other relations imply it (<see cref="RadialTurn"/>).</summary>
            public bool Assumed { get; init; }
        }

        // The corners of the path and of the loops of a sweep, and the two corners of each place no join closes, as nodes (-1
        // for the coordinate along what the corner is on); the radius of the arc of each corner of the path (-1 for none); the
        // radius and the angle of the arc that is the whole path.
        private sealed record PlacedSweep(int[][] Path, int[][][] Loops, (int[] First, int[] Second)[] Gaps, int[] Bends,
            (int Radius, int Angle)? Turn = null)
        {
            /// <summary>Per leg of the path: the nodes of the two ends of the line a leg along no axis lies on, and the axis whose
            /// coordinate holds each of its corners (see <see cref="FamilySlant"/>); null for a leg along an axis.</summary>
            public (int[] From, int[] To, int HeldStart, int HeldEnd, bool Own, (int[] Centre, int Radius, int Side)? Tangent)?[] Slants { get; init; } = [];
        }

        private readonly Dictionary<int, FamilySweepRecord> _sweeps = (records.Sweeps ?? []).ToDictionary(sweep => sweep.Id);
        private readonly Dictionary<int, SweepShape> _shapes = [];

        /// <summary>A sweep of a profile once round a circle, which the model has as the revolution of that profile about the axis
        /// of the circle: its ring axis <c>Normal</c>, the axis <c>Across</c> the profile plane is across, and the third axis
        /// <c>Out</c>, along which the profile stands <c>Way</c> (1 or -1) radii from the centre; <c>Circle</c> is the line whose
        /// centre and radius are those of the circle.</summary>
        private sealed record RingShape(FamilySweepRecord Sweep, int Normal, int Across, int Out, int Way, FamilySketchLine Circle);

        private readonly Dictionary<int, RingShape> _rings = [];
        // The profiles that loaded families draw: the family solved as the host gives it, and where its x and y go along the axes.
        private sealed record LaidProfile(FamilyModel Model, double[] Positions, int[] X, int[] Y, double[] Shift,
            IReadOnlyList<(long Parameter, double Value, double[] Along)> Driven, IReadOnlyList<long> Slopes);

        private readonly Dictionary<int, LaidProfile> _laid = [];
        // The side faces of loaded profiles that are tied to the path already (see OnLoadedSweep).
        private readonly HashSet<(int Sweep, int ProfileLine, int PathLine)> _loadedFaces = [];
        // The faces of loaded profiles that a parameter of the profile moves: each is tied to the place the family gives its corner,
        // when the profile is laid into the host (see Lay). The node is the face, the path node (or -1) and the sign are what a face
        // beside another leg of the path hangs from.
        private sealed record LaidFace(int Sweep, int Loop, int Corner, int Axis, int Node, int Path, int Sign);
        private readonly List<LaidFace> _laidFaces = [];
        // The corners of the profiles laid that their sketches leave to close, by sweep (see FamilyModel.Meetings).
        private readonly Dictionary<int, List<FamilyGap>> _laidGaps = [];
        // The sketches of paths whose arcs have an end held by a tangent constraint.
        private readonly HashSet<int> _tangentSketches = [];
        // The planes the profiles of the sweeps are drawn from, with the sweep each is of, and the coordinate of the sketch plane
        // of each path.
        private readonly Dictionary<int, (FamilySweepRecord Sweep, FamilyPlaneRecord Plane)> _profilePlanes = [];
        // The planes of the profiles of a swept blend that run through its path line, across an axis the line does not run along.
        private readonly Dictionary<int, (int Line, int Axis)> _blendPlanes = [];
        // The planes the profiles of a swept blend are drawn on: each stands on the path line at an end of it.
        private readonly HashSet<int> _blendStands = [];
        private readonly Dictionary<int, int> _sweepPlanes = [];

        private readonly Dictionary<int, FamilySketchLine> _lines = records.Lines.ToDictionary(line => line.Id);
        // The closed curves (circles and ellipses) that are read as two halves.
        private readonly HashSet<int> _halved = [.. records.Lines.Select(line => line.CircleId).OfType<int>()];
        private readonly Dictionary<int, FamilyPlaneRecord> _planes = records.Planes.ToDictionary(plane => plane.ElementId);
        private readonly Dictionary<int, FamilyExtrusionRecord> _extrusions =
            records.Extrusions.ToDictionary(extrusion => extrusion.Id);
        private readonly Dictionary<int, FamilyInstanceRecord> _instances = (records.Instances ?? []).ToDictionary(instance => instance.Id);
        private readonly Dictionary<int, FamilyInstanceRecord> _texts = records.Texts.ToDictionary(text => text.Id);
        private readonly Dictionary<int, FamilySymbolRecord> _symbols = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        // The instances whose origin is tied to the plane they stand on.
        private readonly HashSet<int> _stood = [];
        // The members of the arrays read, by group: the array, the index of the member along it and its one instance.
        private readonly Dictionary<int, (FamilyArrayRecord Array, int Index, FamilyInstanceRecord Instance)> _arrayGroups = [];
        // The member groups of the arrays no type shows a member of.
        private readonly HashSet<int> _unseenGroups = [];
        // The places each dimension of an assumed measured parameter measures.
        private readonly List<(long Parameter, int First, int Second)> _measuredPlaces = [];
        // The same for the radial arrays read, by group, and the arrays by id with the parameter that labels the radius, if any.
        private readonly Dictionary<int, (FamilyRadialArrayRecord Array, int Index, FamilyInstanceRecord Instance)> _radialGroups = [];
        private readonly Dictionary<int, FamilyRadialArrayRecord> _radialArrays = [];
        private readonly Dictionary<int, long?> _radiusLabels = [];
        // The dimensions that keep the members of an array equally spaced.
        private readonly HashSet<int> _spacings = records.Dimensions.Where(dimension => dimension.SpacesArray)
            .Select(dimension => dimension.Id).ToHashSet();
        private readonly Dictionary<int, FamilyRevolutionRecord> _revolutions =
            (records.Revolutions ?? []).ToDictionary(revolution => revolution.Id);
        private readonly Dictionary<int, FamilyCombinationRecord> _combinations =
            (records.Combinations ?? []).ToDictionary(combination => combination.Id);
        // The unread members of combinations that stay as the file stores them, with what the reader said of each (FindFrozen).
        private Dictionary<int, string> _frozen = [];
        // The places of the forms kept as the file stores them (FamilyRecords.StoredForms), as nodes: what a type may not move for them
        // to be drawn as stored (PlaceStored).
        private readonly Dictionary<int, List<int>> _storedPlaces = [];
        // The planes the profile of a stored sweep is drawn from, which stand on its path where the profile does.
        private readonly Dictionary<int, (FamilySweepRecord Sweep, FamilyPlaneRecord Plane)> _storedProfilePlanes = records.StoredForms.Values
            .Where(form => form.Sweep != null).SelectMany(form => form.Sweep!.ProfilePlanes.Select(plane => (plane, form.Sweep!)))
            .ToDictionary(pair => pair.plane.ElementId, pair => (pair.Item2, pair.plane));
        // The curves of the sketches of those forms.
        private readonly HashSet<int> _storedLines = [];
        private IReadOnlyDictionary<int, FamilyStoredForm> _storedForms => records.StoredForms;
        // A face splitter, by the one straight line its sketch holds: a dimension or an alignment that names the splitter
        // measures that line.
        private readonly Dictionary<int, int> _splitters = [];
        // A face splitter whose sketch is one whole circle: it cuts the face of a form into regions and moves no form.
        private readonly HashSet<int> _ringSplitters = [];

        // The line of each splitter that leads to a painted piece: the axis its plane is square to, the axis it runs along and the
        // nodes of its ends (see PlaceSplitPaint).
        private readonly Dictionary<int, (int Axis, int Along, int[] Start, int[] End)> _paintLines = [];
        // The parameters that give faces of forms their material (the association of a face tag, property -1).
        private readonly HashSet<long> _faceMaterials = [];
        // The parameter that decides whether a void of a combination cuts (property "Cuts Geometry"), by the void.
        private readonly Dictionary<int, long> _voidCuts = [];
        // Lines of the profiles that run along no axis: their ends are places the joins of the profile fix.
        private HashSet<int> _slanted = [];
        // The lines of the legs of sweep paths that run along no axis and that no arc rounds (see SweepShape.Own).
        private readonly HashSet<int> _ownLegs = [];
        // The lines of those that are reference lines in a sketch no form uses (FindLeaningReferenceLines).
        private readonly HashSet<int> _leaning = [];
        // The arcs of a path that turn through any angle between a slanted leg and the next leg (see FindTangentBends), the reference
        // line each such slanted leg lies on, and the dimensions that those two relations stand for (read there, not by Relate).
        private readonly HashSet<int> _tangentArcs = [];
        private readonly HashSet<int> _hooks = [], _hookLegs = [];
        // The arcs of a path that the sketch holds at the end on the leg along an axis by an angle and joins to a slanted leg by a point
        // only (see FixedBend), with the slanted leg, the leg along the axis and the end of the slanted leg that the path starts at;
        // and the slanted legs of them, which a hook has none of.
        private readonly Dictionary<int, (FamilySketchLine Leg, FamilySketchLine Axis, int Free)> _fixedBends = [];
        private readonly HashSet<int> _fixedLegs = [];
        // The legs that run from a corner tangent to the circle of an arc (see ReadPointed), by line: the arc, its end that meets the leg and the side of the tangent.
        private readonly Dictionary<int, (int Arc, int End, int Side)> _pointed = [];
        private HashSet<int> _drawingLines = [], _drawingSketches = [];
        // The arc, its end that meets the leg, the leg, and the line the end is on with the centre (-1 where a constraint holds it tangent).
        private readonly List<(int Arc, int End, int Leg, int Line)> _hookEnds = [];
        private readonly List<(FamilySketchLine Line, int End, FamilySketchLine On)> _onSlanted = [];
        private readonly Dictionary<int, int> _collinear = [];
        private readonly HashSet<int> _tangentRead = [];
        private readonly Dictionary<int, FamilyDimensionRecord> _tangentRadius = [];
        private readonly List<Node> _nodes = [];
        private readonly Dictionary<object, int> _keys = [];
        private readonly List<Equation> _equations = [];
        private readonly HashSet<int> _heldCaps = [];
        private HashSet<int> _profileArcs = [];
        // The quarter arcs of no form that are followed (see HeldArcs), and the alignments of arcs that are related.
        private List<int> _heldArcs = [];
        private readonly HashSet<int> _relatedAlignments = [];
        private HashSet<int> _circles = [];
        // Reference lines in sketches of their own that only dimensions to planes that stay put (or to each other) touch.
        private HashSet<int> _apartSketches = [];
        private HashSet<int> _apartLines = [];
        private readonly HashSet<(int Line, int End)> _freeEnds = [];
        // The centres and radii of the arcs that stay where the file draws them.
        private readonly List<(int[] Nodes, bool AsDrawn)> _keptArcs = [];
        // The places of a ring's profile that follow the planes through its point: a kept arc does not hold them.
        private readonly List<int> _ringCarried = [];
        // What locked alignments hold on reference planes, the places of the planes that dimensions reach, and the centres of
        // arcs that are otherwise kept among what the alignments hold.
        private HashSet<int> _onPlanes = [];
        private List<int> _planeNodes = [];
        private readonly List<(int Node, int Arc)> _alignedCentres = [];
        // The ellipses the sketch does not wholly hold: the equations that put their ends on their axes, the nodes of their centres
        // and semi-axes, and of their ends.
        private readonly List<(List<int> Own, int[] Shape, int[] Ends, bool Open)> _unheldEllipses = [];
        // The arcs of a revolution held at one end whose other end no angle holds: the equations of that end, and the nodes of the
        // centre and the radius.
        private readonly List<(int[] Own, int[] Shape)> _unheldArcs = [];
        // The faces of hosts that saved lengths placed.
        private readonly List<int> _savedHostFaces = [];
        private readonly HashSet<FamilyAngularDimension> _freeAngles = [];
        // The angles of the arcs that are the whole path of a sweep, which the model reads as the variable that places their far end.
        private readonly HashSet<FamilyAngularDimension> _turnAngles = [];
        // The angles that keep a slanted line of a profile at its slope (RelateSlopes).
        private readonly HashSet<FamilyAngularDimension> _slopeAngles = [];
        // The arcs of paths that a dimension of their own keeps a quarter (MeasuredQuarter).
        private readonly List<(int Arc, FamilyAngularDimension Angle)> _quarters = [];
        // The slanted lines that hold a slope, and those a dimension along no axis measures as a whole (with that dimension): such a
        // line is a place along the dimension only where it keeps its slope across it.
        private readonly HashSet<int> _heldSlopes = [];
        // Both orders of the two sides of one line that a tangent join gives one slope (JoinStraightSides).
        private readonly HashSet<(int First, int Second)> _straightJoins = [];
        // The slanted lines whose slope a label gives in each type: they turn, so no dimension across their direction measures them.
        private readonly HashSet<int> _turningSlopes = [];
        // Lines whose slope no type may yield: strong, or weak but checked where the type is solved.
        private readonly HashSet<int> _firmSlopes = [];
        private readonly List<(int Dimension, int Line)> _measuredAcross = [];
        // Every line a dimension along no axis measures, as a whole or at an end, with that dimension.
        private readonly List<(int Dimension, int Line)> _measuredSlanted = [];
        // A whole line a dimension measures to a reference plane that is across no axis: it is parallel to that plane, which is the
        // direction the dimension has across it.
        private readonly Dictionary<int, (int Dimension, double[] Direction)> _parallelToPlane = [];
        // The planes across no axis that locked angles hold (FindFixedPlanes), and those angles.
        private readonly HashSet<int> _fixedPlanes = [];
        // The ends of the arcs of any turn of the profiles of loaded families, laid into the host (see Lay).
        private readonly List<FamilyArcEnd> _laidArcEnds = [];
        private readonly HashSet<FamilyAngularDimension> _planeAngles = [];
        private readonly HashSet<int> _turnArcs = [];
        // The direction from the centre to the middle of each arc that is the whole path of a sweep and stands there (TurnShape.Span).
        private readonly Dictionary<int, (int U, int V)> _midDirections = [];
        // The loose elements the left-out dimensions place on a plane, and the plane each is placed on.
        private readonly List<(int Element, int Plane)> _placedLoose = [];
        // The left-out dimensions that keep a connector midway between two planes, with the connector and each of the planes.
        private readonly List<(int Dimension, int Connector, int Plane)> _centred = [];
        // The segments of each angular dimension, each an angle between two things.
        private readonly ILookup<int, FamilyAngularDimension> _angles =
            (records.AngularDimensions ?? []).ToLookup(angle => angle.Id);

        private bool IsProfileArc(int id) => _profileArcs.Contains(id) || _circles.Contains(id);

        private IEnumerable<FamilyAngularDimension> Angles => records.AngularDimensions ?? [];

        private bool IsDrawn(int form) => records.UndrawnForms?.Contains(form) != true;

        // The angle that turns the frame a form of the leaning branch is solved in into the family's (see FamilyTurnedFrame).
        private double LeanOf(int form) => records.Turned is { } turned && turned.Forms.Contains(form) ? turned.Angle : 0;

        /// <summary>A copy of an edge of a cap has the id of no element (see <see cref="FamilyEdgeCopy"/>), so nothing the file keeps
        /// names one: a reference to an id that names nothing is read as a number no element has, and it must not resolve to the
        /// copy that happens to have it.</summary>
        private void CheckNoReferenceToCopy()
        {
            if (records.EdgeCopies.Count == 0 && records.SweepEdges.Count == 0 && records.SideEdges.Count == 0) return;
            foreach (var (source, reference) in FileReferences())
                if (records.EdgeCopies.ContainsKey(reference.ElementId) || records.SweepEdges.ContainsKey(reference.ElementId)
                    || records.SideEdges.ContainsKey(reference.ElementId))
                    throw Unrecognized($"reference of {Text(source)} to element {reference.ElementId}");
        }

        /// <summary>The references the records keep that the file wrote, with the element that holds each.</summary>
        private IEnumerable<(int Source, FamilyReference Reference)> FileReferences()
        {
            foreach (var dimension in records.Dimensions)
                foreach (var reference in dimension.References) yield return (dimension.Id, reference);
            foreach (var radial in records.RadialDimensions ?? []) yield return (radial.Id, radial.Arc);
            foreach (var alignment in records.ArcAlignments)
            {
                yield return (alignment.Id, alignment.First);
                yield return (alignment.Id, alignment.Second);
            }
            foreach (var angle in records.AngularDimensions ?? [])
                foreach (var reference in angle.References) yield return (angle.Id, reference);
            foreach (var host in HostReferences()) yield return host;
        }

        // What the planes that the forms and the instances of the records stand on follow, with the element that stands there.
        private IEnumerable<(int Source, FamilyReference Reference)> HostReferences()
        {
            foreach (var extrusion in records.Extrusions)
                if (extrusion.PlaneHost is { } host) yield return (extrusion.Id, host);
            foreach (var revolution in records.Revolutions ?? [])
                if (revolution.PlaneHost is { } host) yield return (revolution.Id, host);
            foreach (var sweep in records.Sweeps ?? [])
                if (sweep.PathHost is { } host) yield return (sweep.Id, host);
            foreach (var instance in records.Instances ?? [])
                if (instance.Host is { } host) yield return (instance.Id, host);
        }

        private HashSet<int>? _stoodOn;

        // The elements that a form, an instance, a text, a connector or a sketch stands on: on a work plane that follows one, whose
        // record refers to it as the plane the sketch of a line is drawn on does.
        private HashSet<int> StoodOn => _stoodOn ??= [.. HostReferences().Select(host => host.Reference.ElementId)
            .Concat(records.Texts.Select(text => text.Host).Concat(records.SketchPlanes.Values.Select(plane => plane.Host))
                .OfType<FamilyReference>().Select(host => host.ElementId))
            .Concat((records.Connectors ?? new Dictionary<int, FamilyConnectorRecord>()).Values.Select(connector => connector.Host))];

        private bool IsStoodOn(int id) => StoodOn.Contains(id);

        // Whether the dimension is an angle that is read, and every segment of it is as asked.
        private bool EverySegment(int id, Func<FamilyAngularDimension, bool> asked) => _angles[id].Any() && _angles[id].All(asked);

        /// <summary>What a check of the form <paramref name="form"/> gives, its refusal marked as the form's (see <see cref="BuildStored"/>).</summary>
        private static T Checking<T>(int form, Func<T> check)
        {
            try { return check(); }
            catch (Refused refused) when (refused.Form == null) { refused.Form = form; throw; }
        }

        public FamilyModel Build()
        {
            _frozen = FindFrozen();
            _storedLines.UnionWith(records.Lines.Where(line => records.StoredForms.Values.Any(form => form.Sketches.Contains(line.SketchId))).Select(line => line.Id));
            var unsupported = records.UnsupportedContent.ToList();
            foreach (var (_, message) in _frozen) unsupported.Remove(message);
            if (unsupported.Count > 0)
                throw Unsupported(string.Join(", ", unsupported.Distinct()));
            CheckNoReferenceToCopy();
            FindTangentHeldEnds();
            foreach (var instance in _instances.Values.Where(instance => instance.Shown)) CheckInstance(instance);
            foreach (var text in records.Texts) CheckText(text);
            CheckArrays();
            CheckRadialArrays();
            foreach (var splitter in records.Referrers.Where(r => r is { ClassName: "FaceSplitter", Field: "FaceSplitter.m_sketchId" }))
                if (_lines.Values.Where(line => line.SketchId == splitter.TargetId).ToList() is [{ IsStraight: true } only])
                    _splitters.TryAdd(splitter.RecordId, only.Id);
                else if (_lines.Values.Where(line => line.SketchId == splitter.TargetId).ToList() is [{ Arc: not null } ring]
                    && Enumerable.Range(0, 3).All(i => Math.Abs(ring.Start[i] - ring.End[i]) <= Tolerance))
                    _ringSplitters.Add(splitter.RecordId);
            // A splitter cuts a face into regions: a mark that paints a face may paint one of them.
            if ((_splitters.Count > 0 || _ringSplitters.Count > 0) && records.HasPaint && !records.PaintIsDead) ReadSplitPaint();
            var axes =_extrusions.Values.ToDictionary(extrusion => extrusion.Id, extrusion => Checking(extrusion.Id, () => CheckProfile(extrusion)));
            foreach (var blendPath in _extrusions.Values.Select(extrusion => extrusion.Blend?.Swept).OfType<FamilySweptPath>())
            {
                _blendStands.UnionWith(blendPath.Stands);
                foreach (var plane in blendPath.Planes)
                    if (AxisOf(plane.Normal) is not int across || Direction(_lines[blendPath.LineId]) is not int along || across == along
                        || plane.Origin.Length != 3 || !(Math.Abs(plane.Origin[across] - _lines[blendPath.LineId].Start[across]) <= Tolerance)
                        || !_blendPlanes.TryAdd(plane.ElementId, (blendPath.LineId, across)))
                        throw Unsupported($"profile plane {plane.ElementId} of a blendPath blend");
            }
            SplitRings();
            var turns = _revolutions.Values.ToDictionary(revolution => revolution.Id, revolution => Checking(revolution.Id, () => CheckRevolution(revolution)));
            foreach (var instance in _instances.Values.Where(instance => instance.Shown)) FindStand(instance, turns);
            FindSpins();
            foreach (var sweep in _sweeps.Values)
            {
                _shapes.Add(sweep.Id, Checking(sweep.Id, () => CheckSweep(sweep)));
                foreach (int leg in _shapes[sweep.Id].Own) _ownLegs.Add(sweep.Path[_shapes[sweep.Id].Legs[leg]].LineId);
            }
            // Where a path stands cannot come from a plane that the path itself places.
            foreach (var sweep in _sweeps.Values)
                if (sweep.PathHost is { } host && _profilePlanes.ContainsKey(host.ElementId)) throw Unsupported($"sketch plane of {sweep.Id}");
            CheckCombinations();
            CheckImports();
            _slanted = _extrusions.Values.SelectMany(Curves).Concat(_revolutions.Values.SelectMany(Curves))
                .Concat(_sweeps.Values.SelectMany(Curves)).Where(line => line.Arc == null && line.Ellipse == null && Direction(line) == null)
                .Select(line => line.Id).ToHashSet();
            // An arc of the path of a sweep holds its ends where they join, as an arc of a profile does.
            var arcs = _extrusions.Values.SelectMany(Curves).Concat(_revolutions.Values.SelectMany(Curves))
                .Concat(_sweeps.Values.SelectMany(Curves)).Concat(_sweeps.Values.SelectMany(PathCurves)).Concat(_rings.Values.Select(ring => ring.Circle))
                .Where(line => line.Arc != null).DistinctBy(line => line.Id).ToList();
            // So does an ellipse.
            FindApart();
            FindDraggedSketches();
            FindTangentBends();
            // A drawing is read beside a hook only: in a profile family such a sketch is the outline itself, and a family with a hook,
            // which is of a sweep, is none.
            if (_hookLegs.Count == 0 && _drawingSketches.Where(IsTangentDrawing).ToList() is [_, ..] tangent)
                throw Unrecognized($"{TangentJoin} of sketch {tangent.Min()}");
            _heldArcs = [.. HeldArcs(arcs)];
            _profileArcs = arcs.Select(line => line.Id).Concat(_ellipses).Concat(_heldArcs).ToHashSet();
            // What the sketch holds of a closed circle (its radius, its centre) holds the halves the profile has of it.
            _circles = arcs.Select(line => line.CircleId).OfType<int>().ToHashSet();

            FindFreeEnds();
            FindLooseAngles();
            HoldAngles();
            FindFixedPlanes();
            FindElbowLegs();
            FindOutletLegs();
            _outletLegsFound = true;
            foreach (var instance in _instances.Values.Where(instance => instance.Shown)) CheckInstance(instance);
            var blendSides = FindBlendSides(axes);
            var read = records.Dimensions
                .Where(dimension => !dimension.References.Any(reference => _apartLines.Contains(reference.ElementId) || _inertLines.Contains(reference.ElementId))
                    && !_tangentRead.Contains(dimension.Id) && !_outletRead.Contains(dimension.Id) && !OnFreeEnd(dimension) && !OnControlIcon(dimension)
                    && !OnlyPlacesLooseElement(dimension) && !OnlySpacesUnseen(dimension) && !OnlyFollowsHidden(dimension) && !OnlyDragsRegion(dimension) && !OnlyShowsInStoredProfile(dimension)
                    && !blendSides.Any(side => side.Dimension.Id == dimension.Id) && !IsThickness(dimension)).ToList();
            if (records.UndrawnForms is { Count: > 0 })
            {
                var unreadPlanes = UndrawnProfilePlanes();
                if (unreadPlanes.Count > 0)
                {
                    var unreadHolds = new UnreadProfileHolds(records, unreadPlanes);
                    var left = new List<FamilyDimensionRecord>(read.Count);
                    foreach (var dimension in read)
                    {
                        // Only a dimension that names an unread plane can be left out: the rest stay as they are, unlooked at.
                        if (NamesPlane(dimension, unreadPlanes)) left.AddRange(LeaveOutDrivenProfileDistances(dimension, unreadPlanes, unreadHolds));
                        else left.Add(dimension);
                    }
                    read = left;
                }
                read = LeaveOutInsideUnreadProfiles(read, unreadPlanes);
            }
            FindLeaningReferenceLines(read);
            var dimensions = read.Select(dimension => (Record: dimension, Nodes: Measured(dimension))).ToList();
            Join();
            _onPlanes = dimensions.Where(d => d.Record is { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag] }
                    && d.Record.References.Any(reference => _planes.ContainsKey(reference.ElementId)))
                .SelectMany(d => d.Nodes).Select(Root).ToHashSet();
            _planeNodes = dimensions.SelectMany(d => d.Record.References.Zip(d.Nodes))
                .Where(measured => _planes.ContainsKey(measured.First.ElementId)).Select(measured => measured.Second).ToList();
            RelateArcs(axes, turns);
            RelateAlignedArcs();
            // A sweep profile has no solved station along its path, nor a blend top a separate sketch plane.
            foreach (var (sketch, axis) in _sweeps.Values.Select(s => (s.ProfileSketchId, _shapes[s.Id].Along))
                         .Concat(_extrusions.Values.Where(e => e.Blend is { Swept: null }).Select(e => (e.Blend!.TopSketchId, axes[e.Id]))))
                if (_keys.TryGetValue(("arc plane", sketch, axis), out int plane)
                    && dimensions.Any(d => d.Nodes.Any(node => Root(node) == Root(plane))))
                    throw Unsupported($"sketch plane of {sketch}");
            RelateSlopes();
            foreach (var (measuring, across) in _measuredAcross.Where(measured => !_heldSlopes.Contains(measured.Line)))
                throw Unsupported($"slanted dimension {Text(measuring)} measured to line {across}");
            // A dimension along no axis keeps the direction the file drew it with. A side whose slope a label gives turns in the
            // types, and that direction then stands to it as no Revit run showed: measured to the side, to an end of it or along
            // it, the dimension is not read.
            foreach (var (measuring, turning) in _measuredSlanted.Where(measured => _turningSlopes.Contains(measured.Line)))
                throw Unsupported($"slanted dimension {Text(measuring)} measured to line {turning}");
            var referencedLines = records.Dimensions.SelectMany(d => d.References)
                .Select(r => _splitters.GetValueOrDefault(r.ElementId, r.ElementId))
                .Where(id => _lines.ContainsKey(id) && !_apartLines.Contains(id) && !_inertLines.Contains(id)).ToHashSet();
            var modelLines = _extrusions.Values
                .SelectMany(e => e.Loops.SelectMany(loop => loop).Select(key => e.ProfileCurves[key].LineId))
                .Concat(_revolutions.Values.SelectMany(r => r.Loops.SelectMany(loop => loop.Select(c => c.LineId)).Append(r.AxisLineId)))
                .Concat(_sweeps.Values.SelectMany(s => s.Loops.SelectMany(loop => loop).Concat(s.Path).Select(c => c.LineId)))
                .Concat(_storedLines)
                .Concat(referencedLines).Concat(_leaning).Concat(_circles).Concat(_heldArcs).ToHashSet();
            CheckConstraints(modelLines);
            CheckAssociations(modelLines);
            HoldGroups();
            CheckReferrers(modelLines);

            PlaceHostFaces(dimensions);
            foreach (var (record, nodes) in dimensions) Relate(record, nodes);
            PlaceSpinOrigins();
            foreach (var ring in _rings.Values) HoldRing(ring);
            RelateRadii();
            RelateQuarterAngles();
            CheckRadialTurns();
            // What no relation holds of an instance stands where the file left it.
            var origins = _instances.Values.Where(instance => instance.Shown).Concat(records.Texts).ToDictionary(instance => instance.Id,
                instance => Enumerable.Range(0, 3).Select(axis => OriginNode(instance, axis)).ToArray());
            var caps = _extrusions.Values.ToDictionary(e => e.Id, e => PlaceCaps(e, axes[e.Id]));
            foreach (var side in blendSides) HoldOnBlendSide(side);
            var vertices = _extrusions.Values.ToDictionary(e => e.Id, e => Vertices(e, axes[e.Id]));
            var placed = _revolutions.Values.ToDictionary(r => r.Id, r => PlaceRevolution(r, turns[r.Id]));
            var swept = _sweeps.Values.ToDictionary(s => s.Id, PlaceSweep);
            foreach (var (id, sweep) in swept) Carry(_sweeps[id], sweep);
            PlaceStored();
            foreach (var ring in _rings.Values) CarryRing(ring, placed[ring.Sweep.Id].Corners);
            PlaceSplitPaint();
            HoldUnplacedSlidPoints();
            var related = _equations.Where(equation => !_spacings.Contains(equation.Source))
                .SelectMany(equation => equation.Terms.Select(term => Root(term.Node))).ToHashSet();
            var spaced = _equations.Where(equation => _spacings.Contains(equation.Source))
                .SelectMany(equation => equation.Terms.Select(term => Root(term.Node))).ToHashSet();
            // So does what a stay holds that no relation places: an unlocked alignment leaves its sides where they are.
            foreach (int node in origins.Values.SelectMany(origin => origin).Concat(_stays.SelectMany(stay => stay.Nodes)).Select(Root)
                         .Where(node => !related.Contains(node) && !spaced.Contains(node)))
                _nodes[node].Anchored = true;
            // Two members of an array that something else places space it between them. Where fewer do, the first member and
            // the one the array holds, its second or its last, make up the two, in that order, as anchored below.
            var spreading = new List<(int Node, FamilyArrayRecord Array, int Axis)>();
            foreach (var array in _arrayGroups.Values.Select(member => member.Array).Distinct())
                for (int axis = 0; axis < 3; axis++)
                {
                    var members = array.Groups.Select(group => Root(origins[_arrayGroups[group].Instance.Id][axis])).ToList();
                    int missing = 2 - members.Count(related.Contains);
                    foreach (int index in new[] { 0, array.LastHeld ? members.Count - 1 : 1 }
                                 .Where(index => !related.Contains(members[index])).Take(Math.Max(0, missing)))
                        spreading.Add((members[index], array, axis));
                }
            // What only places forms no type draws needs no anchor: where those go matters only through what is tied to them.
            IEnumerable<T> Seen<T>(Dictionary<int, T> forms) => forms.Where(form => IsDrawn(form.Key)).Select(form => form.Value);
            Anchor(Seen(vertices).SelectMany(loops => loops.SelectMany(loop => loop.SelectMany(v => v)))
                .Where(node => node >= 0).Concat(Seen(caps).SelectMany(pair => new[] { pair.Low, pair.High }))
                .Concat(Seen(placed).SelectMany(p => p.Corners.SelectMany(loop => loop.SelectMany(v => v)).Append(p.Plane).Append(p.AxisPosition)
                    .Append(p.AxisAlong).Where(node => node >= 0)))
                .Concat(_openCorners.Where(corner => IsDrawn(corner.Revolution)).SelectMany(corner => corner.Stop.Concat(corner.Start)).Where(node => node >= 0))
                .Concat(_storedPlaces.Values.SelectMany(places => places))
                .Concat(_paintLines.Values.SelectMany(line => line.Start.Concat(line.End)))
                .Concat(Seen(swept).SelectMany(s => s.Path.Concat(s.Loops.SelectMany(loop => loop))
                    .Concat(s.Gaps.SelectMany(gap => new[] { gap.First, gap.Second })).SelectMany(v => v)).Where(node => node >= 0))
                .Concat(origins.Values.SelectMany(origin => origin)));
            // The axis a revolution turns about that no relation names (only a horizontal or vertical constraint holds the line it is
            // drawn as) is where the file draws it in every type: nothing the type gives reaches it.
            foreach (var (id, drawn) in placed.Where(pair => IsDrawn(pair.Key) && !_rings.ContainsKey(pair.Key)))
            {
                int axis = Root(drawn.AxisPosition);
                if (_nodes[axis].Anchored || related.Contains(axis) || spaced.Contains(axis)) continue;
                _nodes[axis].Anchored = true;
                _stays.Add(([axis], id, false));
            }
            // After what holds each group is found: a kept arc is no place that the rest of its family can hang from.
            var carriedByRings = _ringCarried.Select(Root).ToHashSet();
            KeepArcs(carriedByRings);
            // A coordinate of a corner of a drawn sweep profile across the plane of its path that no equation has, that nothing
            // holds already and that is no end of an arc, which its circle ties, stands where the file left it. Whether Revit carries
            // it with the plane of the path or with the rest of the profile is not known, so a type that moves either across that
            // plane is refused.
            var arcEnds = _arcEnds.SelectMany(end => new[] { Root(end.U), Root(end.V) }).ToHashSet();
            var profiles = swept.Where(pair => IsDrawn(pair.Key)).Select(pair => (pair.Key, Normal: _shapes[pair.Key].Normal,
                    Path: Root(Slot(_lines[_sweeps[pair.Key].Path[0].LineId], 0, _shapes[pair.Key].Normal)),
                    Loops: pair.Value.Loops.AsEnumerable()))
                .Concat(_rings.Values.Where(ring => IsDrawn(ring.Sweep.Id)).Select(ring => (ring.Sweep.Id, ring.Normal, Path: RingPlane(ring),
                    Loops: placed[ring.Sweep.Id].Corners.AsEnumerable())));
            foreach (var (id, normal, pathNode, profileLoops) in profiles)
            {
                var across = profileLoops.SelectMany(loop => loop.Select(corner => corner[normal])).Where(node => node >= 0)
                    .Select(Root).Append(pathNode).Distinct().ToList();
                var loose = across.Where(node => node != pathNode && !_nodes[node].Anchored && !related.Contains(node)
                    && !spaced.Contains(node) && !arcEnds.Contains(node)).ToList();
                if (loose.Count == 0) continue;
                foreach (int node in loose) _nodes[node].Anchored = true;
                _stays.Add((across, id, false));
            }
            KeepPathsOnProfiles(profiles);
            // The two ends of an arc of a sweep profile and its angle at one of them give a circle of another radius when they move
            // apart. Revit was not seen to do that to such an arc: unless something else gives the radius, a type that changes it is
            // refused.
            KeepRadii(_halfHeldArcs);
            KeepUnheldEllipses();
            KeepFreeAxisEnds();
            KeepUnheldArcs();
            KeepUnplacedCentres();
            CheckTangentBends();
            // So is a member of an array that makes up the two it is spread from (see spreading): it stands where the file left
            // it. Whether Revit keeps that place or the spacing when the other moves is not known, so a type that moves the
            // members along the axis is refused.
            foreach (var (node, array, axis) in spreading)
            {
                _nodes[Root(node)].Anchored = true;
                var members = array.Groups.Select(group => Root(origins[_arrayGroups[group].Instance.Id][axis])).ToList();
                if (!_stays.Any(stay => stay.Oldest == array.Id && stay.Nodes.SequenceEqual(members))) _stays.Add((members, array.Id, false));
            }
            // An unlocked dimension that meets the one place such a line has for both its ends has to be met: Revit may turn the line.
            var free = FreeLines();
            var met = free.SelectMany(line => line.Places).ToHashSet();
            foreach (var shown in _shown.Where(equation => equation.Terms.Any(term => met.Contains(Root(term.Node)))))
                if (_equations.FindIndex(equation => ReferenceEquals(equation, shown)) is >= 0 and var at)
                    _equations[at] = shown with { MustHold = true };
            // Such a line is a line that may turn where it has a place for each end: the wish to stay level is the weakest relation.
            foreach (var (line, across, places) in free)
            {
                if (turning != null && turning.ContainsKey(line.Id) && places[0] != places[1])
                    _equations.Add(new([(places[1], 1), (places[0], -1)], null, 1, 0, line.Id, true, IsLevel: true));
                else if (turning == null && !NamedByConstraint(line) && _shown.Any(equation => equation.Terms.Any(term => places.Contains(Root(term.Node)))))
                    MeetingLines[line.Id] = across;
            }
            KeepBareProfiles(vertices);
            var model = Assemble(axes, caps, vertices, turns, placed, swept, origins);
            // A coordinate of a corner of a drawn path that no relation names stands where the file draws it, as a loose coordinate of
            // a profile does; only where the model would not be determined without it, and whatever the relations place is left as it was.
            if (Undetermined(KeepLooseEllipses(model)))
            {
                var named = _equations.SelectMany(equation => equation.Terms.Select(term => Root(term.Node))).ToHashSet();
                var arcPlaces = _arcEnds.SelectMany(end => new[] { Root(end.U), Root(end.V) }).ToHashSet();
                foreach (var (id, drawn) in swept.Where(pair => IsDrawn(pair.Key)))
                {
                    var loosePath = drawn.Path.SelectMany(corner => corner).Where(node => node >= 0).Select(Root).Distinct()
                        .Where(node => !_nodes[node].Anchored && !named.Contains(node) && !arcPlaces.Contains(node)).ToList();
                    if (loosePath.Count == 0) continue;
                    foreach (int node in loosePath) _nodes[node].Anchored = true;
                    _stays.Add((loosePath, id, false));
                }
                model = Assemble(axes, caps, vertices, turns, placed, swept, origins);
            }
            // Only a model that would not be determined keeps the shapes of its loose arcs: whatever the relations place
            // without that, they place as before. It does not depend on the values.
            if (_looseArcs.Count > 0 && !records.LinesAreShape && Undetermined(KeepLooseEllipses(model)))
            {
                KeepShapes(_looseArcs);
                model = Assemble(axes, caps, vertices, turns, placed, swept, origins);
            }
            // So does an arc of a sweep profile or of a revolution that the sketch holds at one end only, where nothing else gives it a
            // shape: Revit 2022 moved such an arc with both its ends in the types it was seen in.
            // One of a revolution keeps its radius for that only: where the relations place both its ends, they give it as before.
            if (_halfHeldArcs.Count + _halfHeldTurned.Count > 0 && Undetermined(KeepLooseEllipses(model)))
            {
                KeepRadii(_halfHeldTurned);
                KeepShapes([.. _halfHeldArcs, .. _halfHeldTurned]);
                model = Assemble(axes, caps, vertices, turns, placed, swept, origins);
            }
            CheckGuides(model);
            return KeepLooseEllipses(CheckUnheldEnds(model));
        }

        // A slope ties the run of a line along one axis to its run along another, which leaves each axis free to move as a
        // whole: it ties the two ends along each axis, not the axes. A place along a direction that is along no axis ties the
        // places of no two axes either: it settles one of its three coordinates when it finds the others settled.
        private static IEnumerable<IEnumerable<(int Node, double Coefficient)>> Parts(Equation equation) =>
            equation.IsSlope ? [equation.Terms.Take(2), equation.Terms.Skip(2)]
            : equation.IsMixed ? equation.Terms.Select(term => (IEnumerable<(int Node, double Coefficient)>)new[] { term })
            : [equation.Terms];

        // A profile is drawn about its path, but nothing here moves a place of it with the path unless a relation does: one that
        // the relations tie only to other places of the profile (the circle its arcs make, say) stands where the file left it while
        // the path goes, a shape Revit was not seen to make. So a type that moves the path across such a place is refused. A place
        // tied to what lies outside the profile stands where that puts it. The one exception Revit was seen to make is a circle
        // centred on the path of a sweep whose places nothing outside holds: it went with the path across the path's plane. That was
        // measured of the family that is read, not of one loaded into it.
        private void KeepPathsOnProfiles(IEnumerable<(int Sweep, int Normal, int PathNode, IEnumerable<int[][]> Loops)> profiles)
        {
            var parent = new Dictionary<int, int>();
            int Find(int node) => FindGroup(parent, Root(node));
            void Join(int first, int second) => parent[Find(first)] = Find(second);
            // An unlocked alignment ties nothing: nothing shows that it keeps a place of the profile where it is while the path goes.
            foreach (var part in _equations.SelectMany(Parts))
            {
                var places = part.Select(term => Root(term.Node)).Where(node => !_nodes[node].Length).ToList();
                foreach (int node in places) Join(node, places[0]);
            }
            foreach (var end in _arcEnds)
            {
                Join(end.U, end.CentreU);
                Join(end.V, end.CentreV);
            }
            foreach (var (id, normal, pathNode, loops) in profiles.ToList())
            {
                int sketch = _sweeps.TryGetValue(id, out var sweep) ? sweep.ProfileSketchId : _rings[id].Sweep.ProfileSketchId;
                var own = _lines.Values.Where(line => line.SketchId == sketch)
                    .SelectMany(line => new[] { line.Id, line.CircleId ?? line.Id, line.Member ?? line.Id }).Append(sketch).ToHashSet();
                var outside = Enumerable.Range(0, _nodes.Count).Where(node => Root(node) == node
                    && (_nodes[node].Elements.Count == 0 ? _nodes[node].Anchored : !_nodes[node].Elements.All(own.Contains)))
                    .Select(Find).ToHashSet();
                // Across the plane of the path, and also across the segment the profile stands on, or along the radius of a ring.
                var across = new List<(int Axis, int Path)> { (normal, pathNode) };
                if (sweep != null && sweep.Loaded == null)
                {
                    int side = 3 - normal - _shapes[id].Along;
                    across.Add((side, OnPath(sweep, side)));
                }
                else if (_rings.TryGetValue(id, out var ring))
                    across.Add((ring.Out, OnRingPlane(ring, ring.Sweep.ProfilePlanes.First(plane => AxisOf(plane.Normal) == ring.Out), ring.Out, id)));
                foreach (var (axis, path) in across)
                {
                    var places = loops.SelectMany(loop => loop).Select(corner => corner[axis]).Where(node => node >= 0).ToList();
                    var untied = places.Select(Find).Where(group => !outside.Contains(group)).Distinct().ToList();
                    if (untied.Count == 0) continue;
                    // Only where the whole profile goes: nothing shows what a part of it does beside a part that something holds.
                    if (axis == normal && !records.IsLoadedFamily && sweep is { Loaded: null } && places.All(node => !outside.Contains(Find(node)))
                        && CentresOnPath(untied, path, axis, sweep.ProfileSketchId) is { } centres)
                    {
                        _stays.RemoveAll(stay => stay.Nodes.All(node => untied.Contains(Find(node))));
                        foreach (int node in Enumerable.Range(0, _nodes.Count).Where(node => Root(node) == node && untied.Contains(Find(node))))
                            _nodes[node].Anchored = false;
                        foreach (int centre in centres)
                            _equations.Add(new([(centre, 1), (path, -1)], null, 1, 0, id, false));
                    }
                    else
                    {
                        // Only the place of the profile is held: the bends of the path move with their own radii, and a radius
                        // matters here only where it moves that place, which the solver checks.
                        var station = new List<int> { Root(path) };
                        _stays.Add((station, id, false));
                        _stationStays.Add(station);
                    }
                }
            }

            // The centre of a full circle of each group that stands on the path, or null where a group has none: no arc was measured.
            List<int>? CentresOnPath(List<int> groups, int path, int axis, int sketch)
            {
                var centres = _lines.Values.Where(line => line.SketchId == sketch && line.Arc != null && line.CircleId != null && !line.Pinned)
                    .Select(line => _keys.GetValueOrDefault(("centre", line.CircleId!.Value, axis), -1)).Where(node => node >= 0).Select(Root)
                    .Where(node => Math.Abs(_nodes[node].Stored - _nodes[Root(path)].Stored) <= Tolerance).ToList();
                var found = groups.Select(group => centres.FirstOrDefault(node => Find(node) == group, -1)).ToList();
                return found.Contains(-1) ? null : found;
            }
        }

        /// <summary>A locked alignment of a whole straight line of a form's sketch to a side face of a swept blend: the line is held in
        /// the plane of the face. The face runs between two straight profile lines along the normal of the sketch, so the plane cuts
        /// the sketch plane in the line through the points where those two lines cross it, the bottom one at the start profile and
        /// the top one at the end one. Each point is its coordinate along the axis of the blend (the place of its profile) and along
        /// the third axis (<paramref name="Level"/>, of the line).</summary>
        private sealed record BlendSide(FamilyDimensionRecord Dimension, FamilySketchLine Line, int Across, int Level,
            int BottomAcross, int BottomLevel, int TopAcross, int TopLevel);

        /// <summary>The side face of a swept blend a reference names, as the profile curve of its bottom and the extrusion.</summary>
        private (FamilyExtrusionRecord Blend, int Key)? SweptBlendSide(FamilyReference reference)
        {
            int id = reference.ElementId, tag = reference.GeometryTag;
            if (_combinations.TryGetValue(id, out var combination))
            {
                if (combination.Faces?.GetValueOrDefault(tag) is not { } origin || !combination.Members.Contains(origin.Member)) return null;
                (id, tag) = (origin.Member, origin.Tag);
            }
            return reference.SubTag == -1 && _extrusions.TryGetValue(id, out var blend) && blend.Blend?.Swept != null
                && blend.FaceHistory.TryGetValue(tag, out var face) && face is [3, var key and >= 0] ? (blend, key) : null;
        }

        private List<BlendSide> FindBlendSides(Dictionary<int, int> axes)
        {
            var sides = new List<BlendSide>();
            foreach (var dimension in records.Dimensions)
            {
                if (!dimension.IsAlignment || dimension.References.Count != 2 || dimension.SegmentFlags is not [FamilyRules.LockedSegmentFlag]
                    || !dimension.HasKnownFlags || dimension.ParameterIds is not [-1])
                    continue;
                int named = SweptBlendSide(dimension.References[0]) != null ? 0 : SweptBlendSide(dimension.References[1]) != null ? 1 : -1;
                if (named < 0) continue;
                var (blend, key) = SweptBlendSide(dimension.References[named])!.Value;
                string what = $"alignment {Text(dimension.Id)} to a side of a swept blend";
                var reference = dimension.References[1 - named];
                if (!IsWholeLine(reference) || _lines[reference.ElementId] is not { } line || !FormSketches().Contains(line.SketchId)
                    || LineSketchNormal(line.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal)
                    throw Unsupported(what);
                int across = axes[blend.Id], level = 3 - across - normal;
                int at = blend.Loops.Count == 2 ? blend.Loops[0].ToList().IndexOf(key) : -1;
                // The sides of a blend whose corners are joined by pairs have no curve of the other profile to lean on.
                if (normal == across || at < 0 || blend.Blend!.Steps != null || blend.Loops[1].Count != blend.Loops[0].Count
                    || !blend.ProfileCurves.TryGetValue(key, out var bottomCurve) || !blend.ProfileCurves.TryGetValue(blend.Loops[1][at], out var topCurve)
                    || !_lines.TryGetValue(bottomCurve.LineId, out var bottom) || !_lines.TryGetValue(topCurve.LineId, out var top))
                    throw Unsupported(what);
                // The two edges of the face are straight, along the normal of the sketch, which makes the face flat.
                if (!bottom.IsStraight || !top.IsStraight || Direction(bottom) != normal || Direction(top) != normal) throw Unsupported(what);
                sides.Add(new BlendSide(dimension, line, across, level, Cap(blend, false), Slot(bottom, -1, level), Cap(blend, true), Slot(top, -1, level)));
            }
            return sides;
        }

        /// <summary>Whether two coordinates are one place: tied by locked alignments (or equal to each other), whatever else they are.</summary>
        private bool Same(int first, int second)
        {
            var seen = new HashSet<int> { Root(first) };
            var queue = new Queue<int>(seen);
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                if (node == Root(second)) return true;
                foreach (var equation in _equations)
                    if (!equation.IsWeak && !equation.IsAssumed && equation.Parameter == null && equation.Sign == 1 && Math.Abs(equation.Constant) <= 1e-9
                        && equation.Terms is [var one, var other] && Math.Abs(one.Coefficient + other.Coefficient) <= 1e-12 && Math.Abs(Math.Abs(one.Coefficient) - 1) <= 1e-12)
                    {
                        int a = Root(one.Node), b = Root(other.Node);
                        if (a == node && seen.Add(b)) queue.Enqueue(b);
                        else if (b == node && seen.Add(a)) queue.Enqueue(a);
                    }
            }
            return false;
        }

        /// <summary>Each end of the line lies in the plane of the face, which cuts the sketch plane in the line through the two points
        /// (<see cref="BlendSide"/>). An end that is one of the two points is there already. An end that shares a coordinate with
        /// one point shares the other one with it as long as the two points differ in that coordinate; where they do not, the end is
        /// free along the line and the type is refused (<c>Apart</c>). An end placed any other way is not read.</summary>
        private void HoldOnBlendSide(BlendSide side)
        {
            string what = $"alignment {Text(side.Dimension.Id)} to a side of a swept blend";
            double Stored(int node) => _nodes[Root(node)].Stored;
            double[] first = [Stored(side.BottomAcross), Stored(side.BottomLevel)], second = [Stored(side.TopAcross), Stored(side.TopLevel)];
            double gap = Math.Sqrt(Math.Pow(second[0] - first[0], 2) + Math.Pow(second[1] - first[1], 2));
            for (int end = 0; end < 2; end++)
            {
                int across = Slot(side.Line, end, side.Across), level = Slot(side.Line, end, side.Level);
                // The saved end lies in the plane of the face.
                double off = ((Stored(across) - first[0]) * (second[1] - first[1]) - (Stored(level) - first[1]) * (second[0] - first[0])) / gap;
                if (!(gap > Tolerance) || !(Math.Abs(off) <= Tolerance)) throw Unsupported(what);
                bool Is(int a, int b, int c, int d) => Same(across, a) && Same(level, b) || Same(across, c) && Same(level, d);
                if (Is(side.BottomAcross, side.BottomLevel, side.TopAcross, side.TopLevel)) continue;
                var (other, mine, apart) = Same(level, side.BottomLevel) ? (side.BottomAcross, across, (side.BottomLevel, side.TopLevel))
                    : Same(level, side.TopLevel) ? (side.TopAcross, across, (side.BottomLevel, side.TopLevel))
                    : Same(across, side.BottomAcross) ? (side.BottomLevel, level, (side.BottomAcross, side.TopAcross))
                    : Same(across, side.TopAcross) ? (side.TopLevel, level, (side.BottomAcross, side.TopAcross))
                    : throw Unsupported(what);
                _equations.Add(new([(mine, 1), (other, -1)], null, 1, 0, side.Dimension.Id, false));
                _apart.Add((apart.Item1, apart.Item2, side.Dimension.Id));
            }
        }

        /// <summary>An arc of a path between a slanted leg and the next leg is tangent to both (one constraint at each end). The slanted
        /// leg lies on a reference line (a locked alignment of the two whole lines) that the planes and lines of the family place, which
        /// is where the corner of the legs is; the radius of the arc is the distance from the centre to that line, which a dimension
        /// between the two measures. Anything of that shape the file does not say outright is not read.</summary>
        private void FindTangentBends()
        {
            foreach (var sweep in _sweeps.Values)
            {
                var shape = _shapes[sweep.Id];
                foreach (int index in shape.Tangent)
                {
                    var arc = _lines[sweep.Path[index].LineId];
                    _tangentArcs.Add(arc.Id);
                    if (FixedBend(sweep, index, shape.Normal) is { } fixedBend)
                    {
                        // An arc two sweeps share is read as the first one read it, as below.
                        if (_fixedBends.TryGetValue(arc.Id, out var same))
                        {
                            if (same != fixedBend) throw Unsupported($"curve {arc.Id} of two sweeps");
                            continue;
                        }
                        // Nothing else holds this arc: it follows the rest as the file draws it (see HoldFixedBend).
                        _fixedBends.Add(arc.Id, fixedBend);
                        _fixedLegs.Add(fixedBend.Leg.Id);
                        _hookLegs.Add(fixedBend.Leg.Id);
                        _slanted.Add(fixedBend.Leg.Id);
                        _collinear[fixedBend.Leg.Id] = fixedBend.Leg.Id;
                        continue;
                    }
                    if (ReadTurned(sweep, index, shape.Normal) is { } turned)
                    {
                        // An arc two sweeps share is read as the first one read it: the same bend, or the family is not read.
                        if (_turned.TryGetValue(arc.Id, out var shared))
                        {
                            if (shared != turned) throw Unsupported($"curve {arc.Id} of two sweeps");
                            continue;
                        }
                        _turned.Add(arc.Id, turned);
                        _slanted.Add(turned.Leg.Id);
                        _collinear[turned.Leg.Id] = turned.Leg.Id;
                        _turnedLegs.Add(turned.Leg.Id);
                        _turningSlopes.Add(turned.Leg.Id);
                        _spanAngles.Add(turned.Angle);
                        ReadTurnedLength(turned.Leg);
                        ReadTurnedSlope(turned);
                        if (turned.Line is { } press) ReadPressSketch(turned.Leg, press);
                        continue;
                    }
                    bool both = Direction(_lines[sweep.Path[index - 1].LineId]) == null && Direction(_lines[sweep.Path[index + 1].LineId]) == null;
                    if (both) throw Unsupported($"curve {arc.Id} between two slanted legs");
                    foreach (int neighbour in new[] { index - 1, index + 1 })
                    {
                        var leg = _lines[sweep.Path[neighbour].LineId];
                        if (Direction(leg) != null) continue;
                        var alignments = records.Dimensions.Where(d => d.IsAlignment && d.References.Count == 2
                            && d.References.Contains(new(leg.Id, 0, -1))).ToList();
                        bool pointed = shape.Pointed.Any(index => shape.Legs[index] == neighbour);
                        if (alignments.Count == 0 || !alignments.Any(a => a.References.Any(r => r.ElementId != leg.Id && _lines.TryGetValue(r.ElementId, out var other)
                                && other.IsStraight && r is { GeometryTag: 0, SubTag: -1 })))
                        {
                            if (pointed) ReadPointed(arc, leg, shape.Normal);
                            else ReadHook(arc, leg, shape.Normal);
                            continue;
                        }
                        // A leg that no line holds is the one the arc and the corner at its start give; a line besides would hold it twice.
                        if (pointed) throw Unsupported($"curve {leg.Id} lies on no line");
                        if (alignments is not [var alignment]) throw Unsupported($"curve {leg.Id} lies on no line");
                        if (!alignment.HasKnownFlags) throw Unrecognized($"flags {alignment.Flags} of dimension {Text(alignment.Id)}");
                        if (!KnownSegments(alignment)) throw Unrecognized($"segments of dimension {Text(alignment.Id)}");
                        if (alignment.SegmentFlags is not [FamilyRules.LockedSegmentFlag]) throw Unsupported($"curve {leg.Id} lies on no line");
                        int other = alignment.References.First(reference => reference.ElementId != leg.Id).ElementId;
                        if (!_lines.TryGetValue(other, out var onLine) || !onLine.IsStraight || onLine.SketchId == leg.SketchId
                            || !Slants(onLine, shape.Normal) || _apartLines.Contains(other)
                            || !(Math.Abs(onLine.Start[shape.Normal] - sweep.PathOrigin[shape.Normal]) <= Tolerance))
                            throw Unsupported($"curve {leg.Id} lies on no line");
                        // At the saved type the leg is a part of that line.
                        double[] along = [.. Enumerable.Range(0, 3).Select(c => onLine.End[c] - onLine.Start[c])];
                        int u = (shape.Normal + 1) % 3, v = (shape.Normal + 2) % 3;
                        foreach (var end in new[] { leg.Start, leg.End })
                        {
                            double[] off = [.. Enumerable.Range(0, 3).Select(c => end[c] - onLine.Start[c])];
                            double cross = (along[u] * off[v] - along[v] * off[u]) / Math.Sqrt(along[u] * along[u] + along[v] * along[v]);
                            if (!(Math.Abs(cross) <= Tolerance)) throw Unsupported($"curve {leg.Id} lies on no line");
                        }
                        // Where the arc is tangent to the line is the foot of the perpendicular from its centre, a radius away: the
                        // arc as saved stops there, and the type's radius then moves the legs along the line without leaving it.
                        double[] centre = arc.Arc!.Center;
                        double at = ((centre[u] - onLine.Start[u]) * along[u] + (centre[v] - onLine.Start[v]) * along[v])
                            / (along[u] * along[u] + along[v] * along[v]);
                        double[] foot = [.. Enumerable.Range(0, 3).Select(c => onLine.Start[c] + at * along[c])];
                        double Apart(double[] point) => Math.Sqrt(Math.Pow(point[u] - foot[u], 2) + Math.Pow(point[v] - foot[v], 2));
                        if (!(Math.Abs(Apart(centre) - arc.Arc.Radius) <= Tolerance) || !new[] { arc.Start, arc.End }.Any(end => Apart(end) <= Tolerance))
                            throw Unsupported($"curve {arc.Id} is not tangent to curve {leg.Id}");
                        _collinear[leg.Id] = other;
                        _tangentRead.Add(alignment.Id);
                        // The distance from the line to the centre of the arc is the radius: one length between the two.
                        var measuring = records.Dimensions.Where(d => !d.IsAlignment && d.References.Count == 2
                            && d.References.Contains(new(other, 0, -1)) && d.References.Contains(new(arc.Id, 1, -1))).ToList();
                        if (measuring is [var radius])
                        {
                            if (!radius.HasKnownFlags) throw Unrecognized($"flags {radius.Flags} of dimension {Text(radius.Id)}");
                            if (!KnownSegments(radius)) throw Unrecognized($"segments of dimension {Text(radius.Id)}");
                            if (radius.SegmentFlags.Count == 1 && !radius.IsEquality
                                && radius.SegmentFlags[0] is FamilyRules.LockedSegmentFlag or FamilyRules.UnlockedSegmentFlag
                                && Math.Abs(Math.Abs(radius.SegmentValues[0]) - arc.Arc!.Radius) <= Tolerance
                                && _tangentRadius.TryAdd(arc.Id, radius))
                                _tangentRead.Add(radius.Id);
                        }
                    }
                    // Each end of the arc is held tangent by a constraint, or by a hook (ReadHook): nothing else holds it.
                    for (int end = 0; end < 2; end++)
                        if (!HasTangentJoin(arc.Id, end) && !_hookEnds.Any(hook => hook.Arc == arc.Id && hook.End == end))
                            throw Unsupported($"curve {arc.Id}");
                }
                CheckTurnedLegs(sweep);
            }
        }

        // The sketches of the reference line a leg is aligned to (ReadPressLine), which relate nothing the model keeps.
        private readonly HashSet<int> _pressSketches = [];

        /// <summary>The sketch of the line a leg is aligned to (<see cref="PressLine"/>) draws the line and what stands by it: it is
        /// no relation of the model, as the end of the arc on that line is (<see cref="RelatePress"/>). That holds where the sketch
        /// is of straight lines that no form is drawn from and nothing stands on, which the file holds by a point, a direction or a
        /// length only, where the dimensions of it name nothing outside but planes that are older than every line of it (they stay
        /// where they are while it follows them, see <see cref="IsYounger"/>) and the leg by that alignment, and no parameter shows
        /// or hides a line. That the relations place everything it names without it is checked when all of them are read
        /// (CheckDrawings).</summary>
        private void ReadPressSketch(FamilySketchLine leg, PressLine press)
        {
            int sketch = press.Reference.SketchId;
            var lines = _lines.Values.Where(line => line.SketchId == sketch).ToList();
            var ids = lines.Select(line => line.Id).ToHashSet();
            var inside = new HashSet<int>(ids) { sketch };
            var dimensions = records.Dimensions.Where(dimension => dimension.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
            var angles = Angles.Where(angle => angle.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
            var named = dimensions.Select(dimension => dimension.Id).Concat(angles.Select(angle => angle.Id)).ToHashSet();
            bool Outside(FamilyReference reference) => reference.ElementId == leg.Id ? reference.GeometryTag == 0
                : _planes.TryGetValue(reference.ElementId, out var plane) && plane.Origin.Length == 3 && ids.All(id => IsYounger(id, plane.ElementId));
            if (FormSketches().Contains(sketch) || _inertSketches.Contains(sketch) || _apartSketches.Contains(sketch) || !_pressSketches.Add(sketch)
                || lines.Any(line => !line.IsStraight || line.Arc != null || line.Ellipse != null || line.CircleId != null || line.Member != null
                    || line.IsRevolutionAxis)
                || records.Associations.Any(association => association.ElementId == sketch || ids.Contains(association.ElementId))
                || records.Constraints.Any(constraint => constraint.SketchId == sketch
                    && constraint.ClassName is not ("VarSketchPPConstrObj" or "VarSketchHorVerConstrObj" or "VarSketchDistConstrObj"))
                || inside.Any(IsStoodOn) || (records.RadialDimensions ?? []).Any(radial => ids.Contains(radial.Arc.ElementId))
                || records.ArcAlignments.Any(alignment => ids.Contains(alignment.First.ElementId) || ids.Contains(alignment.Second.ElementId))
                // What stands by the sketch is its dimensions and angles, the connectors on its lines and what a dropped relation of
                // an instance no type shows left behind.
                || records.Referrers.Any(referrer => inside.Contains(referrer.TargetId) && !inside.Contains(referrer.RecordId)
                    && !named.Contains(referrer.RecordId) && referrer.ClassName is not ("SketchPlane" or "ConnectorElem" or "Alignment"
                        or "LinearDimString" or "AngularDim" or "PostedWarningElem"))
                || dimensions.Any(dimension => !(dimension.HasKnownFlags || dimension.IsUnlockedShown141)
                    || dimension.References.Any(reference => !ids.Contains(reference.ElementId) && !Outside(reference))
                    // Only the alignment of the leg may name it.
                    || dimension.References.Any(reference => reference.ElementId == leg.Id) && dimension.Id != press.Alignment.Id)
                || angles.Any(angle => angle.Driven || angle.References.Any(reference => !ids.Contains(reference.ElementId) && !Outside(reference))
                    || angle.References.Any(reference => reference.ElementId == leg.Id)))
                throw Unsupported($"curve {leg.Id} lies on no line");
            _inertLines.UnionWith(ids);
            _inertSketches.Add(sketch);
            _inertRecords.UnionWith(named);
            _tangentRead.Add(press.Alignment.Id);
        }

        /// <summary>A bend of an open path of three curves: a slanted leg that the path starts at, an arc, and a leg along an axis.
        /// The sketch holds the arc at its end on the leg along the axis by an angle (so that it is tangent there) and joins it to the
        /// slanted leg by a point only: no constraint holds it tangent to the slanted leg, where it is as drawn. The slanted leg is
        /// held by what the sketch and its dimensions say of it, and nothing else touches the arc: two locked alignments of its free
        /// end to planes across the two axes of the sketch, one locked unlabelled angle to a plane, one length the sketch holds
        /// (a distance constraint), and the shape of the sketch is those five constraints. Null for any other bend. The free end,
        /// the line the leg along the axis lies on and the radius then leave one thing the relations do not give (the radius, or
        /// where the arc ends on the leg along the axis), which <see cref="HoldFixedBend"/> keeps as drawn.</summary>
        private (FamilySketchLine Leg, FamilySketchLine Axis, int Free)? FixedBend(FamilySweepRecord sweep, int index, int normal)
        {
            if (sweep.Closed || sweep.Path.Count != 3 || index != 1 || sweep.Path.Any(curve => curve.Reversed)) return null;
            var (leg, arc, axisLeg) = (_lines[sweep.Path[0].LineId], _lines[sweep.Path[1].LineId], _lines[sweep.Path[2].LineId]);
            if (arc.Arc is not { } circle || leg.Arc != null || !leg.IsStraight || !Slants(leg, normal) || axisLeg.Arc != null
                || Direction(axisLeg) is not int along || along == normal
                || !(Math.Abs(circle.EndAngle - circle.StartAngle) > Tolerance && Math.Abs(circle.EndAngle - circle.StartAngle) < Math.PI - Tolerance))
                return null;
            // The path runs from the slanted leg to the arc and on: the arc starts where the leg stops, and stops where the other starts.
            var held = HeldEnds(arc);
            if (held[0] || !held[1]) return null;
            if (!IsTangentAt(arc, circle, 0, leg, 1) || !IsTangentAt(arc, circle, 1, axisLeg, 0)
                || !records.Joints.Any(j => j.LineId == arc.Id && j.End == 0 && j.OtherLineId == leg.Id && j.OtherEnd == 1
                    || j.OtherLineId == arc.Id && j.OtherEnd == 0 && j.LineId == leg.Id && j.End == 1)
                || !records.Joints.Any(j => j.LineId == arc.Id && j.End == 1 && j.OtherLineId == axisLeg.Id && j.OtherEnd == 0
                    || j.OtherLineId == arc.Id && j.OtherEnd == 1 && j.LineId == axisLeg.Id && j.End == 0))
                return null;
            double length = Math.Sqrt(Enumerable.Range(0, 3).Sum(axis => Math.Pow(leg.End[axis] - leg.Start[axis], 2)));
            var constraints = records.Constraints.Where(c => c.SketchId == sweep.PathSketchId).ToList();
            if (constraints.Count != 5 || constraints.Count(c => c.ClassName == "VarSketchPPConstrObj") != 2
                || constraints.Count(c => c.ClassName == "VarSketchArcEndAngleConstrObj") != 1
                || constraints.Count(c => c is { ClassName: "VarSketchHorVerConstrObj", CurveId: int curve } && curve == axisLeg.Id) != 1
                || constraints.Count(c => c is { ClassName: "VarSketchDistConstrObj", CurveId: int curve, Distance: double distance }
                    && curve == leg.Id && Math.Abs(distance - length) <= Tolerance) != 1)
                return null;
            // The free end of the slanted leg is placed by two locked alignments to planes across the two axes of the sketch. A relation
            // that names the leg twice has no other reference; the default one is no whole plane, so the bend is not read.
            var onLeg = records.Dimensions.Where(d => d.References.Any(r => r.ElementId == leg.Id)).ToList();
            int[] axes = [(normal + 1) % 3, (normal + 2) % 3];
            if (onLeg.Count != 2 || onLeg.Any(d => !(d.IsAlignment && d.HasKnownFlags && d.References.Count == 2 && d.DrivenSegments.Count == 0
                    && d.SegmentFlags is [FamilyRules.LockedSegmentFlag] && d.ParameterIds is [-1] && d.SegmentValues is [var gap]
                    && Math.Abs(gap) <= Tolerance && d.References.Contains(new(leg.Id, 0, 0))
                    && d.References.SingleOrDefault(r => r.ElementId != leg.Id) is { GeometryTag: 0, SubTag: -1 } plane
                    && _planes.TryGetValue(plane.ElementId, out var datum) && AxisOf(datum.Normal) is int across && axes.Contains(across)))
                || onLeg.Select(d => AxisOf(_planes[d.References.Single(r => r.ElementId != leg.Id).ElementId].Normal)).Distinct().Count() != 2)
                return null;
            // The angle that gives the leg its slope is the only one that names the legs and the arc.
            if (Angles.Where(angle => angle.References.Any(r => r.ElementId == leg.Id)).ToList() is not [var slope]
                || !IsReadAngle(slope) || slope is not { ParameterId: -1, Driven: false, SegmentFlags: FamilyRules.LockedSegmentFlag }
                || slope.References.Count != 2 || !slope.References.Contains(new(leg.Id, 0, -1))
                || slope.References.SingleOrDefault(r => r.ElementId != leg.Id) is not { GeometryTag: 0, SubTag: -1 } slopePlane
                || !_planes.TryGetValue(slopePlane.ElementId, out var slopeDatum) || !axes.Contains(AxisOf(slopeDatum.Normal) ?? -1)
                || Angles.Any(angle => angle.References.Any(r => r.ElementId == arc.Id || r.ElementId == axisLeg.Id)))
                return null;
            // The radius is shown, not held, and nothing measures where the arc meets the leg along the axis.
            if (records.Dimensions.Any(d => d.References.Any(r => r.ElementId == arc.Id || r.ElementId == axisLeg.Id && r.SubTag == 0))
                || records.ArcAlignments.Any(a => a.First.ElementId == arc.Id || a.Second.ElementId == arc.Id)
                || (records.RadialDimensions ?? []).Any(d => d.Arc.ElementId == arc.Id
                    && !(d.ParameterId == -1 && d.SegmentFlags == FamilyRules.UnlockedSegmentFlag && !d.Driven)))
                return null;
            return (leg, axisLeg, 0);
        }

        // Whether locks hold an end of an arc level with its centre, across the plane square to the axis: the end then is a radius
        // from the centre across that axis, as a constraint of the sketch would hold it. The end is the one the file stores under the
        // number of the lock; were it counted the other way for an arc against the sketch, no lock would name the held end: a refusal.
        private bool EndLockedLevel(FamilySketchLine arc, int end, int axis) =>
            LockedTo(arc, axis, 0, end).Overlaps(LockedTo(arc, axis, 1, -1));

        /// <summary>A bend a label turns: an arc of a path, between a leg along an axis and a leg along no axis, that no tangent
        /// constraint holds. The sketch holds its end on the axis leg at its drawn angle (so that it is tangent there) and joins its
        /// other end to the slanted leg by a point only; the one angle between its two ends is a label, below a right angle, and
        /// the other end is the saved one turned by it about the centre (as drawn, the leg is tangent there). The label then turns
        /// the slanted leg in every type, which stays tangent to the arc. An arc with no end held is read where locks hold its end on
        /// the axis leg level with its centre (the end is then a radius from the centre across that leg, as the sketch would hold it),
        /// or where the leg lies on a reference line (<see cref="ReadPressLine"/>). Null for any other arc, and for an arc whose other
        /// end or angle is held another way.</summary>
        private TurnedBend? ReadTurned(FamilySweepRecord sweep, int index, int normal)
        {
            if (sweep.Closed || index <= 0 || index + 1 >= sweep.Path.Count) return null;
            var arc = _lines[sweep.Path[index].LineId];
            if (arc.Arc is not { } circle || !(circle.Radius > Tolerance) || AxisOf(Normal(circle)) != normal) return null;
            FamilySketchLine[] around = [_lines[sweep.Path[index - 1].LineId], _lines[sweep.Path[index + 1].LineId]];
            var axisLeg = around.SingleOrDefault(line => line.Arc == null && line.IsStraight && Direction(line) is int along && along != normal);
            var leg = around.SingleOrDefault(line => line.Arc == null && Slants(line, normal));
            var held = HeldEnds(arc);
            if (axisLeg == null || leg == null || held.Count(end => end) > 1 || HasTangentJoin(arc.Id, 0) || HasTangentJoin(arc.Id, 1))
                return null;
            // The constraint counts the ends of an arc in the turning sense of its sketch: one stored against the normal of the sketch
            // plane has them the other way round.
            bool against = Enumerable.Range(0, 3).Sum(i => Normal(circle)[i] * sweep.PathNormal[i]) < 0;
            // An arc that nothing holds at an end is tangent to the axis leg only where the line the slanted leg lies on says so
            // (see ReadPressLine): its end on the axis leg is the one the axis leg meets.
            int fixedEnd = held.Any(end => end) ? (held[0] ? 0 : 1) ^ (against ? 1 : 0)
                : MeetsAt(arc, 0, axisLeg) != null && MeetsAt(arc, 1, leg) != null ? 0 : 1;
            int freeEnd = 1 - fixedEnd;
            if (MeetsAt(arc, fixedEnd, axisLeg) is not int axisEnd || MeetsAt(arc, freeEnd, leg) is not int legEnd
                || !IsTangentAt(arc, circle, fixedEnd, axisLeg, axisEnd) || !IsTangentAt(arc, circle, freeEnd, leg, legEnd))
                return null;
            // The one angle that names the arc is the one between its ends, with a label and no lock: it turns the arc.
            if (Angles.Where(angle => angle.References.Any(r => r.ElementId == arc.Id)).ToList() is not [var turn]
                || !IsSpan(turn, arc) || turn.ParameterId == -1 || turn.SegmentFlags != FamilyRules.UnlockedSegmentFlag
                || !(turn.Value > Tolerance && turn.Value < Math.PI / 2 - Tolerance))
                return null;
            // The free end is the held end turned about the centre by the angle, to one side as drawn.
            int u = (normal + 1) % 3, v = (normal + 2) % 3;
            double[] centre = circle.Center, held0 = fixedEnd == 0 ? arc.Start : arc.End, free0 = freeEnd == 0 ? arc.Start : arc.End;
            double r = circle.Radius;
            double cross = ((held0[u] - centre[u]) * (free0[v] - centre[v]) - (held0[v] - centre[v]) * (free0[u] - centre[u])) / (r * r);
            int sense = Math.Sign(cross);
            if (sense == 0 || !(Math.Abs(Math.Abs(cross) - Math.Sin(turn.Value)) <= Tolerance)) return null;
            double dot = ((held0[u] - centre[u]) * (free0[u] - centre[u]) + (held0[v] - centre[v]) * (free0[v] - centre[v])) / (r * r);
            if (!(Math.Abs(dot - Math.Cos(turn.Value)) <= Tolerance)) return null;
            // The leg leans from the axis leg by the angle as drawn, so that its slope is the tangent of the label in every type.
            int along2 = Direction(axisLeg)!.Value, across = 3 - normal - along2;
            double runAlong = leg.End[along2] - leg.Start[along2], runAcross = leg.End[across] - leg.Start[across];
            if (!(Math.Abs(runAlong) > Tolerance) || !(Math.Abs(Math.Abs(runAcross / runAlong) - Math.Tan(turn.Value)) <= 1e-6)) return null;
            // Only a second angle of the same label holds the slope of a leg that no tangent constraint joins: without one the leg
            // would be turned by nothing the file says.
            if (!TurnedSlopeAngles(leg, axisLeg, turn, normal).Any()) return null;
            PressLine? press = null;
            if (!held.Any(end => end))
            {
                press = ReadPressLine(arc, fixedEnd, axisLeg, leg, legEnd, normal, turn);
                if (press == null && !EndLockedLevel(arc, fixedEnd, along2)) return null;
            }
            return new(arc.Id, axisLeg, fixedEnd, leg, turn, sense, press);
        }

        /// <summary>The line the leg of a bend lies on, for a bend no constraint holds tangent to the axis leg: the leg is aligned to
        /// it as a whole line, locked; it starts at a corner that stays where it is in every type (locked alignments of the lines
        /// that start there to planes that stay, across the two axes of the plane of the path) and leans from a plane that stays by the
        /// label that turns the arc. The end of the arc is then on that line, ahead of the corner, in a type only where the arc is
        /// tangent to the axis leg (see <see cref="RelatePress"/>). Null for any other bend.</summary>
        private PressLine? ReadPressLine(FamilySketchLine arc, int fixedEnd, FamilySketchLine axisLeg, FamilySketchLine leg, int legEnd, int normal, FamilyAngularDimension turn)
        {
            bool Locked(FamilyDimensionRecord d) => d is { IsAlignment: true, ParameterIds: [-1] } && d.HasKnownFlags && KnownSegments(d)
                && d.SegmentFlags is [FamilyRules.LockedSegmentFlag] && d.SegmentValues is [var gap] && Math.Abs(gap) <= Tolerance && d.DrivenSegments.Count == 0;
            var alignments = records.Dimensions.Where(d => d.IsAlignment && d.References.Count == 2 && d.References.Contains(new(leg.Id, 0, -1))).ToList();
            if (alignments is not [var alignment] || !Locked(alignment)
                || alignment.References.Where(r => r.ElementId != leg.Id).ToList() is not [{ GeometryTag: 0, SubTag: -1 } other]
                || !_lines.TryGetValue(other.ElementId, out var line) || line.SketchId == leg.SketchId || !line.IsStraight || line.Arc != null
                || line.Ellipse != null || LineSketchNormal(line.SketchId) is not { } lineNormal || AxisOf(lineNormal) != normal)
                return null;
            // As saved the leg lies on the line, and runs from the end of the arc away from the corner.
            double[] run = [.. Enumerable.Range(0, 3).Select(c => leg.End[c] - leg.Start[c])], lineRun = [.. Enumerable.Range(0, 3).Select(c => line.End[c] - line.Start[c])];
            int u = (normal + 1) % 3, v = (normal + 2) % 3;
            double size = Math.Sqrt(run[u] * run[u] + run[v] * run[v]), lineSize = Math.Sqrt(lineRun[u] * lineRun[u] + lineRun[v] * lineRun[v]);
            if (!(size > Tolerance) || !(lineSize > Tolerance) || Math.Abs((run[u] * lineRun[v] - run[v] * lineRun[u]) / (size * lineSize)) > 1e-6) return null;
            // The label holds the line at its angle from a plane that stays, across the axis the axis leg does not run along, as it
            // holds the arc: the line then leans by the label in every type, which is where the leg leans.
            int acrossAxis = 3 - normal - Direction(axisLeg)!.Value;
            if (!Angles.Any(angle => !angle.Driven && IsReadAngle(angle) && angle.ParameterId == turn.ParameterId && angle.References.Count == 2
                    && angle.References.Contains(new(line.Id, 0, -1)) && Math.Abs(angle.Value - turn.Value) <= Tolerance
                    && angle.References.Where(r => r.ElementId != line.Id).ToList() is [{ GeometryTag: 0, SubTag: -1 } plane]
                    && _planes.TryGetValue(plane.ElementId, out var datum) && datum.Stays && AxisOf(datum.Normal) == acrossAxis))
                return null;
            double[] free = fixedEnd == 0 ? arc.End : arc.Start, far = legEnd == 0 ? leg.End : leg.Start;
            foreach (int end in new[] { 0, 1 })
            {
                var corner = end == 0 ? line.Start : line.End;
                // The end of the arc is on the line, ahead of the corner, and the leg runs on away from the corner.
                double away = (free[u] - corner[u]) * (far[u] - free[u]) + (free[v] - corner[v]) * (far[v] - free[v]);
                if (!(away > Tolerance) || Math.Abs((free[u] - corner[u]) * lineRun[v] - (free[v] - corner[v]) * lineRun[u]) > Tolerance * lineSize) continue;
                // As saved the planes meet where the corner is.
                if (StaysAt(line, end, normal, Locked) is { } planes && _planes.TryGetValue(planes.Along.ElementId, out var first)
                    && _planes.TryGetValue(planes.Across.ElementId, out var second) && first.Origin.Length == 3 && second.Origin.Length == 3
                    && Math.Abs(first.Origin[u] - corner[u]) <= Tolerance && Math.Abs(second.Origin[v] - corner[v]) <= Tolerance)
                    return new(line, alignment, planes.Along, planes.Across, end);
            }
            return null;
        }

        /// <summary>The planes that stay, across the two axes of the plane of the path, that a corner of a sketch is held to by
        /// locked alignments of the lines that join there: of an end of one, or of a whole line along the other axis.</summary>
        private (FamilyReference Along, FamilyReference Across)? StaysAt(FamilySketchLine line, int end, int normal, Func<FamilyDimensionRecord, bool> locked)
        {
            var cluster = new HashSet<(int Line, int End)> { (line.Id, end) };
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var joint in records.Joints.Where(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1))
                    if (cluster.Contains((joint.LineId, joint.End)) != cluster.Contains((joint.OtherLineId, joint.OtherEnd)))
                        grew |= cluster.Add(cluster.Contains((joint.LineId, joint.End)) ? (joint.OtherLineId, joint.OtherEnd) : (joint.LineId, joint.End));
            }
            FamilyReference? Held(int axis)
            {
                var found = new List<FamilyReference>();
                foreach (var d in records.Dimensions.Where(d => d.References.Count == 2 && locked(d)))
                    foreach (var (plane, onto) in new[] { (d.References[0], d.References[1]), (d.References[1], d.References[0]) })
                    {
                        if (plane is not { GeometryTag: 0, SubTag: -1 } || !_planes.TryGetValue(plane.ElementId, out var held) || !held.Stays
                            || AxisOf(held.Normal) != axis || !_lines.TryGetValue(onto.ElementId, out var other))
                            continue;
                        // A point of the corner, or a whole line of it that runs along the other axis (so that its place across is the corner's).
                        if (onto is { GeometryTag: 0, SubTag: 0 or 1 } && cluster.Contains((onto.ElementId, onto.SubTag))
                            || onto is { GeometryTag: 0, SubTag: -1 } && Direction(other) is int along && along != axis && along != normal
                                && cluster.Any(member => member.Line == onto.ElementId))
                            found.Add(plane);
                    }
                return found.Count > 0 && found.All(plane => plane.ElementId == found[0].ElementId) ? found[0] : null;
            }
            int u = (normal + 1) % 3, v = (normal + 2) % 3;
            return Held(u) is { } first && Held(v) is { } second ? (first, second) : null;
        }

        // The length with a label that measures a leg a label turns, from one end to the other: it is no direction the file keeps,
        // so it is not read as a dimension along no axis, but as the run of the leg along the cosine and the sine of the angle.
        private void ReadTurnedLength(FamilySketchLine leg)
        {
            if (_turnedLengths.ContainsKey(leg.Id)) return;
            var length = records.Dimensions.Where(d => !d.IsAlignment && !d.IsEquality && d.References.Count == 2
                && d.References.Contains(new(leg.Id, 0, 0)) && d.References.Contains(new(leg.Id, 0, 1))).ToList();
            if (length.Count == 0) return;
            double size = Math.Sqrt(Enumerable.Range(0, 3).Sum(c => Math.Pow(leg.End[c] - leg.Start[c], 2)));
            if (length is not [var measuring] || !measuring.HasKnownFlags || !KnownSegments(measuring) || measuring.SegmentFlags.Count != 1
                || measuring.ParameterIds[0] == -1 || measuring.DrivenSegments.Count != 0
                || measuring.SegmentFlags[0] != FamilyRules.UnlockedSegmentFlag || !(Math.Abs(Math.Abs(measuring.SegmentValues[0]) - size) <= Tolerance))
                throw Unsupported($"dimension {Text(length[0].Id)} measured to curve {leg.Id}");
            _turnedLengths.Add(leg.Id, measuring);
            _tangentRead.Add(measuring.Id);
        }

        private readonly Dictionary<int, FamilyDimensionRecord> _turnedLengths = [];

        // The angles of the same label between the whole leg and a plane across the axis of the axis leg and as drawn: the file
        // tells the slope of the leg a second time, and holds nothing the label does not hold already.
        private IEnumerable<FamilyAngularDimension> TurnedSlopeAngles(FamilySketchLine leg, FamilySketchLine axisLeg, FamilyAngularDimension turn, int normal)
        {
            int across = 3 - normal - Direction(axisLeg)!.Value;
            return Angles.Where(angle => angle != turn && angle.References.Any(r => r.ElementId == leg.Id)
                && angle.ParameterId == turn.ParameterId && !angle.Driven && IsReadAngle(angle)
                && angle.References.Count == 2 && angle.References.Contains(new(leg.Id, 0, -1))
                && angle.References.Where(r => r.ElementId != leg.Id).ToList() is [{ GeometryTag: 0, SubTag: -1 } plane]
                && _planes.TryGetValue(plane.ElementId, out var datum) && AxisOf(datum.Normal) == across
                && Math.Abs(angle.Value - turn.Value) <= Tolerance);
        }

        private void ReadTurnedSlope(TurnedBend turned)
        {
            int normal = AxisOf(LineSketchNormal(turned.Leg.SketchId) ?? [])!.Value;
            foreach (var angle in TurnedSlopeAngles(turned.Leg, turned.Axis, turned.Angle, normal)) _slopeAngles.Add(angle);
        }

        // The end of the leg that the end of the arc joins, or null where no join of ends does.
        private int? MeetsAt(FamilySketchLine arc, int end, FamilySketchLine line) =>
            records.Joints.Select(j => j.LineId == arc.Id && j.End == end && j.OtherLineId == line.Id ? j.OtherEnd
                : j.OtherLineId == arc.Id && j.OtherEnd == end && j.LineId == line.Id ? j.End : -1).Where(e => e is 0 or 1).Select(e => (int?)e).FirstOrDefault();

        /// <summary>A slanted leg that two arcs turn is turned by one label, from axis legs along one axis, and each arc turns the
        /// same way, so that the two keep it tangent to both in every type. One that an arc turns and another arc next to it does
        /// not is not read.</summary>
        private void CheckTurnedLegs(FamilySweepRecord sweep)
        {
            for (int i = 0; i < sweep.Path.Count; i++)
            {
                var leg = _lines[sweep.Path[i].LineId];
                if (!_turnedLegs.Contains(leg.Id)) continue;
                var arcs = new[] { i - 1, i + 1 }.Where(n => n >= 0 && n < sweep.Path.Count && _lines[sweep.Path[n].LineId].Arc != null)
                    .Select(n => _lines[sweep.Path[n].LineId]).ToList();
                var turns = arcs.Select(arc => _turned.GetValueOrDefault(arc.Id)).ToList();
                if (turns.Any(turn => turn == null) || turns.Count == 2 && (turns[0]!.Angle.ParameterId != turns[1]!.Angle.ParameterId
                    || turns[0]!.Sense != turns[1]!.Sense || Direction(turns[0]!.Axis) != Direction(turns[1]!.Axis)))
                    throw Unsupported($"curve {leg.Id}");
            }
        }

        /// <summary>What a bend of <see cref="FixedBend"/> leaves free is one number: the arc keeps what it has where nothing it
        /// depends on moves, so the radius, the free end of the slanted leg and the line the leg along the axis lies on stay where
        /// the file has them: a type that moves any of them is refused, as Revit's choice then was not seen. The slanted leg keeps
        /// the length the sketch holds along the axis it runs most along; its slope is the angle's (see RelateSlopes).</summary>
        private void HoldFixedBend(FamilySketchLine arc, (FamilySketchLine Leg, FamilySketchLine Axis, int Free) bend, int normal)
        {
            var (leg, axisLeg, free) = bend;
            int a = (normal + 1) % 3, b = (normal + 2) % 3, run = Math.Abs(leg.End[a] - leg.Start[a]) >= Math.Abs(leg.End[b] - leg.Start[b]) ? a : b;
            _equations.Add(new([(Slot(leg, 1, run), 1), (Slot(leg, 0, run), -1)], null, 1, leg.End[run] - leg.Start[run], leg.Id, false));
            _stays.Add(([Radius(arc), Slot(leg, free, a), Slot(leg, free, b), Slot(axisLeg, -1, 3 - normal - Direction(axisLeg)!.Value)], arc.Id, false));
        }

        /// <summary>The end leg of a path, an arc then a slanted leg square to a reference line (the diameter of the hook): the
        /// centre of the arc and the end of the leg that meets the arc are on that line, locked, and the angle between the leg and
        /// the line is a locked right angle. The arc then touches the leg where the line cuts the circle, so the end of the arc is
        /// a radius from the centre along the line (see RelateSlopes) and the leg runs from there at the direction the angle gives.
        /// Anything else is not read.</summary>
        private void ReadHook(FamilySketchLine arc, FamilySketchLine leg, int normal)
        {
            // A join is listed from either of its curves.
            var meeting = records.Joints.Where(j => j.LineId == arc.Id && j.OtherLineId == leg.Id && j.End is 0 or 1 && j.OtherEnd is 0 or 1)
                .Select(j => (End: j.End, LegEnd: j.OtherEnd))
                .Concat(records.Joints.Where(j => j.OtherLineId == arc.Id && j.LineId == leg.Id && j.End is 0 or 1 && j.OtherEnd is 0 or 1)
                    .Select(j => (End: j.OtherEnd, LegEnd: j.End))).Distinct().ToList();
            if (meeting is not [var (end, legEnd)]) throw Unsupported($"curve {leg.Id} lies on no line");
            bool Locked(FamilyDimensionRecord d) => d.HasKnownFlags && KnownSegments(d) && d.SegmentFlags is [FamilyRules.LockedSegmentFlag]
                && d.ParameterIds is [-1];
            // The leg keeps one locked angle to a plane (RelateSlopes reads it), and no other relation of an angle.
            var angles = Angles.Where(angle => angle.References.Any(r => r.ElementId == leg.Id)).ToList();
            if (angles is not [{ ParameterId: -1, Driven: false, SegmentFlags: FamilyRules.LockedSegmentFlag } angle] || !IsReadAngle(angle)
                || angle.References.Count(r => _planes.ContainsKey(r.ElementId)) != 1)
                throw Unsupported($"curve {leg.Id} lies on no line");
            int a = (normal + 1) % 3, b = (normal + 2) % 3;
            double[] at = end == 0 ? arc.Start : arc.End, centre = arc.Arc!.Center;
            // The end of the arc a constraint holds tangent to the leg is a radius from the centre across the leg, at the direction
            // the angle keeps (RelateSlopes); any other end is on a line through the centre, by locks, and square to the leg.
            int onLine = -1;
            if (!HasTangentJoin(arc.Id, end))
            {
                // The centre and the end of the leg at the arc are each on a whole line, by a lock: the same one.
                HashSet<int> Lines(FamilyReference point) => records.Dimensions.Where(d => d.IsAlignment && Locked(d) && d.References.Count == 2
                        && d.References.Contains(point)).SelectMany(d => d.References).Where(r => r is { GeometryTag: 0, SubTag: -1 })
                    .Select(r => r.ElementId).ToHashSet();
                var common = Lines(new(arc.Id, 1, -1));
                common.IntersectWith(Lines(new(leg.Id, 0, legEnd)));
                if (common.Count != 1 || !_lines.TryGetValue(common.Single(), out var line) || !line.IsStraight || line.SketchId == leg.SketchId
                    || LineSketchNormal(line.SketchId) is not { } lineNormal || AxisOf(lineNormal) != normal)
                    throw Unsupported($"curve {leg.Id} lies on no line");
                // Both keep their directions (RelateSlopes), and as saved the leg is square to the line, so it is in every type.
                double dot = (leg.End[a] - leg.Start[a]) * (line.End[a] - line.Start[a]) + (leg.End[b] - leg.Start[b]) * (line.End[b] - line.Start[b]);
                double scale = Math.Sqrt(Math.Pow(leg.End[a] - leg.Start[a], 2) + Math.Pow(leg.End[b] - leg.Start[b], 2))
                    * Math.Sqrt(Math.Pow(line.End[a] - line.Start[a], 2) + Math.Pow(line.End[b] - line.Start[b], 2));
                if (!(scale > Tolerance) || Math.Abs(dot / scale) > Tolerance) throw Unsupported($"curve {leg.Id} lies on no line");
                onLine = line.Id;
            }
            if (LineSketchNormal(leg.SketchId) is not { } legNormal || AxisOf(legNormal) != normal)
                throw Unsupported($"curve {leg.Id} lies on no line");
            _collinear[leg.Id] = leg.Id;
            _hooks.Add(arc.Id);
            _slanted.Add(leg.Id);
            _hookLegs.Add(leg.Id);
            _hookEnds.Add((arc.Id, end, leg.Id, onLine));
            _tangentRead.Add(angle.Id);
        }

        /// <summary>A leg of a path between a corner with an axis leg (a mitre) and an arc that is tangent to it: the leg runs from that
        /// corner along the tangent to the circle of the arc, to the side of it the file draws it on. Nothing else may hold the leg
        /// or the end of the arc that meets it (see CheckTangentBends); the other end of the arc is tangent to an axis leg, which
        /// RelateTangentBend reads. The tangent exists only where the corner is outside the circle, which a type is checked for
        /// (see FamilySweepBuilder.SlantsHold). Anything else is not read.</summary>
        private void ReadPointed(FamilySketchLine arc, FamilySketchLine leg, int normal)
        {
            var meeting = records.Joints.Where(j => j.LineId == arc.Id && j.OtherLineId == leg.Id && j.End is 0 or 1 && j.OtherEnd is 0 or 1)
                .Select(j => (End: j.End, LegEnd: j.OtherEnd))
                .Concat(records.Joints.Where(j => j.OtherLineId == arc.Id && j.LineId == leg.Id && j.End is 0 or 1 && j.OtherEnd is 0 or 1)
                    .Select(j => (End: j.OtherEnd, LegEnd: j.End))).Distinct().ToList();
            if (meeting is not [var (end, legEnd)] || !HasTangentJoin(arc.Id, end) || !leg.IsStraight
                || Angles.Any(angle => angle.References.Any(r => r.ElementId == leg.Id))
                || LineSketchNormal(leg.SketchId) is not { } legNormal || AxisOf(legNormal) != normal)
                throw Unsupported($"curve {leg.Id} lies on no line");
            int a = (normal + 1) % 3, b = (normal + 2) % 3;
            double[] corner = legEnd == 0 ? leg.End : leg.Start, touch = legEnd == 0 ? leg.Start : leg.End;
            var (centre, radius) = (arc.Arc!.Center, arc.Arc.Radius);
            double wa = corner[a] - centre[a], wb = corner[b] - centre[b], far = wa * wa + wb * wb, reach = far - radius * radius;
            if (!(reach > Tolerance)) throw Unsupported($"curve {leg.Id} lies on no line");
            // Which of the two tangents from the corner the file draws: the one that meets the arc where the leg ends.
            double[] at = end == 0 ? arc.Start : arc.End;
            int side = 0;
            foreach (int way in new[] { 1, -1 })
            {
                double reachA = radius * radius / far * wa - way * radius * Math.Sqrt(reach) / far * wb;
                double reachB = radius * radius / far * wb + way * radius * Math.Sqrt(reach) / far * wa;
                if (Math.Abs(centre[a] + reachA - at[a]) <= Tolerance && Math.Abs(centre[b] + reachB - at[b]) <= Tolerance
                    && Math.Abs(centre[a] + reachA - touch[a]) <= Tolerance && Math.Abs(centre[b] + reachB - touch[b]) <= Tolerance)
                    side = way;
            }
            if (side == 0) throw Unsupported($"curve {arc.Id} is not tangent to curve {leg.Id}");
            _pointed[leg.Id] = (arc.Id, end, side);
        }

        /// <summary>The slope of a guide line holds as well for a line that runs the other way or has no length, and nothing shows
        /// what Revit does with such a type. So the slopes of guide lines only agree with a type or refuse it: a family where a
        /// guide is tied to a place of a form that the other relations leave free is not read, as the guide is what could place it.
        /// That does not depend on the values.</summary>
        private void CheckGuides(FamilyModel model)
        {
            if (_guides.Count == 0) return;
            var kept = KeepLooseEllipses(model);
            if (Undetermined(kept) && FamilySolver.GuidesReachForms(kept)) throw Unrecognized($"AngularDim {Text(_guides[0].Source)}");
        }

        /// <summary>The angle assumed at an unheld end of an arc may only agree with the sketch, never put anything: what the
        /// relations determine with it they must determine without it. That does not depend on the values. Where a circle of
        /// quarters has several such ends the relations that are not assumed must also imply each assumed angle, so that no weak
        /// relation that would place the circle without them is displaced by them. Where only weak relations put such an end, or
        /// the other strong relations do not imply the angle (it would put the centre or the radius of its arc), the model is
        /// returned with every weak relation checked (see below).</summary>
        private FamilyModel CheckUnheldEnds(FamilyModel model)
        {
            int assumed = _equations.FindIndex(equation => equation.IsAssumed);
            if (assumed < 0) return model;
            // The relations of the model start with these, in their order.
            var several = Enumerable.Range(0, _equations.Count)
                .Where(i => _equations[i].IsAssumed && _severalUnheld.Contains(_equations[i].Source)).ToList();
            if (several.Count > 0)
            {
                var others = Enumerable.Range(0, model.Equations.Count)
                    .Where(i => !model.Equations[i].IsWeak && !(i < _equations.Count && _equations[i].IsAssumed));
                if (FamilySolver.FirstNotImplied(model, others, several) is int implied)
                    throw Unsupported($"curve {_equations[implied].Source}");
            }
            var without = model with { Equations = [.. model.Equations.Where((_, i) => i >= _equations.Count || !_equations[i].IsAssumed)] };
            var any = model.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.TrigParameterId }).OfType<long>().Distinct().ToDictionary(id => id, _ => 0.0);
            // Free places on a kept form do not tell us whether an assumed angle placed a rebuilt form.
            var noKeptForms = new Dictionary<int, FamilyStoredPlaces>();
            if (FamilySolver.Solve(without with { Stored = noKeptForms }, any, structureOnly: true).Refusal?.Code == "underdetermined"
                && FamilySolver.Solve(model with { Stored = noKeptForms }, any, structureOnly: true).Refusal?.Code != "underdetermined")
                throw Unsupported($"curve {_equations[assumed].Source}");
            // The assumed angle is strong, and so is held before an unchecked weak relation (an unlocked dimension), which then
            // yields to it where they disagree: what only weak relations put of an unheld end, the angle would put instead,
            // unchecked. An end that the relations do not put without the angle is refused. An end that only weak relations put
            // with the others is where they put it only in a type where none of them yields to something else: every weak
            // relation of the model is then checked, and a type where one does not hold is refused. Where all hold, the relations
            // without the angle, which determine the end, hold, so the end is theirs and the angle only agrees with it.
            var firm = without with
            {
                Equations = [.. without.Equations.Where(equation => !equation.IsWeak || equation.MustHold)],
                Extrusions = [], Revolutions = [], Sweeps = [], Placements = [],
            };
            bool weaklyPut = false;
            var ends = Enumerable.Range(0, _equations.Count).Where(i => _equations[i].IsAssumed)
                .Select(i => model.Equations[i].Terms[0].Variable).ToList();
            var firmPut = FamilySolver.Determined(firm, any, ends);
            var othersPut = FamilySolver.Determined(without, any, ends);
            for (int i = 0; i < _equations.Count; i++)
            {
                if (!_equations[i].IsAssumed) continue;
                int end = model.Equations[i].Terms[0].Variable;
                if (firmPut.Contains(end)) continue;
                if (!othersPut.Contains(end)) throw Unsupported($"curve {_equations[i].Source}");
                weaklyPut = true;
            }
            // An end that the strong relations put still leaves the angle something to put where they do not hold its circle: the
            // centre or the radius of the arc, held first from the end, would then make a weak relation that held them yield
            // unchecked (an unlocked radius). So the angle is taken for putting nothing only where the other strong relations
            // imply it as a row, not only where they determine the end; else every weak relation is checked as above.
            var assumedRows = Enumerable.Range(0, _equations.Count).Where(i => _equations[i].IsAssumed).ToHashSet();
            if (!weaklyPut) weaklyPut = FamilySolver.NotImpliedByStrong(model, any, assumedRows).Count > 0;
            if (!weaklyPut) return model;
            // Only a weak relation that the assumed angles displace is unchecked: one that yields to them where it holds without
            // them. An unrelated weak relation, such as an unlocked dimension beside a driving one, yields either way and is not
            // made mandatory by the assumption.
            var displaced = FamilySolver.WeakDisplaced(model, assumedRows, any);
            return displaced.Count > 0
                ? model with { Equations = [.. model.Equations.Select((equation, i) => displaced.Contains(i)
                    ? equation with { MustHold = true } : equation)] }
                : model;
        }

        /// <summary>The axis of an extrusion whose profile is straight lines in the plane of the sketch and quarter-turn arcs
        /// about points of that plane.</summary>
        private int CheckProfile(FamilyExtrusionRecord extrusion)
        {
            if (AxisOf(extrusion.PlaneNormal) is not int axis) throw Unsupported($"sketch plane of {extrusion.Id}");
            if (extrusion.Blend != null && extrusion.Loops.Count != 2) throw Unsupported($"profile of {extrusion.Id}");
            for (int index = 0; index < extrusion.Loops.Count; index++)
            {
                var loop = extrusion.Loops[index];
                int sketch = extrusion.Blend != null && index == 1 ? extrusion.Blend.TopSketchId : extrusion.SketchId;
                // Two arcs make a circle, an arc and a line a segment of one.
                bool arcs = loop.Any(key => extrusion.ProfileCurves.TryGetValue(key, out var curve)
                    && _lines.TryGetValue(curve.LineId, out var line) && (line.Arc != null || line.Ellipse != null));
                if (loop.Count < (arcs ? 2 : 3)) throw Unsupported($"profile of {extrusion.Id}");
                // Every curve of the loop is a line of the sketch before any is looked at with the others (a circle of two arcs).
                foreach (int key in loop)
                    if (!extrusion.ProfileCurves.TryGetValue(key, out var curve)
                        || !_lines.TryGetValue(curve.LineId, out var line) || line.SketchId != sketch)
                        throw Unrecognized($"profile curve {key} of {extrusion.Id}");
                foreach (int key in loop)
                {
                    var line = _lines[extrusion.ProfileCurves[key].LineId];
                    // A blend joins the points of its arcs in order, which a part of an ellipse has no way of.
                    if (line.Ellipse != null)
                    {
                        if (extrusion.Blend != null) throw Unsupported($"curve {line.Id}");
                        CheckEllipse(line, axis);
                    }
                    // An arc of no whole quarters ends where the relations put its ends on its circle; a blend joins the points of
                    // its arcs in order, which needs arcs of quarters, and a sweep takes a loaded profile without the ends.
                    else if (line.Arc != null && QuarterShape(line, axis) == null && extrusion.Blend == null
                        && TurnsAnyWay(line, axis))
                    {
                        _anyTurn.Add(line.Id);
                        if (SpanOf(line, axis) is { } span && _spanArcs.TryAdd(line.Id, span)) _spanAngles.Add(span.Angle);
                    }
                    else if (line.Arc != null)
                    {
                        Shape(line, axis);
                        // A half of a closed circle has no ends of its own to hold: the circle is where its centre and radius put it.
                        if (line.CircleId != null)
                        {
                            if (!IsHalfOfCircle(line)) throw Unrecognized($"circle of curve {line.Id}");
                        }
                        // Without the constraint that holds an end at its angle the solver of the sketch may turn the arc. Each such
                        // end is taken at the angle the file draws it, which may only agree with the rest of the sketch (CheckUnheldEnds).
                        else
                        {
                            var held = HeldEnds(line);
                            for (int end = 0; end < 2; end++)
                                if (!held[end]) _unheldEnds.Add((line.Id, end));
                            // In a circle of quarters each such end must join a held end, and with more than one of them each
                            // assumed angle must also be implied by the other relations (CheckUnheldEnds).
                            if (!held.All(isHeld => isHeld) && IsCircleOfQuarters(extrusion, loop, line, axis))
                            {
                                if (!FreeEndsJoinHeldEnds(extrusion, loop)) throw Unsupported($"curve {line.Id}");
                                if (loop.Sum(part => HeldEnds(_lines[extrusion.ProfileCurves[part].LineId]).Count(isHeld => !isHeld)) > 1)
                                    _severalUnheld.Add(line.Id);
                            }
                        }
                    }
                    else if (Direction(line) is int along ? along == axis : !Slants(line, axis)) throw Unsupported($"curve {line.Id}");
                }
            }
            if (extrusion.Loops.Count == 0) throw Unsupported($"profile of {extrusion.Id}");
            // A side of a blend joins a line to a line, or an arc to an arc of as many quarters: their points are joined in order.
            // Where the file names each side (Steps), the profiles may differ in their curves.
            if (extrusion.Blend is { Steps: null } && (extrusion.Loops[0].Count != extrusion.Loops[1].Count
                || extrusion.Loops[0].Zip(extrusion.Loops[1]).Any(pair =>
                {
                    var (bottom, top) = (_lines[extrusion.ProfileCurves[pair.First].LineId], _lines[extrusion.ProfileCurves[pair.Second].LineId]);
                    return bottom.Arc == null ? top.Arc != null : top.Arc == null || Shape(bottom, axis).Quarters != Shape(top, axis).Quarters;
                })))
                throw Unsupported($"profiles of blend {extrusion.Id}");
            return axis;
        }

        private IEnumerable<FamilySketchLine> Curves(FamilyExtrusionRecord extrusion) =>
            extrusion.Loops.SelectMany(loop => loop).Select(key => _lines[extrusion.ProfileCurves[key].LineId]);

        private IEnumerable<FamilySketchLine> Curves(FamilyRevolutionRecord revolution) =>
            revolution.Loops.SelectMany(loop => loop).Select(curve => _lines[curve.LineId]);

        private IEnumerable<FamilySketchLine> Curves(FamilySweepRecord sweep) =>
            sweep.Loops.SelectMany(loop => loop).Select(curve => _lines[curve.LineId]);

        private IEnumerable<FamilySketchLine> PathCurves(FamilySweepRecord sweep) => sweep.Path.Select(curve => _lines[curve.LineId]);

        // The sketches the forms are drawn in; a profile that a family draws has none here.
        private HashSet<int> FormSketches() => _extrusions.Values.Select(e => e.SketchId)
            .Concat(_storedForms.Values.SelectMany(form => form.Sketches))
            .Concat(_extrusions.Values.Where(e => e.Blend != null).Select(e => e.Blend!.TopSketchId))
            .Concat(_revolutions.Values.Select(r => r.SketchId))
            .Concat(_sweeps.Values.SelectMany(s => new[] { s.PathSketchId, s.ProfileSketchId }))
            .Concat(_rings.Values.Select(ring => ring.Sweep.PathSketchId)).Where(id => id > 0).ToHashSet();

        // The sketches of the forms no type draws, whose records are not read (FamilyRelationReader.FormsToRead) or are left out
        // (FamilyEmptyContent.Prune), and the lines of those sketches picked for a 3D path: a sketch names the form it is of, a
        // sketch that does, or the form itself names the sketch it draws in or the 3D path it runs along.
        private (HashSet<int> Sketches, HashSet<int> Lines) UndrawnFormSketches()
        {
            var sketches = new HashSet<int>();
            var lines = new HashSet<int>();
            if (records.UndrawnForms is not { Count: > 0 } forms) return (sketches, lines);
            // Every id no element has is read as int.MinValue (FamilyRelationReader.Referenced): two such links name nothing alike.
            foreach (var link in records.Referrers)
                if (link.TargetId != int.MinValue && forms.Contains(link.RecordId) && (link.Field is "ProfileData.m_profileSketchId"
                        or "SweepElem.m_pathSketchId" or "SweepElem.m_path3dId" or "SweptBlendElem.m_path3dId"
                        or "RevolutionElem.m_sketchId" or "BlendElem.m_sketchIds"
                    || link.Field.EndsWith("ExtrusionHelper.m_sketchId", StringComparison.Ordinal)))
                    sketches.Add(link.TargetId);
            var users = records.Referrers.Where(r => r.Field == "SketchBase.m_userId").ToList();
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var user in users)
                    if (forms.Contains(user.TargetId) || sketches.Contains(user.TargetId)) changed |= sketches.Add(user.RecordId);
            }
            // Only lines picked by the path's curves belong to it; their siblings still belong to a sketch of their own.
            foreach (var (path, picked) in records.PathPicks)
                if (sketches.Contains(path)) lines.UnionWith(picked);
            return (sketches, lines);
        }

        // Whether the curve after starts where the curve before stops, as a join of their sketch says.
        private bool Joined(FamilyProfileCurve before, FamilyProfileCurve after)
        {
            int stops = before.Reversed ? 0 : 1, starts = after.Reversed ? 1 : 0;
            return records.Joints.Any(j => j.OtherEnd >= 0 && (
                j.LineId == before.LineId && j.End == stops && j.OtherLineId == after.LineId && j.OtherEnd == starts
                || j.LineId == after.LineId && j.End == starts && j.OtherLineId == before.LineId && j.OtherEnd == stops));
        }

        /// <summary>The shape of a sweep: a path of lines of its sketch along the axes of its plane, each across the one before,
        /// and a profile of straight lines and quarter arcs in the plane across the segment it stands on, drawn from a plane
        /// across that segment and two along it.</summary>
        private SweepShape CheckSweep(FamilySweepRecord sweep)
        {
            if (AxisOf(sweep.PathNormal) is not int normal) throw Unsupported($"sketch plane of {sweep.Id}");
            var path = sweep.Path;
            if (path.Count == 0) throw Unsupported($"path of {sweep.Id}");
            foreach (var curve in path)
                if (!_lines.TryGetValue(curve.LineId, out var line) || line.SketchId != sweep.PathSketchId)
                    throw Unrecognized($"path curve {curve.LineId} of {sweep.Id}");
            // A path of the edges of a cap is all of them, of one cap of an extrusion along the normal of its plane, each a copy of
            // a line of the profile that is read.
            var copies = path.Where(curve => records.EdgeCopies.ContainsKey(curve.LineId)).Select(curve => records.EdgeCopies[curve.LineId]).ToList();
            var sides = path.Where(curve => records.SideEdges.ContainsKey(curve.LineId)).Select(curve => records.SideEdges[curve.LineId]).ToList();
            if (sides.Count == 0 && copies.Count > 0 && (copies.Count != path.Count || FamilyCapEdge.OneCap(copies, out _) is not { } cap
                || !_extrusions.TryGetValue(cap.ExtrusionId, out var capped) || AxisOf(capped.PlaneNormal) != normal
                || copies.Any(copy => !_lines.ContainsKey(copy.SourceLine)
                    || !capped.ProfileCurves.Values.Any(curve => curve.LineId == copy.SourceLine))))
                throw Unrecognized($"path of {sweep.Id} on edges");
            // With side edges, the path is edges of one side face: all of one extrusion, whose normal lies in it.
            if (sides.Count > 0 && (sides.Count + copies.Count != path.Count || !_extrusions.TryGetValue(sides[0].ExtrusionId, out var sided)
                || sided.Blend != null || AxisOf(sided.PlaneNormal) == normal
                || sides.Any(side => side.ExtrusionId != sided.Id || !sided.ProfileCurves.Values.Any(curve => curve.LineId == side.Line))
                || copies.Any(copy => copy.ExtrusionId != sided.Id || !sided.ProfileCurves.Values.Any(curve => curve.LineId == copy.SourceLine))))
                throw Unrecognized($"path of {sweep.Id} on side edges");
            // A path of one edge of a sweep of a loaded profile: that sweep is straight along an axis, and is read first.
            if (path.Any(curve => records.SweepEdges.ContainsKey(curve.LineId)))
            {
                var edge = records.SweepEdges[path[0].LineId];
                if (path.Count != 1 || copies.Count > 0 || !_shapes.TryGetValue(edge.Sweep, out var from) || !_sweeps.TryGetValue(edge.Sweep, out var source)
                    || source.Loaded == null || source.Closed || source.Path.Count != 1 || from.Steps.Count != 1 || from.Slants[0] || from.Turn != null
                    || _lines[source.Path[0].LineId].Arc != null || edge.Cap && from.Along != normal || !edge.Cap && from.Along == normal)
                    throw Unrecognized($"path of {sweep.Id} on edges of a sweep");
            }
            bool bent = path.Any(curve => _lines[curve.LineId].Arc != null);
            // A closed path that bends starts at a leg (the reader sees to it), and has one that is not an arc.
            if (bent && sweep.Closed && (_lines[path[0].LineId].Arc != null || path.All(curve => _lines[curve.LineId].Arc != null)))
                throw Unsupported($"path of {sweep.Id}");
            // The legs of the path, each a line of it or the rest of the way to the corner of an arc, and the arc of each corner.
            var steps = new List<FamilyStep>();
            var legs = new List<int>();
            var bends = new List<int> { -1 };
            FamilyStep? pending = null; // where the arc before has left the path running
            int tangents = 0, tangentArc = -1;
            // An arc that is the whole path, with an angle of its own, is no quarter: it has no legs to walk.
            TurnShape? turn = path.Count == 1 && _lines[path[0].LineId].Arc != null
                && (Angles.Any(angle => angle.References.Any(reference => reference.ElementId == path[0].LineId))
                    || sweep.MaxSegment > 0 && QuarterShape(_lines[path[0].LineId], normal) == null)
                ? CheckTurn(sweep, path[0], normal) : null;
            var slants = new List<bool>();
            var tangentBends = new HashSet<int>();
            bool tangentPending = false; // an arc of any turn has left the path: the next curve is the leg it runs on to
            bool Slanted(int index) => index >= 0 && index < path.Count && _lines[path[index].LineId] is { Arc: null } leg
                && Direction(leg) == null;
            if (turn != null)
            {
                steps.Add(turn.Tangent);
                legs.Add(-1);
                slants.Add(false);
            }
            for (int i = 0; i < path.Count && turn == null; i++)
            {
                var curve = path[i];
                var line = _lines[curve.LineId];
                if (i > 0 && !Joined(path[i - 1], curve)) throw Unsupported($"path of {sweep.Id}");
                if (line.Arc == null)
                {
                    // A leg along an axis, or one that leans in the plane of the path: its step is the axis it runs most along.
                    bool slanted = Slants(line, normal);
                    int along;
                    if (slanted)
                    {
                        int u = (normal + 1) % 3, v = (normal + 2) % 3;
                        along = Math.Abs(line.End[u] - line.Start[u]) >= Math.Abs(line.End[v] - line.Start[v]) ? u : v;
                    }
                    else if (Direction(line) is int axis && axis != normal) along = axis;
                    else throw Unsupported($"curve {line.Id}");
                    if (!(Math.Abs(line.Start[normal] - sweep.PathOrigin[normal]) <= Tolerance)) throw Unsupported($"curve {line.Id}");
                    var step = new FamilyStep(along, Math.Sign(line.End[along] - line.Start[along]) * (curve.Reversed ? -1 : 1));
                    // A line runs on from an arc as the arc leaves the path, and meets another line across it.
                    if (tangentPending)
                    {
                        // The arc of any turn runs on to a leg that is not parallel to the one before; that holds where the legs
                        // meet (see FamilySweepBuilder.Holds).
                        if (!slanted && !slants[^1]) throw Unsupported($"path of {sweep.Id}");
                        tangentPending = false;
                    }
                    else if (pending is { } left ? left != step
                        : steps.Count > 0 && steps[^1].Axis == step.Axis && !slanted && !slants[^1])
                        throw Unsupported($"path of {sweep.Id}");
                    steps.Add(step);
                    slants.Add(slanted);
                    legs.Add(i);
                    bends.Add(-1);
                    pending = null;
                    continue;
                }
                if (Slanted(i - 1) || Slanted(i + 1))
                {
                    if (Slanted(i - 1) && Slanted(i + 1)) throw Unsupported($"curve {line.Id} between two slanted legs");
                    // An arc next to a slanted leg turns through any angle: it is tangent to the legs before and after it, which
                    // the sketch holds by a constraint at each end, and no angle holds either end.
                    if (steps.Count == 0 || pending != null || tangentPending || i + 1 >= path.Count || _lines[path[i + 1].LineId].Arc != null
                        || AxisOf(Normal(line.Arc)) != normal
                        || !(Math.Abs(line.Arc.Center[normal] - sweep.PathOrigin[normal]) <= Tolerance)
                        || !(line.Arc.Radius > Tolerance) || HeldEnds(line).Any(end => end) && FixedBend(sweep, i, normal) == null
                        && ReadTurned(sweep, i, normal) == null)
                        throw Unsupported($"curve {line.Id}");
                    bends[^1] = i;
                    tangentBends.Add(i);
                    // An end of it without a constraint is one a hook holds, which FindTangentBends has checked or refuses.
                    tangents += Enumerable.Range(0, 2).Count(end => HasTangentJoin(line.Id, end));
                    if (tangentArc < 0) tangentArc = line.Id;
                    tangentPending = true;
                    continue;
                }
                var (starts, stops) = Tangents(line, curve.Reversed, normal);
                if (!(Math.Abs(line.Arc.Center[normal] - sweep.PathOrigin[normal]) <= Tolerance)) throw Unsupported($"curve {line.Id}");
                if (steps.Count == 0 || pending != null)
                {
                    // Nothing of the file runs up to the arc: the corner it rounds is that far on.
                    if (pending is { } left && left != starts) throw Unsupported($"path of {sweep.Id}");
                    steps.Add(starts);
                    slants.Add(false);
                    legs.Add(-1);
                    bends.Add(-1);
                }
                else if (steps[^1] != starts) throw Unsupported($"path of {sweep.Id}");
                bends[^1] = i;
                pending = stops;
                int held = CheckPathArc(sweep, curve, normal);
                if (held > 0 && tangentArc < 0) tangentArc = line.Id;
                tangents += held;
            }
            if (tangentPending) throw Unsupported($"path of {sweep.Id}");
            // A leg along no axis meets what is next to it at an arc tangent to both, and the line it lies on is read from the arc
            // beside it (see FindTangentBends). One that no arc rounds at either end is between corners the relations place and
            // meets its neighbours at mitres (an own leg); one with an arc at one end and a mitre at the other is not read.
            var own = new HashSet<int>();
            var pointed = new HashSet<int>();
            for (int leg = 0; leg < slants.Count; leg++)
            {
                if (!slants[leg]) continue;
                int rounded = 0, inner = 0;
                foreach (int corner in new[] { leg, leg + 1 })
                {
                    if (!sweep.Closed && (corner == 0 || corner >= steps.Count)) continue;
                    inner++;
                    if (bends[corner] < 0) continue;
                    if (!tangentBends.Contains(bends[corner])) throw Unsupported($"corner of curve {path[legs[leg]].LineId}");
                    rounded++;
                }
                if (rounded == 0) own.Add(leg);
                else if (rounded != inner)
                {
                    // A leg from a mitre to an arc: it starts at a corner of an axis leg and the arc that rounds its end is tangent to it.
                    // Any other leg with an arc at one end only (the arc at its start, a slanted leg or a path end at the mitre) is not read.
                    if (sweep.Closed || leg == 0 || leg + 1 >= steps.Count || bends[leg] >= 0 || bends[leg + 1] < 0
                        || slants[leg - 1] || legs[leg - 1] < 0)
                        throw Unsupported($"corner of curve {path[legs[leg]].LineId}");
                    pointed.Add(leg);
                }
            }
            if (pending is { } last && !sweep.Closed)
            {
                steps.Add(last);
                slants.Add(false);
                legs.Add(-1);
                bends.Add(-1);
            }
            if (sweep.Closed)
            {
                // A closed path meets at every corner, and its last corner is its first: an arc that ends the path rounds it, and
                // leaves the way the first leg runs. Two legs along one axis, or a slanted leg and one parallel to it, are caught
                // where the legs are measured (see FamilySweepBuilder.Holds).
                if (pending is { } closing)
                {
                    if (closing != steps[0]) throw Unsupported($"path of {sweep.Id}");
                    bends[0] = bends[^1];
                }
                bends.RemoveAt(bends.Count - 1);
                for (int i = 0; i < path.Count; i++)
                    if (!Joined(path[i], path[(i + 1) % path.Count])) throw Unsupported($"path of {sweep.Id}");
                for (int i = 0; i < steps.Count; i++)
                    if (bends[(i + 1) % steps.Count] < 0 && steps[i].Axis == steps[(i + 1) % steps.Count].Axis
                        && !slants[i] && !slants[(i + 1) % steps.Count])
                        throw Unsupported($"path of {sweep.Id}");
            }
            // The ends of the arcs that no angle holds are held by the tangent that each of them has to a leg: one constraint each.
            if (tangents > records.Constraints.Count(c => c.SketchId == sweep.PathSketchId && c.ClassName == TangentJoin))
                throw Unsupported($"curve {tangentArc}");
            if (tangents > 0) _tangentSketches.Add(sweep.PathSketchId);
            int onCurve = path.ToList().FindIndex(curve => curve.LineId == sweep.ProfileLine);
            if (onCurve < 0) throw Unrecognized($"path curve {sweep.ProfileLine} of {sweep.Id}");
            // The profile stands on a line, or on an arc at the end across which its plane is.
            var (on, onEnd) = (legs.IndexOf(onCurve), -1);
            if (turn != null) (on, onEnd) = (0, turn.Held);
            else if (_lines[sweep.ProfileLine].Arc != null)
            {
                var curve = path[onCurve];
                int corner = bends.IndexOf(onCurve), plane = AxisOf(sweep.ProfileNormal) ?? -1;
                // The legs either side of a bend that no quarter turn makes are what it runs between: its ends do not say.
                var (starts, stops) = corner > 0 && corner < steps.Count && tangentBends.Contains(onCurve) ? (steps[corner - 1], steps[corner])
                    : Tangents(_lines[curve.LineId], curve.Reversed, normal);
                if (plane == starts.Axis) (on, onEnd) = (corner - 1, curve.Reversed ? 1 : 0);
                else if (plane == stops.Axis) (on, onEnd) = (corner, curve.Reversed ? 0 : 1);
                else throw Unsupported($"profile plane of {sweep.Id}");
            }
            // A leg along no axis carries a profile that has been turned across the axis it runs most along. It stands where the leg
            // starts (see FamilySweep.ProfileAt), which is no corner of the path where an arc rounds the leg; a leg that has an arc at
            // one end and a mitre at the other has the corner there.
            if (slants[on] && !(sweep.Leveled && !pointed.Contains(on))) throw Unsupported($"profile of {sweep.Id} on a slanted leg");
            var shape = new SweepShape(normal, on, steps, legs, bends, onEnd) { Turn = turn, Slants = slants, Tangent = tangentBends, Own = own, Pointed = pointed };
            int across = shape.Along, side = 3 - normal - across;
            if (AxisOf(sweep.ProfileNormal) != across) throw Unsupported($"profile plane of {sweep.Id}");
            var onLine = _lines[sweep.ProfileLine];
            var onPoint = turn?.Span != null ? MidPoint(onLine, turn.Radial) : onEnd == 1 || slants[on] && path[onCurve].Reversed ? onLine.End : onLine.Start;
            // The model stands the profile at the middle of the arc: a file whose profile plane is elsewhere is not that sweep.
            if (turn?.Span != null && !(Math.Abs(sweep.ProfileOrigin[across] - onPoint[across]) <= Tolerance))
                throw Unsupported($"profile of {sweep.Id}");
            if (sweep.Loaded is { } loaded)
            {
                CheckLoaded(sweep, loaded, shape, onPoint, bent);
                return shape;
            }
            // The plane across the segment, then one along it in the plane of the path and one across that plane.
            var normals = sweep.ProfilePlanes.Select(plane => AxisOf(plane.Normal)).ToList();
            if (normals is not [int first, int second, int third] || first != across || second + third != normal + side
                || second != normal && second != side)
                throw Unsupported($"profile planes of {sweep.Id}");
            foreach (var plane in sweep.ProfilePlanes)
            {
                int axis = AxisOf(plane.Normal)!.Value;
                double? stands = axis == normal ? sweep.PathOrigin[normal] : axis == side ? onPoint[side] : null;
                if (stands is double at && !(Math.Abs(plane.Origin[axis] - at) <= Tolerance)
                    || !_profilePlanes.TryAdd(plane.ElementId, (sweep, plane)))
                    throw Unsupported($"profile plane {plane.ElementId} of {sweep.Id}");
            }
            if (sweep.Loops.Count == 0) throw Unsupported($"profile of {sweep.Id}");
            foreach (var loop in sweep.Loops)
            {
                bool arcs = loop.Any(curve => _lines.TryGetValue(curve.LineId, out var line) && (line.Arc != null || line.Ellipse != null));
                if (loop.Count < (arcs ? 2 : 3)) throw Unsupported($"profile of {sweep.Id}");
                foreach (var curve in loop)
                    if (!_lines.TryGetValue(curve.LineId, out var line) || line.SketchId != sweep.ProfileSketchId)
                        throw Unrecognized($"profile curve {curve.LineId} of {sweep.Id}");
                foreach (var curve in loop) CheckSwept(sweep, _lines[curve.LineId], across, bent);
                // Two curves no join makes one corner of: one such place at most, where they end together.
                int gaps = 0;
                for (int i = 0; i < loop.Count; i++)
                {
                    var (before, after) = (loop[(i + loop.Count - 1) % loop.Count], loop[i]);
                    if (Joined(before, after)) continue;
                    if (++gaps > 1) throw Unsupported($"profile of {sweep.Id}");
                    var (stop, start) = (_lines[before.LineId], _lines[after.LineId]);
                    var (a, b) = (before.Reversed ? stop.Start : stop.End, after.Reversed ? start.End : start.Start);
                    if (!Enumerable.Range(0, 3).All(c => Math.Abs(a[c] - b[c]) <= Tolerance))
                        throw new Refused("inconsistent", Text(sweep.Id));
                }
            }
            return shape;
        }

        /// <summary>The sweeps of a closed path round one circle become revolutions of their profile, each with the shape of its ring.</summary>
        private void SplitRings()
        {
            // One arc that ends where it starts is a closed path too, whether or not the file joins it to itself.
            bool Whole(FamilySketchLine line) => Enumerable.Range(0, 3).All(i => Math.Abs(line.Start[i] - line.End[i]) <= Tolerance);
            foreach (var sweep in _sweeps.Values.Where(sweep => sweep.Loaded == null && sweep.Path.Count is 1 or 2
                         && sweep.Path.All(curve => _lines.TryGetValue(curve.LineId, out var line) && line.Arc != null)
                         && (sweep.Closed || sweep.Path.Count == 1 && Whole(_lines[sweep.Path[0].LineId]))).ToList())
            {
                _sweeps.Remove(sweep.Id);
                var ring = CheckRing(sweep);
                _rings.Add(sweep.Id, ring);
                _revolutions.Add(sweep.Id, new FamilyRevolutionRecord(sweep.Id, sweep.ProfileSketchId, 0, 2 * Math.PI, sweep.ProfileOrigin,
                    sweep.ProfileNormal, null, sweep.Loops, ring.Circle.Id));
            }
        }

        /// <summary>A closed path that is one circle (one whole line, or two arcs that run once round it between them) in a plane
        /// across an axis, and a profile of closed loops in the plane across the path at a point <c>Way</c> radii from the centre
        /// along an axis of the plane of the circle, which holds the axis of the circle: the profile stands there rigidly as it
        /// goes round, which is the revolution of it about that axis. The three planes the profile is drawn from (the one it is in and
        /// one across each of the other axes) go through that point, which says where it stands and which side it is on; the profile
        /// must lie on that side of the axis. A path picked from the edges of a cap lies on that cap, as <see cref="CheckSweep"/> has it.</summary>
        private RingShape CheckRing(FamilySweepRecord sweep)
        {
            Refused NotRing() => Unsupported($"path of {sweep.Id}");
            var path = sweep.Path.Select(curve => _lines[curve.LineId]).ToList();
            if (path.Any(line => line.SketchId != sweep.PathSketchId)) throw Unrecognized($"path curve {path[0].Id} of {sweep.Id}");
            var arc = path[0].Arc!;
            if (AxisOf(Normal(arc)) is not int normal || !(arc.Radius > Tolerance) || !(arc.Radius < double.MaxValue)) throw NotRing();
            var copies = sweep.Path.Where(curve => records.EdgeCopies.ContainsKey(curve.LineId)).Select(curve => records.EdgeCopies[curve.LineId]).ToList();
            if (copies.Count > 0 && (copies.Count != path.Count || FamilyCapEdge.OneCap(copies, out _) is not { } cap
                || !_extrusions.TryGetValue(cap.ExtrusionId, out var capped) || AxisOf(capped.PlaneNormal) != normal
                || copies.Any(copy => !_lines.ContainsKey(copy.SourceLine)
                    || !capped.ProfileCurves.Values.Any(curve => curve.LineId == copy.SourceLine))))
                throw Unrecognized($"path of {sweep.Id} on edges");
            // The circle: the line itself, or the halves of one circle that the edges are copies of, whose centre and radius are one.
            var circle = copies.Count > 0 ? _lines[copies[0].SourceLine] : path[0];
            if (path.Any(line => !SameCircle(arc, line.Arc!) || Normal(line.Arc!).Zip(Normal(arc), (a, b) => a * b).Sum() < 0)
                || copies.Count > 0 && copies.Any(copy => _lines[copy.SourceLine].CircleId is not int id || id != circle.CircleId)
                // Two arcs drawn one by one have a centre and a radius each, which nothing keeps equal in a type.
                || copies.Count == 0 && path.Count > 1 && path.Any(line => line.CircleId is not int id || id != circle.CircleId))
                throw NotRing();
            // A closed arc is the whole circle, whatever angles its ends store.
            double travel = path.Sum(line => Enumerable.Range(0, 3).All(i => Math.Abs(line.Start[i] - line.End[i]) <= Tolerance)
                ? 2 * Math.PI : Math.Abs(line.Arc!.EndAngle - line.Arc.StartAngle));
            if (!(Math.Abs(travel - 2 * Math.PI) <= Tolerance)
                || path.Count == 2 && !(Joined(sweep.Path[0], sweep.Path[1]) && Joined(sweep.Path[1], sweep.Path[0])))
                throw NotRing();
            // The profile plane is across an axis of the plane of the circle and holds the axis of the circle.
            if (AxisOf(sweep.ProfileNormal) is not int across || across == normal
                || !(Math.Abs(sweep.ProfileOrigin[across] - arc.Center[across]) <= Tolerance))
                throw Unsupported($"profile plane of {sweep.Id}");
            int outward = 3 - normal - across;
            if (!sweep.ProfilePlanes.Select(plane => AxisOf(plane.Normal) ?? -1).Order().SequenceEqual([0, 1, 2])
                || AxisOf(sweep.ProfilePlanes[0].Normal) != across)
                throw Unsupported($"profile planes of {sweep.Id}");
            var onAxes = sweep.ProfilePlanes.ToDictionary(plane => AxisOf(plane.Normal)!.Value);
            double stands = onAxes[outward].Origin[outward] - arc.Center[outward];
            int way = Math.Sign(stands);
            if (way == 0 || !(Math.Abs(Math.Abs(stands) - arc.Radius) <= Tolerance)
                || !(Math.Abs(onAxes[across].Origin[across] - arc.Center[across]) <= Tolerance)
                || !(Math.Abs(onAxes[normal].Origin[normal] - arc.Center[normal]) <= Tolerance))
                throw Unsupported($"profile planes of {sweep.Id}");
            foreach (var plane in sweep.ProfilePlanes)
                if (!_profilePlanes.TryAdd(plane.ElementId, (sweep, plane)))
                    throw Unsupported($"profile plane {plane.ElementId} of {sweep.Id}");
            if (sweep.Loops.Count == 0) throw Unsupported($"profile of {sweep.Id}");
            foreach (var loop in sweep.Loops)
            {
                // The loop is closed where every curve ends at the start of the next, and lies on the one side of the axis the profile
                // stands on, all of the circle of an arc included.
                for (int i = 0; i < loop.Count; i++)
                    if (!Joined(loop[i], loop[(i + 1) % loop.Count])) throw Unsupported($"profile of {sweep.Id}");
                foreach (var line in loop.Select(curve => _lines[curve.LineId]))
                {
                    double nearest = line.Arc is { } own
                        ? way * (own.Center[outward] - arc.Center[outward]) - own.Radius
                        : Math.Min(way * (line.Start[outward] - arc.Center[outward]), way * (line.End[outward] - arc.Center[outward]));
                    if (!(nearest > Tolerance) || line.Ellipse != null) throw Unsupported($"profile of {sweep.Id}");
                }
            }
            return new(sweep, normal, across, outward, way, circle);
        }

        /// <summary>The coordinate of the ring plane of a sweep along its ring axis: the cap its path is on, or the sketch plane of the
        /// path.</summary>
        private int RingPlane(RingShape ring)
        {
            var sweep = ring.Sweep;
            if (!_sweepPlanes.TryGetValue(sweep.Id, out int node))
            {
                node = records.EdgeCopies.TryGetValue(sweep.Path[0].LineId, out var copy)
                    ? Cap(_extrusions[copy.ExtrusionId], copy.EndCap)
                    : PlaneNode(sweep.PathHost, sweep.PathOrigin[ring.Normal], ring.Normal, sweep.Id);
                _sweepPlanes.Add(sweep.Id, node);
            }
            return Root(node);
        }

        /// <summary>Where a plane a ring profile is drawn from is along an axis: the plane across the ring axis is that of the ring, the
        /// one across the outward axis is where the profile stands, a radius from the centre (<see cref="RingShape"/>), and the one
        /// the profile is drawn in has no place of its own to measure.</summary>
        private int OnRingPlane(RingShape ring, FamilyPlaneRecord plane, int axis, int source)
        {
            if (AxisOf(plane.Normal) != axis || axis == ring.Across) throw Unsupported($"plane {plane.ElementId} measured by {source}");
            if (axis == ring.Normal) return RingPlane(ring);
            bool added = !_keys.ContainsKey(("ringstand", ring.Sweep.Id));
            int centre = Centre(ring.Circle, ring.Out), radius = Radius(ring.Circle);
            int at = Keyed(("ringstand", ring.Sweep.Id), _nodes[centre].Stored + ring.Way * _nodes[radius].Stored, ring.Sweep.Id);
            if (added)
                _equations.Add(new Equation([(at, 1), (centre, -1), (radius, -ring.Way)], null, 1, 0, ring.Sweep.Id, false));
            return at;
        }

        /// <summary>The ring whose profile plane the segment <paramref name="segment"/> of a dimension is to, when it measures a curve
        /// of its profile from it; with the axis it holds.</summary>
        private (RingShape Ring, int Axis)? CarriedByRing(FamilyDimensionRecord dimension, int segment)
        {
            if (dimension.References.Count != dimension.SegmentFlags.Count + 1 || AxisOf(dimension.Axis) is not int axis) return null;
            foreach (var (plane, other) in new[] { (dimension.References[segment], dimension.References[segment + 1]),
                         (dimension.References[segment + 1], dimension.References[segment]) })
                if (_profilePlanes.TryGetValue(plane.ElementId, out var drawn) && _rings.TryGetValue(drawn.Sweep.Id, out var ring)
                    && _lines.TryGetValue(other.ElementId, out var line) && line.SketchId == ring.Sweep.ProfileSketchId)
                    return (ring, axis);
            // The plane its path lies on is the plane through the point the profile stands at, across the ring axis.
            foreach (var (plane, other) in new[] { (dimension.References[segment], dimension.References[segment + 1]),
                         (dimension.References[segment + 1], dimension.References[segment]) })
                if (_lines.TryGetValue(other.ElementId, out var curve) && _rings.Values.FirstOrDefault(ring =>
                        ring.Sweep.ProfileSketchId == curve.SketchId && ring.Sweep.PathHost?.ElementId == plane.ElementId
                        && ring.Normal == axis) is { } hosted)
                    return (hosted, axis);
            return null;
        }

        /// <summary>Whether a segment of a dimension keeps a curve of a ring profile on a plane through the point the profile stands at:
        /// an unlocked alignment, or an unlocked length of zero, that nothing labels or computes. The profile goes round with its
        /// path, and Revit kept such a curve on the plane in every type seen; of a length that is not zero nothing was seen.</summary>
        private bool StaysOnRingPlane(FamilyDimensionRecord dimension, int segment) =>
            dimension.ParameterIds[segment] == -1 && !dimension.DrivenSegments.Contains(segment)
            && dimension.SegmentFlags[segment] is not (FamilyRules.LockedSegmentFlag or FamilyRules.EqualLockedSegmentFlag)
            && (dimension.IsAlignment || !dimension.IsEquality && Math.Abs(dimension.SegmentValues[segment]) <= Tolerance)
            && CarriedByRing(dimension, segment) != null;

        /// <summary>A profile that nothing holds to the planes through its point along an axis of the ring stands where the file has
        /// it: a type that moves that point is refused.</summary>
        private void HoldRing(RingShape ring)
        {
            var carried = records.Dimensions.SelectMany(d => Enumerable.Range(0, d.SegmentFlags.Count)
                    .Where(i => d.ParameterIds[i] != -1 || StaysOnRingPlane(d, i)
                        || d.SegmentFlags[i] is FamilyRules.LockedSegmentFlag or FamilyRules.EqualLockedSegmentFlag)
                    .Select(i => CarriedByRing(d, i)))
                .OfType<(RingShape Ring, int Axis)>()
                .Where(held => held.Ring == ring).Select(held => held.Axis).ToHashSet();
            var plane = ring.Sweep.ProfilePlanes.First(p => AxisOf(p.Normal) == ring.Normal);
            var stands = ring.Sweep.ProfilePlanes.First(p => AxisOf(p.Normal) == ring.Out);
            if (!carried.Contains(ring.Normal)) _stays.Add(([OnRingPlane(ring, plane, ring.Normal, ring.Sweep.Id)], ring.Sweep.Id, false));
            // With its centre: held alone, the point would stand still and the circle move about it.
            if (!carried.Contains(ring.Out))
                _stays.Add(([OnRingPlane(ring, stands, ring.Out, ring.Sweep.Id), Centre(ring.Circle, ring.Out)], ring.Sweep.Id, false));
        }

        /// <summary>The profile of a ring is carried with its path as that of a sweep is (see <see cref="Carry"/>): an unlocked relation
        /// to a place of it from anywhere else holds nothing.</summary>
        private void CarryRing(RingShape ring, int[][][] corners)
        {
            var arcs = Curves(_revolutions[ring.Sweep.Id]).Where(line => line.Arc != null).ToList();
            var drawn = _lines.Values.Where(line => line.SketchId == ring.Sweep.ProfileSketchId).Select(line => line.Id).ToHashSet();
            var places = corners.SelectMany(loop => loop).SelectMany(corner => corner).Where(node => node >= 0)
                .Concat(arcs.SelectMany(line => new[] { Centre(line, ring.Normal), Centre(line, ring.Out) }))
                .Select(Root).Where(node => _nodes[node].Elements.All(drawn.Contains)).ToHashSet();
            var own = arcs.Select(Radius)
                .Append(OnRingPlane(ring, ring.Sweep.ProfilePlanes.First(plane => AxisOf(plane.Normal) == ring.Out), ring.Out, ring.Sweep.Id))
                .Append(RingPlane(ring)).Select(Root).Concat(places).ToHashSet();
            _equations.RemoveAll(equation => equation.IsWeak && equation.Terms.Any(term => places.Contains(Root(term.Node)))
                && !equation.Terms.All(term => own.Contains(Root(term.Node))));
        }

        /// <summary>The profile a loaded family draws, solved with the values the host gives it, and where its x and y go in the plane
        /// across the path. Its origin has to stand on the path and its axes along the side and the normal of the path.</summary>
        private void CheckLoaded(FamilySweepRecord sweep, FamilyLoadedProfile loaded, SweepShape shape, double[] onPoint, bool bent)
        {
            Refused NotPlaced() => Unsupported($"profile of {sweep.Id}");
            Refused Failed(RvtFamilyRefusal why) => Unsupported($"profile of {sweep.Id}: {why.Code} {why.Detail}");
            int normal = shape.Normal, side = 3 - normal - shape.Along;
            // The one plane the sweep keeps across its path for such a profile.
            if (sweep.ProfilePlanes is not [var plane] || AxisOf(plane.Normal) != shape.Along
                || !_profilePlanes.TryAdd(plane.ElementId, (sweep, plane)))
                throw Unsupported($"profile planes of {sweep.Id}");
            if (!(Math.Abs(loaded.Origin[normal] - sweep.PathOrigin[normal]) <= Tolerance)
                || !(Math.Abs(loaded.Origin[side] - onPoint[side]) <= Tolerance)
                || AxisOf(loaded.PlaneX) is not int first || AxisOf(loaded.PlaneY) is not int second
                || first + second != normal + side || first != normal && first != side)
                throw NotPlaced();
            double quarters = loaded.Angle / (Math.PI / 2), whole = Math.Round(quarters);
            if (!(Math.Abs(quarters - whole) <= Tolerance)) throw NotPlaced();
            int turned = (int)((whole % 4 + 4) % 4);
            // shortcut: a profile both mirrored and turned is refused, as no file shows which of the two comes first.
            if (loaded.Flipped && turned != 0) throw NotPlaced();
            // The family is placed by the point where the planes that define its origin cross.
            if (loaded.Records.Planes.Any(p => p.DefinesOrigin && (p.Origin.Length != 3 || AxisOf(p.Normal) is not int axis
                    || !(Math.Abs(p.Origin[axis]) <= Tolerance))))
                throw NotPlaced();

            // The family is solved as an extrusion of its loops: what holds their places there holds them here.
            var keys = new List<IReadOnlyList<int>>();
            var curves = new Dictionary<int, FamilyProfileCurve>();
            foreach (var loop in loaded.Loops)
            {
                keys.Add([.. Enumerable.Range(curves.Count, loop.Count)]);
                foreach (var curve in loop) curves.Add(curves.Count, curve);
            }
            var (drawn, slopes) = FixedSlopes(loaded);
            var (model, refusal) = FamilyModelBuilder.Build(drawn with
            {
                LinesAreShape = true, MadeJoints = [],
                Extrusions = [new(loaded.SketchId, loaded.SketchId, 0, 1, [0, 0, 0], [0, 0, 1], null, keys, curves,
                    new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>())],
            }, loaded: true);
            if (model == null) throw Failed(refusal!);
            // Where the sketch does not join the lines that end together, what moves one end is not known to move the other, unless
            // the profile is built without the join: each end is placed by the relations of the sketch, and the corner is closed in a
            // type only where they meet (see FamilyModel.Meetings).
            if (loaded.UnjoinedCorners > 0 && !model.Equations.All(e => e.ParameterId == null && e.SlopeParameterId == null))
            {
                (model, refusal) = FamilyModelBuilder.Build(drawn with
                {
                    LinesAreShape = true,
                    Extrusions = [new(loaded.SketchId, loaded.SketchId, 0, 1, [0, 0, 0], [0, 0, 1], null, keys, curves,
                        new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>())],
                }, loaded: true);
                if (model == null) throw Unsupported($"corners of the profile of {sweep.Id} no join makes ({refusal?.Detail})");
                // Each corner no join makes is one the reader made a join for, which the profile closes by where the ends are.
                if (model.Meetings.Count != loaded.UnjoinedCorners) throw Unsupported($"corners of the profile of {sweep.Id} no join makes");
            }
            // The host does not tell the instances of the family what its types give them.
            if (model.HeldPlanes is [var held, ..]) throw Unsupported(held.Detail);
            // What the host drives is what the host gives, whatever formula the family has for it (its other parameters follow); a
            // length the host does not drive may follow what it drives, and of several it drives a formula may tie one to another.
            // Then the profile is what the saved type gives, as the file stores it, in every type that gives the parameters the host
            // drives what the saved one does (see FamilyHeldPlane).
            var lengths = model.Equations.Select(e => e.ParameterId).OfType<long>().Concat(slopes).ToList();
            var formulas = loaded.Records.FormulaParameterIds;
            if (loaded.Parameters.Count > 0
                    && (!lengths.All(loaded.Parameters.ContainsKey) && lengths.Concat(loaded.Parameters.Keys).Any(formulas.Contains)
                        || loaded.Parameters.Count > 1 && loaded.Parameters.Keys.Any(formulas.Contains)))
            {
                string detail = $"formula of the profile of {sweep.Id}" + (loaded.FormulasNotRead is { } why ? $", not read: {why}" : "");
                _heldPlanes[sweep.Id] = new(sweep.Id, [.. loaded.Parameters.Values.Distinct().Order()], detail);
                // Where the formulas are read, and give nothing the host drives or give a length the host does not, they are
                // calculated for each type (see FamilyProfileValues, which refuses a type in which a formula and the host give one
                // parameter two numbers, or anything the two cannot be compared by, a text), and each length they give is a parameter of its own that a type is given.
                if (loaded.Formulas is { } calculated && (!loaded.Parameters.Keys.Any(formulas.Contains)
                    || lengths.Any(length => !loaded.Parameters.ContainsKey(length) && formulas.Contains(length))))
                {
                    var given = new Dictionary<long, long>();
                    foreach (long length in lengths.Where(length => !loaded.Parameters.ContainsKey(length) && formulas.Contains(length)).Distinct().Order())
                    {
                        given[length] = FamilyProfileFormulas.FirstSyntheticId + _calculated.Count;
                        _calculated[(sweep.Id, length)] = given[length];
                    }
                    _profileFormulas.Add(new(sweep.Id, calculated, loaded.Parameters, loaded.Values, given, detail) { Formulated = formulas });
                }
                // The one parameter the host drives has a formula, and the one length the profile is drawn with, which no formula
                // gives, is what that formula is of: Revit drew the profile at the size the host gives the parameter (every type of
                // a family compared), so the length is what makes the formula give that (see FamilyProfileValues).
                else if (loaded.Formulas is { } followed && loaded.Parameters.Count == 1 && formulas.Contains(loaded.Parameters.Keys.Single())
                    && lengths.Distinct().ToList() is [var own] && !loaded.Parameters.ContainsKey(own) && !formulas.Contains(own))
                {
                    long given = FamilyProfileFormulas.FirstSyntheticId + _calculated.Count;
                    _calculated[(sweep.Id, own)] = given;
                    _profileFormulas.Add(new(sweep.Id, followed, loaded.Parameters, loaded.Values, new Dictionary<long, long> { [own] = given }, detail)
                    {
                        Inverse = true,
                    });
                }
            }
            // The numbers of the host move the profile where nothing was compared with Revit, so every stay of it refuses, as
            // the stays laid into the host below do.
            var solved = FamilySolver.Solve(model with { Stays = [.. model.Stays.Select(stay => stay with { Verified = false })] }, loaded.Values);
            // A profile no parameter and no label slope gives anything has the one shape it was saved in, which its relations must
            // already meet: re-solved it stays, so what they leave free stands where it is stored, and only the relations check it.
            if (solved.Refusal is { Code: "underdetermined" } && model.Equations.All(e => e.ParameterId == null && e.SlopeParameterId == null))
            {
                model = model with { Variables = [.. model.Variables.Select(variable => variable with { Anchored = true })] };
                solved = FamilySolver.Solve(model with { Stays = [.. model.Stays.Select(stay => stay with { Verified = false })] }, loaded.Values);
            }
            if (solved.Positions is not { } positions) throw Failed(solved.Refusal!);
            if (FamilyContourChecks.Check(model, positions, loaded.Values) is { } broken) throw Failed(broken);
            // Turning a profile about its path would swap the semi-axes of a part of an ellipse: no such family is laid.
            if ((model.Extrusions[0].Arcs ?? []).Any(loop => loop.Any(arc => arc?.RadiusV != null)))
                throw Unsupported($"ellipse in the profile of {sweep.Id}");

            var (cos, sin) = turned switch { 0 => (1, 0), 1 => (0, 1), 2 => (-1, 0), _ => (0, -1) };
            int toFirst = Math.Sign(loaded.PlaneX[first]), toSecond = Math.Sign(loaded.PlaneY[second]);
            int[] x = [0, 0, 0], y = [0, 0, 0];
            x[first] = (loaded.Flipped ? -cos : cos) * toFirst;
            x[second] = sin * toSecond;
            y[first] = -sin * toFirst;
            y[second] = cos * toSecond;
            // The profile stands its offsets away from the point of the path along the axes of the plane the family was placed on
            // (before it is turned about that point): the side faces of every sweep with an offset and an angle are those of that.
            var shift = new double[3];
            for (int a = 0; a < 3; a++) shift[a] = loaded.Shift.X * loaded.PlaneX[a] + loaded.Shift.Y * loaded.PlaneY[a];
            // A parameter the host gives the offset moves the profile by it in each type; any other offset is the one the file has.
            var driven = new List<(long Parameter, double Value, double[] Along)>();
            foreach (var (property, own, along) in new[] { (BuiltInParameter.PROFILE_OFFSET_X, loaded.Shift.X, loaded.PlaneX), (BuiltInParameter.PROFILE_OFFSET_Y, loaded.Shift.Y, loaded.PlaneY) })
                if (!_profileFormulas.Any(formula => formula.SweepId == sweep.Id) && records.Associations.Where(a => a.ElementId == sweep.Id && a.ElementPropertyId == (long)property).Select(a => a.FamilyParameterId).Distinct().ToList() is [var parameter])
                {
                    double[] direction = [.. along];
                    for (int a = 0; a < 3; a++) shift[a] -= direction[a] * own;
                    driven.Add((parameter, own, direction));
                }
            // shortcut: no file shows which way a parameter moves a mirrored profile, so a mirrored one is not driven; lift it with a file that does.
            if (loaded.Flipped && driven.Count > 0) throw Unsupported($"offset of the mirrored profile of {sweep.Id} that a parameter gives");
            _laid.Add(sweep.Id, new(model, positions, x, y, shift, driven, slopes));
        }

        // An angle of a straight side of the profile holds its slope as a lock does where no type changes it. The parameters returned
        // are those of the labels that follow something the host drives: each type must give them what the file has. The profile
        // may be drawn at another type than the one the sweep uses: a label the symbol gives another angle than the drawn one stays.
        private static (FamilyRecords Records, List<long> Checked) FixedSlopes(FamilyLoadedProfile loaded)
        {
            var records = loaded.Records;
            var checks = new HashSet<long>();
            if (records.AngularDimensions is not { Count: > 0 } angles) return (records, []);
            var sides = records.Lines.Where(line => line.IsStraight && Direction(line) == null).Select(line => line.Id).ToHashSet();
            // Whether the label follows something the host drives; null where that is not known.
            bool? Follows(long parameter)
            {
                if (loaded.Parameters.ContainsKey(parameter)) return true;
                if (!records.FormulaParameterIds.Contains(parameter)) return false;
                if (loaded.Formulas is not { } read || read.Reporting.Contains(parameter)) return null;
                bool follows = false;
                foreach (long driven in loaded.Parameters.Keys)
                {
                    if (read.CalculatedFrom(driven) is not { } calculated) return null;
                    follows |= calculated.Contains(parameter);
                }
                return follows;
            }
            return (records with
            {
                AngularDimensions = [.. angles.Select(angle =>
                {
                    if (angle.ParameterId == -1 || angle.Driven || !IsReadAngle(angle)
                        || !angle.References.Any(r => sides.Contains(r.ElementId))
                        || Follows(angle.ParameterId) is not bool follows
                        || !loaded.Values.TryGetValue(angle.ParameterId, out double used) || !(Math.Abs(used - angle.Value) <= Tolerance))
                        return angle;
                    if (follows) checks.Add(angle.ParameterId);
                    return angle with { ParameterId = -1, SegmentFlags = FamilyRules.LockedSegmentFlag };
                })],
            }, [.. checks]);
        }

        /// <summary>The parameter of the host that gives the length <paramref name="own"/> of the profile: the one the host drives it with,
        /// or the one of its own that stands for what the formulas of the family give; null for a length that nothing gives.</summary>
        private long? Driver(FamilySweepRecord sweep, FamilyLoadedProfile loaded, long own) =>
            loaded.Parameters.TryGetValue(own, out long host) ? host : _calculated.TryGetValue((sweep.Id, own), out long given) ? given : null;

        /// <summary>The loops of the profile of a family where they stand across the path. The relations of the family go with
        /// them, under the parameters of the host that drive its own (the others keep the values the host holds for them), and each
        /// place of a loop is the place of the path plus the one the family gives.</summary>
        private (List<IReadOnlyList<FamilyVertex>> Loops, IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? Arcs) Lay(
            FamilySweepRecord sweep, List<FamilyVariable> variables, List<FamilyEquation> equations, Func<int, int> variable)
        {
            var (model, positions, x, y, shift, driven, slopes) = _laid[sweep.Id];
            var loaded = sweep.Loaded!;
            int offset = variables.Count;
            variables.AddRange(model.Variables.Select((own, i) => new FamilyVariable(positions[i], own.Anchored)));
            // The distance the host gives an offset is a place of its own, held to that parameter in every type.
            var offsets = new List<(int Variable, double[] Along)>();
            foreach (var (parameter, value, direction) in driven)
            {
                offsets.Add((variables.Count, direction));
                // An offset is signed: it is no length, which the checks of the forms refuse below zero.
                equations.Add(new([new(variables.Count, 1)], parameter, 1, 0, sweep.Id, IsOffset: true));
                variables.Add(new(value, false));
            }
            // The angle of a slope that follows the host: a type that gives it another one than the file has is refused.
            foreach (long slope in slopes)
            {
                // With no parameter to give it, the sweep already holds every type to what the saved one gives (see CheckLoaded).
                if (Driver(sweep, loaded, slope) is not long given) continue;
                equations.Add(new([new(variables.Count, 1)], given, 1, 0, sweep.Id, IsOffset: true));
                variables.Add(new(loaded.Values[slope], true));
            }
            // A group of the family that stays, stays where the host's saved type has it.
            _laidStays.AddRange(model.Stays.Select(stay => new FamilyStay([.. stay.Variables.Select(own => own + offset)], sweep.Id)));
            foreach (var equation in model.Equations)
            {
                // The angle of a label would have to be one the host gives, which is not read.
                if (equation.SlopeParameterId != null)
                    throw Unsupported($"angle of {equation.SourceElementId} in the profile of {sweep.Id}");
                double target = equation.ParameterId is long parameter ? equation.Sign * loaded.Values[parameter] : equation.Constant;
                // A weak one that the others override holds in no type.
                if (equation.IsWeak
                    && !(Math.Abs(equation.Terms.Sum(term => term.Coefficient * positions[term.Variable]) - target) <= Tolerance))
                    continue;
                long? given = equation.ParameterId is long id ? Driver(sweep, loaded, id) : null;
                equations.Add(equation with
                {
                    Terms = [.. equation.Terms.Select(term => term with { Variable = term.Variable + offset })],
                    ParameterId = given, Constant = given == null ? target : 0, SourceElementId = sweep.Id,
                });
            }
            var shape = _shapes[sweep.Id];
            int along = shape.Along, side = 3 - shape.Normal - along;
            int level = variable(SweepPlane(sweep)), run = variable(OnPath(sweep, side));
            var places = new Dictionary<(int Axis, int Own), int>();
            // The coordinate along an axis of the plane across the path of the point (u, v) of the family.
            int Place(int axis, int u, int v)
            {
                var (own, way) = x[axis] != 0 ? (u + offset, x[axis]) : (v + offset, y[axis]);
                if (places.TryGetValue((axis, own), out int found)) return found;
                int from = axis == shape.Normal ? level : run, place = variables.Count;
                variables.Add(new(variables[from].Stored + way * variables[own].Stored + shift[axis]
                    + offsets.Sum(item => item.Along[axis] * variables[item.Variable].Stored), false));
                equations.Add(new([new(place, 1), new(from, -1), new(own, -way), .. offsets.Where(item => item.Along[axis] != 0)
                    .Select(item => new FamilyTerm(item.Variable, -item.Along[axis]))], null, 1, shift[axis], sweep.Id));
                places.Add((axis, own), place);
                return place;
            }
            var drawn = model.Extrusions[0];
            // The ends of an arc of any turn are placed on its circle in the host as in the family, by the family's own variables.
            if ((drawn.Arcs ?? []).Any(loop => loop.Any(arc => arc is { Quarters: 0 })))
                _laidArcEnds.AddRange(model.ArcEnds.Select(end => end with
                {
                    U = end.U + offset, V = end.V + offset, CenterU = end.CenterU + offset, CenterV = end.CenterV + offset,
                    Radius = end.Radius + offset, SourceElementId = sweep.Id,
                    Span = end.Span is { } span ? span with { Variable = span.Variable + offset } : null,
                }));
            var loops = drawn.Loops.Select(loop => (IReadOnlyList<FamilyVertex>)loop.Select(corner =>
            {
                int Component(int axis) => axis == along ? -1 : Place(axis, corner.X, corner.Y);
                return new FamilyVertex(Component(0), Component(1), Component(2));
            }).ToList()).ToList();
            // A face of the profile that a dimension measures to is the place its corner has: on the leg the profile stands at, or on
            // the other legs the same distance from the path as that is from the one it stands at.
            foreach (var face in _laidFaces.Where(face => face.Sweep == sweep.Id))
            {
                var corner = drawn.Loops[face.Loop][face.Corner];
                int place = Place(face.Axis, corner.X, corner.Y), node = variable(face.Node);
                if (face.Path < 0) equations.Add(new([new(node, 1), new(place, -1)], null, 1, 0, sweep.Id));
                else equations.Add(new([new(node, 1), new(variable(face.Path), -1), new(place, -face.Sign), new(run, face.Sign)], null, 1, 0, sweep.Id));
            }
            FamilyVertex Vertex(FamilyVertex own) => new(Component(0, own), Component(1, own), Component(2, own));
            int Component(int axis, FamilyVertex own) => axis == along ? -1 : Place(axis, own.X, own.Y);
            foreach (var meeting in model.Meetings)
                (_laidGaps.TryGetValue(sweep.Id, out var gaps) ? gaps : _laidGaps[sweep.Id] = []).Add(new(Vertex(meeting.First), Vertex(meeting.Second)));
            // The line of a path that is an edge of this sweep is where the corners of the profile it is the edge of are, in every type.
            foreach (var (lineId, edge) in records.SweepEdges.Where(pair => pair.Value.Sweep == sweep.Id))
            {
                var edgeLine = _lines[lineId];
                int[] across = [.. Enumerable.Range(0, 3).Where(axis => axis != along)];
                int NodeOf(int end, int axis) => variable(Slot(edgeLine, end, axis));
                int At(int cornerIndex, int axis) => drawn.Loops[edge.Loop][cornerIndex] is var c ? Place(axis, c.X, c.Y) : -1;
                // Which corner each end of the edge is, as the file has the saved type: one pairing only.
                var pairings = edge.Cap ? new[] { (edge.First, edge.Second), (edge.Second, edge.First) } : [(edge.First, edge.First)];
                var fits = pairings.Where(pair => across.All(axis => Math.Abs(variables[NodeOf(0, axis)].Stored - variables[At(pair.Item1, axis)].Stored) <= Tolerance
                    && Math.Abs(variables[NodeOf(1, axis)].Stored - variables[At(pair.Item2, axis)].Stored) <= Tolerance)).ToList();
                if (fits.Count != 1) throw Unsupported($"edge {lineId} of the profile of {sweep.Id}");
                foreach (int axis in across)
                {
                    equations.Add(new([new(NodeOf(0, axis), 1), new(At(fits[0].Item1, axis), -1)], null, 1, 0, sweep.Id));
                    equations.Add(new([new(NodeOf(1, axis), 1), new(At(fits[0].Item2, axis), -1)], null, 1, 0, sweep.Id));
                }
            }
            // The file cuts each side of the sweep that an arc of the profile makes into the facets its faces say, alike along the path;
            // the family itself has no faces, so it cuts each quarter into three (Segment).
            int FacetsOf(int loop, int curve, int own)
            {
                var stored = loaded.Sides.Where(face => face.Value.ProfileLine == loaded.Loops[loop][curve].LineId
                        && !(_lines.TryGetValue(face.Value.PathLine, out var path) && path.Arc != null))
                    .Select(face => sweep.FaceFacets?.GetValueOrDefault(face.Key) ?? 0).Where(count => count > 0).Distinct().ToList();
                if (stored.Count > 1) throw Unsupported($"facets of curve {loaded.Loops[loop][curve].LineId} of the profile of {sweep.Id}");
                return stored.FirstOrDefault(own);
            }
            FamilyArcSegment? Turned(FamilyArcSegment? segment, int loopIndex, int curveIndex)
            {
                if (segment is not { } arc) return null;
                arc = arc with { Facets = FacetsOf(loopIndex, curveIndex, arc.Facets) };
                int first = (along + 1) % 3, second = (along + 2) % 3;
                var (u, v) = arc.StartQuarter switch { 0 => (1, 0), 1 => (0, 1), 2 => (-1, 0), _ => (0, -1) };
                return arc with
                {
                    CenterU = Place(first, arc.CenterU, arc.CenterV), CenterV = Place(second, arc.CenterU, arc.CenterV),
                    Radius = arc.Radius + offset,
                    // Mirrored, an arc turns the other way.
                    Way = arc.Way * (x[first] * y[second] - x[second] * y[first]),
                    StartQuarter = (u * x[first] + v * y[first], u * x[second] + v * y[second])
                        switch { (1, 0) => 0, (0, 1) => 1, (-1, 0) => 2, _ => 3 },
                };
            }
            return (loops, drawn.Arcs == null ? null
                : [.. drawn.Arcs.Select((loop, l) => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select((arc, i) => Turned(arc, l, i))])]);
        }

        private const string TangentJoin = "VarSketchTangentJoinConstrObj";
        private const string PointOnArc = "VarSketchPtOnArcConstrObj";

        private bool IsTangentDrawing(int sketch) => records.Constraints.Any(c => c.SketchId == sketch && c.ClassName == TangentJoin);
        private const string PerpendicularJoin = "VarSketchLSegPerpToLSegConstrObj";

        /// <summary>The way a quarter arc square to <paramref name="normal"/> runs where it starts and where it stops, as steps along
        /// the axes of its plane; the arc is run from its end when <paramref name="reversed"/>.</summary>
        private static (FamilyStep Start, FamilyStep End) Tangents(FamilySketchLine line, bool reversed, int normal)
        {
            var shape = Shape(line, normal);
            if (shape.Quarters != 1) throw Unsupported($"curve {line.Id}");
            var (from, to, way) = reversed ? (shape.EndDirection, shape.StartDirection, -shape.Way)
                : (shape.StartDirection, shape.EndDirection, shape.Way);
            // Seen from the end of the normal, a way of 1 turns the direction from the centre on by a quarter.
            FamilyStep Run((int U, int V) radial) =>
                radial.V != 0 ? new((normal + 1) % 3, -way * radial.V) : new((normal + 2) % 3, way * radial.U);
            return (Run(from), Run(to));
        }

        /// <summary>An arc of the path of a sweep is a quarter in the plane of the path, and each of its ends is held: at its angle,
        /// or tangent to a line of the path along the axis that the end runs along, which the sketch holds by a constraint of its own.
        /// What else may turn the arc about its centre when a length changes. Gives the number of ends the tangent holds.</summary>
        private int CheckPathArc(FamilySweepRecord sweep, FamilyProfileCurve curve, int normal)
        {
            var arc = _lines[curve.LineId];
            var (starts, stops) = Tangents(arc, curve.Reversed, normal);
            // Where the sketch stores tangents, they are what holds the ends, and the check of the constraints counts them.
            bool stored = records.Constraints.Any(c => c.SketchId == sweep.PathSketchId && c.ClassName == TangentJoin);
            if (!(Math.Abs(arc.Arc!.Center[normal] - sweep.PathOrigin[normal]) <= Tolerance)) throw Unsupported($"curve {arc.Id}");
            var held = HeldEnds(arc);
            var quarter = held.All(end => end) ? null : MeasuredQuarter(arc);
            int tangents = 0;
            for (int end = 0; end < 2; end++)
            {
                if (held[end]) continue;
                int axis = (end == (curve.Reversed ? 1 : 0) ? starts : stops).Axis;
                bool OnPath(int id) => sweep.Path.Any(c => c.LineId == id);
                bool Leg(int id) => OnPath(id) && _lines[id].Arc == null && Direction(_lines[id]) == axis;
                bool Meets(Func<int, bool> other) => records.Joints.Any(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1
                    && (j.LineId == arc.Id && j.End == end && other(j.OtherLineId) || j.OtherLineId == arc.Id && j.OtherEnd == end && other(j.LineId)));
                if (Meets(Leg))
                {
                    // A tangent constraint holds the end, unless the sketch has none and leaves the end no other place.
                    if (quarter == null && (stored || !(held[1 - end] && LockedRoundCorner(sweep, arc)))) tangents++;
                }
                // A dimension that keeps the arc a quarter stands for the angle and the tangent at an end: of a leg that meets
                // the arc there, or of the end of the path, which no curve meets.
                else if (quarter == null || Meets(OnPath)) throw Unsupported($"curve {arc.Id}");
            }
            if (quarter != null)
            {
                _turnAngles.Add(quarter);
                _quarters.Add((arc.Id, quarter));
            }
            return tangents;
        }

        /// <summary>Whether two locked unlabelled lengths keep an arc of a path a quarter turn of the radius it is drawn with:
        /// each from an end of the arc to the straight curve of the path joined at its other end, and of that radius. With one end
        /// held at its angle and both ends on their legs, the sketch then leaves the arc no other turn or radius.</summary>
        private bool LockedRoundCorner(FamilySweepRecord sweep, FamilySketchLine arc) => Enumerable.Range(0, 2).All(end =>
            records.Joints.Where(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1)
                .SelectMany(j => new[] { (j.LineId, j.End, Other: j.OtherLineId), (LineId: j.OtherLineId, End: j.OtherEnd, Other: j.LineId) })
                .Where(j => j.LineId == arc.Id && j.End == 1 - end && sweep.Path.Any(c => c.LineId == j.Other) && Direction(_lines[j.Other]) != null)
                .Any(j => records.Dimensions.Any(d => !d.IsAlignment && d.SegmentFlags is [FamilyRules.LockedSegmentFlag]
                    && d.DrivenSegments.Count == 0 && d.ParameterIds.All(id => id == -1)
                    && d.SegmentValues is [var length] && Math.Abs(Math.Abs(length) - arc.Arc!.Radius) <= Tolerance
                    && d.References.Count == 2 && d.References.Contains(new(arc.Id, 0, end)) && d.References.Contains(new(j.Other, 0, -1)))));

        /// <summary>The dimension of its own that holds an arc to a quarter: it measures between the two ends and is locked or
        /// labelled, not a report. Revit 2022 kept such an arc of a path as it is drawn, both ends in their directions, in every
        /// type, with no angle of the sketch and no tangent constraint at either end, the path ending at one of them.</summary>
        private FamilyAngularDimension? MeasuredQuarter(FamilySketchLine arc) =>
            Angles.Where(angle => angle.References.Any(reference => reference.ElementId == arc.Id)).ToList() is [var own]
            && !own.Driven && own.References.Count == 2 && own.References.Contains(new(arc.Id, 0, 0)) && own.References.Contains(new(arc.Id, 0, 1))
            && FamilyRules.IsKnownDimensionFlags(false, own.Flags)
            && (own.SegmentFlags == FamilyRules.LockedSegmentFlag || own.SegmentFlags == FamilyRules.UnlockedSegmentFlag && own.ParameterId != -1)
            && Math.Abs(own.Value - Math.PI / 2) <= Tolerance ? own : null;

        // A labelled quarter is a quarter in every type, or the type is refused: what else its value would turn is not known.
        private void RelateQuarterAngles()
        {
            foreach (var (arc, angle) in _quarters.Where(quarter => quarter.Angle.ParameterId != -1))
            {
                int node = Keyed(("quarterangle", arc), angle.Value, angle.Id);
                (_nodes[node].Length, _nodes[node].Anchored) = (true, true);
                _equations.Add(new([(node, 1)], angle.ParameterId, 1, 0, angle.Id, false));
            }
        }

        /// <summary>An arc that is the whole path of a sweep and has an angular dimension of its own that measures between its two
        /// ends and is read (it may have a label, a parameter that gives the angle in a type). The sketch holds one end at its angle,
        /// on an axis through the centre, and the profile stands there; nothing else places the other end, which the angle does,
        /// so nothing may be measured to it. The arc turns no more than half a turn.</summary>
        private TurnShape CheckTurn(FamilySweepRecord sweep, FamilyProfileCurve curve, int normal)
        {
            var line = _lines[curve.LineId];
            var arc = line.Arc!;
            if (AxisOf(Normal(arc)) != normal || !(Math.Abs(arc.Center[normal] - sweep.PathOrigin[normal]) <= Tolerance))
                throw Unsupported($"curve {line.Id}");
            var own = Angles.Where(angle => angle.References.Any(reference => reference.ElementId == line.Id)).ToList();
            if (own.Count == 0) return RadialTurn(line, normal);
            if (own is not [var angle] || angle.Driven || angle.References.Count != 2
                || !angle.References.Contains(new(line.Id, 0, 0)) || !angle.References.Contains(new(line.Id, 0, 1)))
                throw Unsupported($"curve {line.Id}");
            if (!FamilyRules.IsKnownDimensionFlags(false, angle.Flags))
                throw Unrecognized($"flags {angle.Flags} of dimension {Text(angle.Id)}");
            if (angle.SegmentFlags is not (FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag))
                throw Unrecognized($"segments of dimension {Text(angle.Id)}");
            // The profile stands where the sketch holds the arc at its angle; the other end follows from the angle.
            var held = HeldEnds(line);
            if (held[0] && held[1]) throw Unsupported($"curve {line.Id}");
            if (!held[0] && !held[1]) return SpanTurn(curve, line, normal, angle);
            int end = held[0] ? 0 : 1;
            var radial = Towards(line, normal, end == 0 ? arc.StartAngle : arc.EndAngle) ?? throw Unsupported($"curve {line.Id}");
            double turned = Math.Abs(arc.EndAngle - arc.StartAngle);
            if (!(turned > Tolerance && turned <= Math.PI + Tolerance)) throw Unsupported($"curve {line.Id}");
            if (!(Math.Abs(angle.Value - turned) <= Tolerance)) throw new Refused("inconsistent", Text(angle.Id));
            // Nothing else may place the end the angle gives: a join or a dimension to it would name a place the model does not follow.
            int far = 1 - end;
            if (records.Joints.Any(j => j.LineId == line.Id && j.End == far || j.OtherLineId == line.Id && j.OtherEnd == far)
                || records.Dimensions.Any(d => d.References.Contains(new(line.Id, 0, far))))
                throw Unsupported($"curve {line.Id}");
            var (tangent, centre) = TurnFrame(normal, Math.Sign(Normal(arc)[normal]), Math.Sign(arc.EndAngle - arc.StartAngle), end, radial);
            _turnAngles.Add(angle);
            _turnArcs.Add(line.Id);
            return new(line.Id, end, radial, angle, tangent, centre);
        }

        // An arc that is the whole path and has no dimension of its own: its angle is measured between two straight lines of its
        // sketch that run from one point to its two ends. That point has to be the centre (CheckRadialTurns). The end that lies on
        // an axis through the centre is where the profile stands, which no constraint of the arc holds but the other relations
        // imply (an assumed angle, see CheckUnheldEnds), and the angle places the other end.
        private TurnShape RadialTurn(FamilySketchLine line, int normal)
        {
            var arc = line.Arc!;
            bool JoinedTo(int one, int oneEnd, int other, int otherEnd) => records.Joints.Any(j =>
                j.LineId == one && j.End == oneEnd && j.OtherLineId == other && j.OtherEnd == otherEnd
                || j.LineId == other && j.End == otherEnd && j.OtherLineId == one && j.OtherEnd == oneEnd);
            var found = new List<(FamilyAngularDimension Angle, FamilySketchLine[] Radii, int[] Near)>();
            foreach (var angle in Angles)
            {
                if (angle.Driven || angle.References.Count != 2 || angle.References.Any(reference => reference is not { GeometryTag: 0, SubTag: -1 })
                    || !_lines.TryGetValue(angle.References[0].ElementId, out var first) || !_lines.TryGetValue(angle.References[1].ElementId, out var second)
                    || first.Id == second.Id || !first.IsStraight || !second.IsStraight || first.SketchId != line.SketchId || second.SketchId != line.SketchId)
                    continue;
                // The first line runs to the end of the arc that the sketch joins it to, the second to the other end.
                for (int end = 0; end < 2; end++)
                    for (int nearFirst = 0; nearFirst < 2; nearFirst++)
                        for (int nearSecond = 0; nearSecond < 2; nearSecond++)
                            if (JoinedTo(first.Id, 1 - nearFirst, line.Id, end) && JoinedTo(second.Id, 1 - nearSecond, line.Id, 1 - end)
                                && JoinedTo(first.Id, nearFirst, second.Id, nearSecond))
                                found.Add((angle, end == 0 ? [first, second] : [second, first], end == 0 ? [nearFirst, nearSecond] : [nearSecond, nearFirst]));
            }
            if (found is not [var (dimension, radii, near)]) throw Unsupported($"curve {line.Id}");
            if (!FamilyRules.IsKnownDimensionFlags(false, dimension.Flags)) throw Unrecognized($"flags {dimension.Flags} of dimension {Text(dimension.Id)}");
            if (dimension.SegmentFlags is not (FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag))
                throw Unrecognized($"segments of dimension {Text(dimension.Id)}");
            double turned = Math.Abs(arc.EndAngle - arc.StartAngle);
            if (!(turned > Tolerance && turned <= Math.PI + Tolerance)) throw Unsupported($"curve {line.Id}");
            if (!(Math.Abs(dimension.Value - turned) <= Tolerance)) throw new Refused("inconsistent", Text(dimension.Id));
            // Only the angle may place the end that is not held, and nothing but the line to it may meet it.
            var onAxis = Enumerable.Range(0, 2).Where(end => Towards(line, normal, end == 0 ? arc.StartAngle : arc.EndAngle) != null).ToList();
            if (onAxis is not [int held]) throw Unsupported($"curve {line.Id}");
            int far = 1 - held;
            if (records.Joints.Any(j => j.LineId == line.Id && j.End == far && j.OtherLineId != radii[far].Id
                    || j.OtherLineId == line.Id && j.OtherEnd == far && j.LineId != radii[far].Id)
                || records.Dimensions.Any(d => d.References.Contains(new(line.Id, 0, far)) || d.References.Any(reference => reference.ElementId == radii[far].Id)
                    || d.References.Contains(new(radii[held].Id, 0, 1 - near[held]))))
                throw Unsupported($"curve {line.Id}");
            var radial = Towards(line, normal, held == 0 ? arc.StartAngle : arc.EndAngle)!.Value;
            var (tangent, centre) = TurnFrame(normal, Math.Sign(Normal(arc)[normal]), Math.Sign(arc.EndAngle - arc.StartAngle), held, radial);
            _turnAngles.Add(dimension);
            _turnArcs.Add(line.Id);
            _radialTurns.Add((line, radii[0], near[0], radii[1], near[1]));
            return new(line.Id, held, radial, dimension, tangent, centre) { Assumed = true };
        }

        private readonly List<(FamilySketchLine Arc, FamilySketchLine First, int FirstNear, FamilySketchLine Second, int SecondNear)> _radialTurns = [];

        // The point the lines of an angle between the ends of an arc run from is its centre: both its places are those of the centre.
        private void CheckRadialTurns()
        {
            foreach (var (arc, first, firstNear, second, secondNear) in _radialTurns)
                foreach (int component in new[] { (AxisOf(Normal(arc.Arc!))!.Value + 1) % 3, (AxisOf(Normal(arc.Arc!))!.Value + 2) % 3 })
                {
                    Merge(Slot(first, firstNear, component), Centre(arc, component), arc.Id);
                    Merge(Slot(second, secondNear, component), Centre(arc, component), arc.Id);
                }
        }

        // An arc that is the whole path and that no end of is held at its angle, with the angle between its ends and an equality
        // about a plane through its centre (SpanOf): its ends are at half the angle either side of the direction across the plane,
        // so the profile stands at the middle of the arc, where the file draws it, and the arc runs both ways from it.
        private TurnShape SpanTurn(FamilyProfileCurve curve, FamilySketchLine line, int normal, FamilyAngularDimension angle)
        {
            var arc = line.Arc!;
            if (SpanOf(line, normal) is not { } span || span.Angle != angle || !(angle.Value > Tolerance && angle.Value <= Math.PI + Tolerance))
                throw Unsupported($"curve {line.Id}");
            // The middle is a quarter turn of the frame that follows the normal.
            var radial = ((int)Math.Round(Math.Cos(span.Mid)), (int)Math.Round(Math.Sin(span.Mid)));
            var (tangent, centre) = TurnFrame(normal, Math.Sign(Normal(arc)[normal]), Math.Sign(arc.EndAngle - arc.StartAngle) * (curve.Reversed ? -1 : 1),
                0, radial);
            _turnAngles.Add(angle);
            _turnArcs.Add(line.Id);
            _midDirections[line.Id] = radial;
            return new(line.Id, -1, radial, angle, tangent, centre, span);
        }

        // Whether a constraint holds the end of the arc tangent. A constraint that names no ends is counted by the sketch, as it
        // always was: it holds every end its sketch has a join for.
        private bool HasTangentJoin(int arc, int end) => records.Constraints.Any(c => c.ClassName == TangentJoin && c.SketchId == _lines[arc].SketchId
            && (c.Tangent is not { } t || t.FirstLineId == arc && t.FirstEnd == end || t.SecondLineId == arc && t.SecondEnd == end));

        // The joins of an end of an arc to a line of the same sketch, each of which a constraint that the two are tangent may hold:
        // but for an end that an angle holds, and one that a hook holds by its reference lines.
        private int TangentJoins(int sketch) => records.Joints.Where(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1
                && _lines.TryGetValue(j.LineId, out var one) && _lines.TryGetValue(j.OtherLineId, out var other)
                && one.SketchId == sketch && other.SketchId == sketch && (one.Arc != null) != (other.Arc != null)
                && !((one.Arc != null ? (one, j.End) : (other, j.OtherEnd)) is var (arc, arcEnd)
                    && (HeldEnds(arc)[arcEnd] || !HasTangentJoin(arc.Id, arcEnd) && _hookEnds.Any(hook => hook.Arc == arc.Id && hook.End == arcEnd))))
            .Select(j => (First: (j.LineId, j.End), Second: (j.OtherLineId, j.OtherEnd)))
            .Select(pair => pair.First.CompareTo(pair.Second) < 0 ? pair : (pair.Second, pair.First)).Distinct().Count();

        // A curve of the profile of a sweep: a straight line in its plane, or a quarter arc that the sketch cannot turn.
        private void CheckSwept(FamilySweepRecord sweep, FamilySketchLine line, int across, bool bent)
        {
            if (!(Math.Abs(line.Start[across] - sweep.ProfileOrigin[across]) <= Tolerance
                    && Math.Abs(line.End[across] - sweep.ProfileOrigin[across]) <= Tolerance))
                throw Unsupported($"curve {line.Id}");
            if (line.Ellipse != null)
            {
                CheckEllipse(line, across);
                return;
            }
            if (line.Arc == null)
            {
                if (Direction(line) is int along ? along == across : !Slants(line, across)) throw Unsupported($"curve {line.Id}");
                return;
            }
            // An arc of no whole quarters runs between the corners of the profile along a straight path, as in an extrusion; round
            // an arc of the path its faces are not cut that way, so there it is refused as before.
            if (!bent && QuarterShape(line, across) == null && !records.LinesAreShape && TurnsAnyWay(line, across))
            {
                _anyTurn.Add(line.Id);
                if (SpanOf(line, across) is { } span && _spanArcs.TryAdd(line.Id, span)) _spanAngles.Add(span.Angle);
                return;
            }
            Shape(line, across);
            if (line.CircleId != null)
            {
                if (!IsHalfOfCircle(line)) throw Unrecognized($"circle of curve {line.Id}");
                return;
            }
            // An end the sketch holds at its angle keeps the arc from turning; the other must be placed along both axes of the
            // profile, by a join to a line across the axis or by a lock.
            var held = HeldEnds(line);
            bool Across(int id, int axis) => _lines.TryGetValue(id, out var other) && Direction(other) is int along && along != axis;
            bool Placed(int end, int axis) => records.Joints.Any(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1
                    && (j.LineId == line.Id && j.End == end && Across(j.OtherLineId, axis)
                        || j.OtherLineId == line.Id && j.OtherEnd == end && Across(j.LineId, axis)))
                || records.Dimensions.Any(d => (d.IsAlignment || d.SegmentFlags.All(f => f == FamilyRules.LockedSegmentFlag))
                    && AxisOf(d.Axis) == axis && d.References.Contains(new(line.Id, 0, end)));
            if (!held.Any(end => end)) throw Unsupported($"curve {line.Id}");
            // The end of an arc that no angle holds and the sketch places along one axis only stays on the line it is joined to when
            // the circle touches that line there, square to the radius, and the sketch keeps the line along an axis: the circle,
            // whose radius and held end are known, meets the line where the file draws that end, which is what an arc of any turn is.
            bool Follows(int end) => records.Joints.Where(j => j.End is 0 or 1 && j.OtherEnd is 0 or 1)
                .Select(j => j.LineId == line.Id && j.End == end ? (Id: j.OtherLineId, End: j.OtherEnd)
                    : j.OtherLineId == line.Id && j.OtherEnd == end ? (Id: j.LineId, End: j.End) : (Id: -1, End: -1))
                .Any(other => _lines.TryGetValue(other.Id, out var joined) && joined.IsStraight && joined.SketchId == line.SketchId
                    && KeepsItsAxis(joined, across) && IsTangentAt(line, line.Arc!, end, joined, other.End));
            bool follows = false;
            foreach (int end in Enumerable.Range(0, 2).Where(end => !held[end]
                         && !(Placed(end, (across + 1) % 3) && Placed(end, (across + 2) % 3))))
            {
                if (!Follows(end) || !TurnsAnyWay(line, across)) throw Unsupported($"curve {line.Id}");
                follows = true;
            }
            if (follows) _anyTurn.Add(line.Id);
        }

        /// <summary>The coordinate of the sketch plane of the path of a sweep along its normal.</summary>
        private int SweepPlane(FamilySweepRecord sweep)
        {
            int normal = _shapes[sweep.Id].Normal;
            if (!_sweepPlanes.TryGetValue(sweep.Id, out int node))
            {
                // A path on the edges of a cap lies where that cap does, as the extrusion places it.
                node = records.SweepEdges.TryGetValue(sweep.Path[0].LineId, out var onSweep) ? SweepEdgePlane(sweep, onSweep, normal)
                    : sweep.Path.Any(curve => records.SideEdges.ContainsKey(curve.LineId)) ? Slot(_lines[sweep.Path[0].LineId], -1, normal)
                    : records.EdgeCopies.TryGetValue(sweep.Path[0].LineId, out var copy)
                    ? Cap(_extrusions[copy.ExtrusionId], copy.EndCap)
                    : PlaneNode(sweep.PathHost, sweep.PathOrigin[normal], normal, sweep.Id);
                _sweepPlanes.Add(sweep.Id, node);
            }
            return Root(node);
        }

        /// <summary>Where the plane a path lies in is when the path is an edge of a sweep: the cap of that sweep along its axis, or the
        /// place of the edge across the other two where it runs along the sweep.</summary>
        private int SweepEdgePlane(FamilySweepRecord picker, FamilySweepEdge edge, int normal)
        {
            var source = _sweeps[edge.Sweep];
            var line = _lines[source.Path[0].LineId];
            int along = _shapes[edge.Sweep].Along;
            if (!edge.Cap) return Slot(_lines[picker.Path[0].LineId], -1, normal);
            return Slot(line, edge.AtEnd == source.Path[0].Reversed ? 0 : 1, along);
        }

        // A plane a profile is drawn from: the one in the plane of the path is its sketch plane, and the other along the path
        // runs where the segment the profile stands on does.
        private int OnProfilePlane(FamilySweepRecord sweep, FamilyPlaneRecord plane, int axis, int source)
        {
            if (_rings.TryGetValue(sweep.Id, out var ring)) return OnRingPlane(ring, plane, axis, source);
            var shape = _shapes[sweep.Id];
            if (AxisOf(plane.Normal) != axis || axis == shape.Along) throw Unsupported($"plane {plane.ElementId} measured by {source}");
            return axis == shape.Normal ? SweepPlane(sweep) : OnPath(sweep, axis);
        }

        // An unlocked dimension that names no parameter and only measures between the curves of the profile of a stored sweep and the
        // planes that profile is drawn from holds nothing: the profile is carried with its path as one piece, so those stand as they were
        // drawn wherever the path stays. A type that moves the path is refused with the places of the path.
        private bool OnlyShowsInStoredProfile(FamilyDimensionRecord dimension)
        {
            if (!dimension.OnlyShows) return false;
            foreach (var form in records.StoredForms.Values.Where(form => form.Sweep != null))
                if (dimension.References.All(reference => _lines.TryGetValue(reference.ElementId, out var line) && line.SketchId == form.Sweep!.ProfileSketchId
                        || _storedProfilePlanes.TryGetValue(reference.ElementId, out var plane) && plane.Sweep.Id == form.Id))
                    return true;
            return false;
        }

        // A plane the profile of a stored sweep is drawn from runs through the point of the path the profile stands at: along its own
        // axis it is where the line the profile stands on is, at the end of it that lies in the plane (at either where both do).
        private int OnStoredProfilePlane(FamilySweepRecord sweep, FamilyPlaneRecord plane, int axis, int source)
        {
            if (AxisOf(plane.Normal) != axis || plane.Origin.Length != 3 || !_lines.TryGetValue(sweep.ProfileLine, out var line))
                throw Unsupported($"plane {plane.ElementId} measured by {source}");
            bool In(double[] end) => Math.Abs(end[axis] - plane.Origin[axis]) <= Tolerance;
            return In(line.Start) ? Slot(line, 0, axis) : In(line.End) ? Slot(line, 1, axis) : throw Unsupported($"plane {plane.ElementId} measured by {source}");
        }

        // Where the profile of a sweep stands along an axis of the plane of the path: the place of the line it stands on, or of the
        // end of the arc it stands at.
        private int OnPath(FamilySweepRecord sweep, int axis) => _shapes[sweep.Id].Turn is { Span: not null }
            ? MidNode(_lines[sweep.ProfileLine], axis)
            // A profile turned across a slanted leg (see FamilyProfileLevel) stands where the leg starts, the point it was turned about.
            : sweep.Leveled ? Slot(_lines[sweep.ProfileLine], sweep.Path.First(curve => curve.LineId == sweep.ProfileLine).Reversed ? 1 : 0, axis)
            : Slot(_lines[sweep.ProfileLine], _shapes[sweep.Id].OnEnd, axis);

        // The middle of an arc that is the whole path, where the profile stands (TurnShape.Span): the centre plus the radius in the
        // direction from the centre to it, in the plane of the arc and, along its normal, in the plane of the path.
        private static double[] MidPoint(FamilySketchLine line, (int U, int V) radial)
        {
            int normal = AxisOf(Normal(line.Arc!))!.Value;
            double[] at = [.. line.Arc!.Center];
            at[(normal + 1) % 3] += radial.U * line.Arc.Radius;
            at[(normal + 2) % 3] += radial.V * line.Arc.Radius;
            return at;
        }

        private int MidNode(FamilySketchLine line, int axis) =>
            Keyed(("turnmid", line.Id, axis), MidPoint(line, _midDirections[line.Id])[axis], line.Id);

        /// <summary>The coordinate of a side face of a sweep along its normal: of the line of the profile it is swept from, on the
        /// segment the profile is drawn on or at the same height of the path; on another segment, as far from it as the line is
        /// from the one the profile is on.</summary>
        private int OnSweep(FamilySweepRecord sweep, FamilyReference reference, int axis, int source)
        {
            var shape = _shapes[sweep.Id];
            var unknown = Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {sweep.Id}");
            // The faces of a sweep along an arc of another angle than a quarter are not placed by anything the model follows, but for
            // a flat side face square to the normal of the plane of the path: it is swept by a line of the profile that lies across the
            // plane, and the one line of the profile at the level the file stores the face at is that line (the numbers of a face
            // history do not always name the lines of the sketch).
            if (shape.Turn != null)
            {
                if (reference.SubTag == -1 && axis == shape.Normal && sweep.Loaded == null && sweep.SideFaces.ContainsKey(reference.GeometryTag)
                    && sweep.Levels.TryGetValue(reference.GeometryTag, out var level) && level.Axis == shape.Normal
                    && Curves(sweep).Where(line => line.Arc == null && line.Ellipse == null && Direction(line) is int along && along != shape.Normal
                        && Math.Abs(_nodes[Root(Slot(line, -1, axis))].Stored - level.At) <= Tolerance).ToList() is [var swept])
                    return Slot(swept, -1, axis);
                throw unknown;
            }
            // The face at an end of a path that does not close lies across the segment there, through the corner the path starts or
            // stops at: along that segment it is where the corner is, and across it it is no place.
            if (reference.SubTag == -1 && !sweep.Closed && sweep.EndFaces?.TryGetValue(reference.GeometryTag, out bool atEnd) == true)
            {
                var edge = sweep.Path[atEnd ? sweep.Path.Count - 1 : 0];
                // A face across a leg along no axis is not across an axis, and nothing places it.
                if (shape.Slants[atEnd ? shape.Steps.Count - 1 : 0]) throw unknown;
                return shape.Steps[atEnd ? shape.Steps.Count - 1 : 0].Axis == axis
                    ? Slot(_lines[edge.LineId], atEnd == edge.Reversed ? 0 : 1, axis) : throw unknown;
            }
            if (sweep.Loaded is { } loaded)
            {
                int bottom = OnLoadedSweep(sweep, loaded, shape, reference, axis, unknown);
                // A face of a swept blend is the one face of both profiles only where they put it at one place; a type that parts them
                // leans it, which nothing measures to. Only a check: it takes no part in the solution.
                if (records.LoadedBlends.FirstOrDefault(blend => blend.Bottom == sweep.Id) is { } blend)
                {
                    int top = OnSweep(_sweeps[blend.Top], reference, axis, source);
                    if (_keys.TryAdd(("blendface", sweep.Id, reference.GeometryTag, axis), bottom))
                        _equations.Add(new([(top, 1), (bottom, -1)], null, 1, 0, sweep.Id, true, MustHold: true));
                }
                return bottom;
            }
            if (reference.SubTag is 0 or 1 && sweep.EdgeRuns.TryGetValue(reference.GeometryTag, out var run))
                return OnEdgeEnd(sweep, run, reference.SubTag, axis, unknown);
            if (reference.SubTag != -1 || !sweep.SideFaces.TryGetValue(reference.GeometryTag, out var face)
                || !Curves(sweep).Any(line => line.Id == face.ProfileLine)) throw unknown;
            var profile = _lines[face.ProfileLine];
            // A face along an arc of the path is no leg of it: nothing measures to one.
            int onCurve = sweep.Path.ToList().FindIndex(curve => curve.LineId == face.PathLine);
            int segment = onCurve < 0 ? -1 : shape.Legs.ToList().IndexOf(onCurve);
            if (segment < 0 || shape.Slants[segment] || Direction(profile) is not int along) throw unknown;
            // A line across the plane of the path makes faces level with that plane.
            if (along != shape.Normal) return axis == shape.Normal ? Slot(profile, -1, axis) : throw unknown;
            var (offset, way) = FamilySweepBuilder.Side(shape.Normal, shape.Steps[segment]);
            if (axis != offset) throw unknown;
            if (segment == shape.On) return Slot(profile, -1, axis);
            var (_, onWay) = FamilySweepBuilder.Side(shape.Normal, shape.Steps[shape.On]);
            int across = 3 - shape.Normal - shape.Along;
            int drawn = Slot(profile, -1, across), onPath = OnPath(sweep, across);
            int path = Slot(_lines[face.PathLine], -1, axis);
            // How far to the side of the path the line is drawn, which is a length: it ties no axis to another.
            bool added = !_keys.ContainsKey(("sweepoffset", sweep.Id, profile.Id));
            int distance = Keyed(("sweepoffset", sweep.Id, profile.Id), onWay * (_nodes[drawn].Stored - _nodes[onPath].Stored), sweep.Id);
            if (added)
            {
                _nodes[distance].Length = true;
                _equations.Add(new([(distance, 1), (drawn, -onWay), (onPath, onWay)], null, 1, 0, sweep.Id, false));
            }
            added = !_keys.ContainsKey(("sweepface", sweep.Id, profile.Id, face.PathLine));
            int node = Keyed(("sweepface", sweep.Id, profile.Id, face.PathLine), _nodes[path].Stored + way * _nodes[distance].Stored, sweep.Id);
            if (added) _equations.Add(new([(node, 1), (path, -1), (distance, -way)], null, 1, 0, sweep.Id, false));
            return node;
        }

        /// <summary>The coordinate along <paramref name="axis"/> of the end of an edge that runs along the leg <paramref name="run"/> of a
        /// path: sub 0 and 1 name the ends in the edge's stored direction, not the traversal of the chain. The edge is swept from a point of the
        /// profile, which is square to the leg, so across the leg the edge ends where the leg does; that holds at an end the path
        /// stops at and at one that an arc follows on, where the section stays square to the leg, but not at a corner of two legs,
        /// which is a mitre. Which end the file means is checked by the relation that holds the place, against the saved type.</summary>
        private int OnEdgeEnd(FamilySweepRecord sweep, FamilyProfileCurve run, int sub, int axis, Refused unknown)
        {
            int index = sweep.Path.ToList().FindIndex(curve => curve.LineId == run.LineId);
            if (sweep.Closed || index < 0 || _lines[run.LineId] is not { Arc: null, IsStraight: true } leg || Direction(leg) != axis) throw unknown;
            int end = run.Reversed ? 1 - sub : sub;
            bool atEnd = (end == 1) != sweep.Path[index].Reversed;
            int neighbour = atEnd ? index + 1 : index - 1;
            if (neighbour >= 0 && neighbour < sweep.Path.Count && _lines[sweep.Path[neighbour].LineId].Arc == null) throw unknown;
            return Slot(leg, end, axis);
        }

        /// <summary>The coordinate of a side face of a sweep whose profile a loaded family draws, as <see cref="OnSweep"/> places that
        /// of a profile of the host: the line of the profile family is at the same distance from the point of the path the profile
        /// stands at in every type, so that is a number. Only a profile that stands as it was saved has one; a profile that a
        /// parameter or the slope of a label gives anything is refused.</summary>
        private int OnLoadedSweep(FamilySweepRecord sweep, FamilyLoadedProfile loaded, SweepShape shape, FamilyReference reference,
            int axis, Refused unknown)
        {
            var (model, positions, x, y, shift, driven, _) = _laid[sweep.Id];

            // Where a parameter moves the profile, the face is tied to the corner of the profile as it is laid (LaidFace), which the
            // family places by its own relations in each type; else the profile is the one it was saved as, so a face is a number.
            bool moves = !model.Equations.All(e => e.ParameterId == null && e.SlopeParameterId == null);
            // An offset a parameter gives moves the profile by itself: only the corner of the profile as laid follows it.
            if (driven.Count > 0 && !moves) throw unknown;
            if (reference.SubTag != -1 || !loaded.Sides.TryGetValue(reference.GeometryTag, out var face)
                || !moves && !model.Variables.Select((variable, i) => Math.Abs(variable.Stored - positions[i]) <= Tolerance).All(same => same)
                || loaded.Records.Lines.FirstOrDefault(line => line.Id == face.ProfileLine) is not { IsStraight: true, Arc: null } line)
                throw unknown;
            // Which axis of the host each axis of the family goes to, and the way.
            int[] hostAxis = [Array.FindIndex(x, c => c != 0), Array.FindIndex(y, c => c != 0)];
            if (hostAxis.Any(a => a < 0 || a == shape.Along) || hostAxis[0] == hostAxis[1]) throw unknown;
            int[] way = [x[hostAxis[0]], y[hostAxis[1]]];
            int ownAlong = Math.Abs(line.Start[1] - line.End[1]) <= Tolerance ? 0 : Math.Abs(line.Start[0] - line.End[0]) <= Tolerance ? 1 : -1;
            if (ownAlong < 0) throw unknown;
            int ownAcross = 1 - ownAlong, across = hostAxis[ownAcross];
            int[]? corner = null;
            if (moves)
                for (int at = 0; at < loaded.Loops.Count && corner == null; at++)
                    for (int i = 0; i < loaded.Loops[at].Count; i++)
                        if (loaded.Loops[at][i].LineId == face.ProfileLine) { corner = [at, i]; break; }
            if (moves && corner == null) throw unknown;
            // How far the line is from the point of the path the profile stands at, along the axis it is across: where the family
            // draws it at the type the file was saved at.
            double offset = way[ownAcross] * (corner is [var loop, var at2]
                ? positions[ownAcross == 0 ? model.Extrusions[0].Loops[loop][at2].X : model.Extrusions[0].Loops[loop][at2].Y]
                : line.Start[ownAcross]) + shift[across];
            int onCurve = sweep.Path.ToList().FindIndex(curve => curve.LineId == face.PathLine);
            int segment = onCurve < 0 ? -1 : shape.Legs.ToList().IndexOf(onCurve);
            if (segment < 0 || shape.Slants[segment]) throw unknown;
            string key = "loadedface";
            // A line across the plane of the path makes faces level with that plane.
            if (hostAxis[ownAlong] != shape.Normal)
            {
                if (axis != shape.Normal || across != shape.Normal) throw unknown;
                int level = SweepPlane(sweep);
                int levelNode = Keyed((key, sweep.Id, face.ProfileLine, face.PathLine), _nodes[Root(level)].Stored + offset, sweep.Id);
                AddOnce(levelNode, [(levelNode, 1), (level, -1)], offset, -1, 0);
                return levelNode;
            }
            var (sideAxis, sideWay) = FamilySweepBuilder.Side(shape.Normal, shape.Steps[segment]);
            int acrossOn = 3 - shape.Normal - shape.Along;
            if (axis != sideAxis || across != acrossOn) throw unknown;
            if (segment == shape.On)
            {
                int onPath = OnPath(sweep, axis);
                int node = Keyed((key, sweep.Id, face.ProfileLine, face.PathLine), _nodes[Root(onPath)].Stored + offset, sweep.Id);
                AddOnce(node, [(node, 1), (onPath, -1)], offset, -1, 0);
                return node;
            }
            var (_, onWay) = FamilySweepBuilder.Side(shape.Normal, shape.Steps[shape.On]);
            double distance = onWay * offset;
            int path = Slot(_lines[face.PathLine], -1, axis);
            int faceNode = Keyed((key, sweep.Id, face.ProfileLine, face.PathLine), _nodes[Root(path)].Stored + sideWay * distance, sweep.Id);
            AddOnce(faceNode, [(faceNode, 1), (path, -1)], sideWay * distance, path, sideWay * onWay);
            return faceNode;

            // The node is tied to the node it hangs from once, however many dimensions measure to the face.
            void AddOnce(int node, List<(int, double)> terms, double constant, int hangsFrom, int sign)
            {
                if (!_loadedFaces.Add((sweep.Id, face.ProfileLine, face.PathLine))) return;
                if (corner != null) _laidFaces.Add(new(sweep.Id, corner[0], corner[1], across, node, hangsFrom, sign));
                else _equations.Add(new(terms, null, 1, constant, sweep.Id, false));
            }
        }

        /// <summary>The corners of the path of a sweep, their coordinate along its normal that of its sketch plane, the corners
        /// of the loops of its profile, and the corners no join closes.</summary>
        private PlacedSweep PlaceSweep(FamilySweepRecord sweep)
        {
            var shape = _shapes[sweep.Id];
            int plane = SweepPlane(sweep);
            // The path lies in its sketch plane, wherever that goes.
            foreach (var curve in sweep.Path)
            {
                var line = _lines[curve.LineId];
                if (line.Arc == null) Merge(Slot(line, -1, shape.Normal), plane, sweep.Id);
                else for (int end = 0; end < 2; end++) Merge(Slot(line, end, shape.Normal), plane, sweep.Id);
                // An edge along a sweep runs as far as that sweep does.
                if (records.SweepEdges.TryGetValue(curve.LineId, out var onSweep) && !onSweep.Cap)
                {
                    var source = _sweeps[onSweep.Sweep];
                    var sourceLine = _lines[source.Path[0].LineId];
                    int axisOf = _shapes[onSweep.Sweep].Along;
                    for (int end = 0; end < 2; end++)
                        Merge(Slot(line, end, axisOf), Slot(sourceLine, onSweep.Backward == source.Path[0].Reversed ? end : 1 - end, axisOf), sweep.Id);
                }
                // A side edge of an extrusion runs from cap to cap; its place across is that of the cap edges it meets.
                if (records.SideEdges.TryGetValue(curve.LineId, out var side))
                {
                    var owner = _extrusions[side.ExtrusionId];
                    int across = AxisOf(owner.PlaneNormal)!.Value;
                    for (int end = 0; end < 2; end++) Merge(Slot(line, end, across), Cap(owner, end == 0 == side.Backward), sweep.Id);
                }
                // The edge of a line is where the line is along the axes of the plane of the cap, whatever moves it.
                if (records.EdgeCopies.TryGetValue(curve.LineId, out var copy))
                {
                    var owner = _extrusions[copy.ExtrusionId];
                    int across = AxisOf(owner.PlaneNormal)!.Value;
                    for (int axis = 0; axis < 3; axis++)
                        if (axis != across)
                            for (int end = 0; end < 2; end++)
                                Merge(Slot(line, end, axis), Slot(_lines[copy.SourceLine], end, axis), sweep.Id);
                    // An arc that is picked is the circle of the arc it is the edge of.
                    if (line.Arc != null) Merge(Radius(line), Radius(_lines[copy.SourceLine]), sweep.Id);
                }
            }
            int[] Corner(FamilyProfileCurve curve, int end, int skipped) =>
                [.. Enumerable.Range(0, 3).Select(c => c == skipped ? -1 : Slot(_lines[curve.LineId], end, c))];
            int count = sweep.Path.Count, legs = shape.Steps.Count;
            // The axis whose coordinate holds a corner of a leg along no axis: -1 at a corner of no such leg, and at an end of the path
            // that the model places in both coordinates.
            var held = Enumerable.Repeat(-1, legs + 1).ToArray();
            var path = Enumerable.Range(0, shape.Turn != null ? 1 : sweep.Closed ? legs : legs + 1).Select(corner =>
            {
                int[] at;
                // The path of an arc that is all of it has one corner, where the profile stands.
                if (shape.Turn is { Span: not null }) at = [.. Enumerable.Range(0, 3).Select(c => c == shape.Normal ? -1 : MidNode(_lines[sweep.Path[0].LineId], c))];
                else if (shape.Turn is { } turn) at = Corner(sweep.Path[0], turn.Held, shape.Normal);
                else if (shape.Bends[corner] >= 0 && shape.Tangent.Contains(shape.Bends[corner]))
                    (at, held[corner]) = TangentCorner(sweep, shape, corner);
                else if (shape.Bends[corner] >= 0)
                {
                    // Where the legs either side of the arc would meet: along the leg before it, as far as the leg after is, and along
                    // the leg after, as far as the leg before is. The arc stops short of it by its radius, at each leg.
                    var arc = sweep.Path[shape.Bends[corner]];
                    int from = arc.Reversed ? 1 : 0, before = shape.Steps[(corner + legs - 1) % legs].Axis, after = shape.Steps[corner].Axis;
                    at = [-1, -1, -1];
                    at[before] = Slot(_lines[arc.LineId], 1 - from, before);
                    at[after] = Slot(_lines[arc.LineId], from, after);
                }
                else
                {
                    // Where the segment before stops and the next starts; an open path starts where its first curve does.
                    bool first = corner == 0 && !sweep.Closed;
                    var curve = sweep.Path[first ? 0 : sweep.Closed ? shape.Legs[(corner + legs - 1) % legs]
                        : corner == legs ? count - 1 : shape.Legs[corner - 1]];
                    int end = first == curve.Reversed ? 1 : 0;
                    at = Corner(curve, end, shape.Normal);
                    // An end of the path that a leg along no axis has is where the line of the leg is at the coordinate that
                    // something holds of the end (see FreeEnd); a mitre in the middle of the path has no free end.
                    if ((first || corner == legs) && shape.Slants[first ? 0 : legs - 1] && !shape.Own.Contains(first ? 0 : legs - 1))
                    {
                        // The end of a leg a label turns is a place of its own, both coordinates what the relations put: it is where
                        // the line of the leg ends, which is made of its own ends (see FamilySlant.HeldEnd).
                        if (!_turnedLegs.Contains(curve.LineId))
                        {
                            held[corner] = FreeEnd(sweep, curve, end, shape.Normal);
                            at[3 - shape.Normal - held[corner]] = at[held[corner]] = Slot(_lines[curve.LineId], end, held[corner]);
                        }
                    }
                }
                at[shape.Normal] = plane;
                return at;
            }).ToArray();
            var slants = new (int[] From, int[] To, int HeldStart, int HeldEnd, bool Own, (int[] Centre, int Radius, int Side)? Tangent)?[shape.Slants.Count];
            for (int leg = 0; leg < slants.Length; leg++)
            {
                if (!shape.Slants[leg]) continue;
                bool own = shape.Own.Contains(leg);
                if (shape.Pointed.Contains(leg))
                {
                    // It starts at the corner before it; the line is that corner and the tangent to the circle of its arc, which the
                    // builder of the faces finds (the end of the line is then the same corner, and no node of the model).
                    var line = _lines[sweep.Path[shape.Legs[leg]].LineId];
                    var round = _lines[_pointed[line.Id].Arc];
                    int u = (shape.Normal + 1) % 3, v = (shape.Normal + 2) % 3;
                    int[] centre = [-1, -1, -1];
                    centre[u] = Centre(round, u);
                    centre[v] = Centre(round, v);
                    centre[shape.Normal] = plane;
                    slants[leg] = (path[leg], path[leg], shape.Steps[leg].Axis, held[leg + 1], false, (centre, Radius(round), _pointed[line.Id].Side));
                    CheckOnlyRelations(sweep, line, shape, leg);
                    continue;
                }
                // An own leg lies on the line through its own ends, held along the axis it runs most along.
                var reference = _lines[own ? sweep.Path[shape.Legs[leg]].LineId : _collinear[sweep.Path[shape.Legs[leg]].LineId]];
                int[] End(int e) => [.. Enumerable.Range(0, 3).Select(c => c == shape.Normal ? plane : Slot(reference, e, c))];
                int along = shape.Steps[leg].Axis;
                // The ends of a leg a label turns are both places of the model, and it is held along no axis.
                int own0 = own && _outletLegs.ContainsKey(sweep.Path[shape.Legs[leg]].LineId) ? -1 : along;
                slants[leg] = own ? (End(0), End(1), own0, own0, true, null) : (End(0), End(1), held[leg], held[leg + 1], false, null);
                CheckOnlyRelations(sweep, _lines[sweep.Path[shape.Legs[leg]].LineId], shape, leg);
            }
            int[] bends = [.. shape.Bends.Select(arc => arc >= 0 ? Radius(_lines[sweep.Path[arc].LineId]) : -1)];
            var loops = sweep.Loops.Select(loop => Enumerable.Range(0, loop.Count).Select(i =>
            {
                var previous = loop[(i + loop.Count - 1) % loop.Count];
                return Corner(previous, previous.Reversed ? 0 : 1, shape.Along);
            }).ToArray()).ToArray();
            var gaps = sweep.Loops.SelectMany((loop, l) => Enumerable.Range(0, loop.Count)
                .Where(i => !Joined(loop[(i + loop.Count - 1) % loop.Count], loop[i]))
                .Select(i => (loops[l][i], Corner(loop[i], loop[i].Reversed ? 1 : 0, shape.Along)))).ToArray();
            return new(path, loops, gaps, bends,
                shape.Turn is { } turned ? (Radius(_lines[turned.Arc]),
                    turned.Span != null ? SpanNode(turned.Angle, turned.Arc) : Keyed(("turnangle", turned.Arc), 0, turned.Angle.Id)) : null)
            {
                Slants = shape.Slants.Any(slanted => slanted) ? slants : [],
            };
        }

        /// <summary>The corner where an axis leg and a slanted leg meet that an arc of any turn rounds, and the axis that holds it:
        /// across the axis leg, the corner is on that leg, which the arc is tangent to (see <see cref="RelateTangentBend"/>); the
        /// other coordinate is where the line of the slanted leg is there, which is no node (the node of the leg stands for it).</summary>
        private (int[] At, int Held) TangentCorner(FamilySweepRecord sweep, SweepShape shape, int corner)
        {
            var before = _lines[sweep.Path[shape.Legs[corner - 1]].LineId];
            var after = _lines[sweep.Path[shape.Legs[corner]].LineId];
            var axisLeg = Direction(before) != null ? before : after;
            int along = Direction(axisLeg)!.Value, across = 3 - shape.Normal - along;
            int node = Slot(axisLeg, -1, across);
            int[] at = [-1, -1, -1];
            at[across] = at[along] = node;
            return (at, across);
        }

        /// <summary>The axis of the coordinate that something holds of the end <paramref name="end"/> of the leg along no axis that
        /// starts or stops the path: a locked alignment of it, or a dimension that is locked or a parameter's, to a plane or a line
        /// across one axis of the plane of the path. Where nothing does the file does not say where the leg stops, whatever it is at
        /// the type it was saved in.</summary>
        private int FreeEnd(FamilySweepRecord sweep, FamilyProfileCurve curve, int end, int normal)
        {
            if (_fixedLegs.Contains(curve.LineId))
            {
                // The end is placed by two alignments (see FixedBend): the one that fixes the line is the axis it runs most along.
                var fixedLeg = _lines[curve.LineId];
                int u = (normal + 1) % 3, v = (normal + 2) % 3;
                return Math.Abs(fixedLeg.End[u] - fixedLeg.Start[u]) >= Math.Abs(fixedLeg.End[v] - fixedLeg.Start[v]) ? u : v;
            }
            if (_hookLegs.Contains(curve.LineId))
            {
                // Its end is a length from the line the leg is square to (read in Slanted), and the leg keeps its slope: the end is
                // placed in both coordinates, held along the axis the leg runs most along.
                var leg = _lines[curve.LineId];
                if (records.Dimensions.Count(d => d.References.Contains(new(leg.Id, 0, end)) && d.References.Count == 2 && !d.IsAlignment
                        && !d.IsEquality && !d.DrivenSegments.Contains(0) && !d.OnlyShows && AxisOf(d.Axis) == null) != 1)
                    throw Unsupported($"end of curve {curve.LineId} of {sweep.Id}");
                int a = (normal + 1) % 3, b = (normal + 2) % 3;
                return Math.Abs(leg.End[a] - leg.Start[a]) >= Math.Abs(leg.End[b] - leg.Start[b]) ? a : b;
            }
            // One length between the end and another place that nothing computes: a driven one, or one of an equality, holds nothing.
            var holding = records.Dimensions.Where(d => d.References.Contains(new(curve.LineId, 0, end))
                && d.References.Count == 2 && !d.IsEquality && !d.DrivenSegments.Contains(0)
                && (d.IsAlignment ? d.SegmentFlags is [FamilyRules.LockedSegmentFlag] : !d.OnlyShows)
                && AxisOf(d.Axis) is int axis && axis != normal && !_apartLines.Contains(curve.LineId)).ToList();
            if (holding.Select(d => AxisOf(d.Axis)).Distinct().ToList() is not [int held])
                throw Unsupported($"end of curve {curve.LineId} of {sweep.Id}");
            return held;
        }

        /// <summary>A leg along no axis is placed by the line it lies on, its ends and its arcs, and nothing else may measure it:
        /// a relation to it that none of these reads would be left out of the model.</summary>
        private void CheckOnlyRelations(FamilySweepRecord sweep, FamilySketchLine leg, SweepShape shape, int index)
        {
            // What names a leg a label turns was checked where it was found (FindOutletLegs).
            if (_outletLegs.ContainsKey(leg.Id)) return;
            // The ends of the leg that the path starts or stops at.
            if (_collinear.TryGetValue(leg.Id, out int self) && self == leg.Id) return;
            var curve = sweep.Path[shape.Legs[index]];
            var free = new List<int>();
            if (shape.Own.Contains(index)) free.AddRange([0, 1]);
            else
            {
                if (index == 0) free.Add(curve.Reversed ? 1 : 0);
                if (index == shape.Steps.Count - 1) free.Add(curve.Reversed ? 0 : 1);
            }
            foreach (var dimension in records.Dimensions.Where(d => d.References.Any(r => r.ElementId == leg.Id)))
                if (!_tangentRead.Contains(dimension.Id)
                    && !dimension.References.Where(r => r.ElementId == leg.Id).All(r => r.GeometryTag == 0 && free.Contains(r.SubTag)))
                    throw Unsupported($"dimension {Text(dimension.Id)} measured to curve {leg.Id}");
            if (Angles.Any(angle => angle.References.Any(r => r.ElementId == leg.Id)))
                throw Unsupported($"angle measured to curve {leg.Id}");
        }

        // The profile of a sweep is carried with its path, so an unlocked dimension holds a place of it only from the profile
        // itself or from where the path carries it. A place left to one from anywhere else is held by nothing.
        private void Carry(FamilySweepRecord sweep, PlacedSweep placed)
        {
            // Nothing here measures to the profile that a family draws.
            if (sweep.Loaded != null) return;
            var shape = _shapes[sweep.Id];
            var arcs = Curves(sweep).Where(line => line.Arc != null).ToList();
            var drawn = _lines.Values.Where(line => line.SketchId == sweep.ProfileSketchId).Select(line => line.Id).ToHashSet();
            // A place of the profile merged with what lies outside its sketch is held there.
            var places = placed.Loops.SelectMany(loop => loop)
                .Concat(placed.Gaps.SelectMany(gap => new[] { gap.First, gap.Second }))
                .SelectMany(corner => corner).Where(node => node >= 0)
                .Concat(arcs.SelectMany(line => new[] { Centre(line, (shape.Along + 1) % 3), Centre(line, (shape.Along + 2) % 3) }))
                .Select(Root).Where(node => _nodes[node].Elements.All(drawn.Contains)).ToHashSet();
            var own = arcs.Select(Radius)
                .Append(OnPath(sweep, 3 - shape.Normal - shape.Along)).Append(SweepPlane(sweep))
                .Select(Root).Concat(places).ToHashSet();
            _equations.RemoveAll(equation => equation.IsWeak && equation.Terms.Any(term => places.Contains(Root(term.Node)))
                && !equation.Terms.All(term => own.Contains(Root(term.Node))));
        }

        /// <summary>The axis and the normal of the sketch plane of a revolution of at most a whole turn whose profile is straight
        /// lines of some length and quarter-turn arcs, about a line along an axis of the plane of the sketch.</summary>
        private (int Axis, int Normal) CheckRevolution(FamilyRevolutionRecord revolution)
        {
            if (AxisOf(revolution.PlaneNormal) is not int normal) throw Unsupported($"sketch plane of {revolution.Id}");
            double turn = Math.Abs(revolution.EndAngle - revolution.StartAngle);
            if (!(turn > Tolerance && turn <= 2 * Math.PI + Tolerance)) throw Unsupported($"sweep of {revolution.Id}");
            int axis;
            if (_rings.TryGetValue(revolution.Id, out var ring)) axis = ring.Normal;
            else
            {
                if (!_lines.TryGetValue(revolution.AxisLineId, out var axisLine) || axisLine.SketchId != revolution.SketchId)
                    throw Unrecognized($"axis of {revolution.Id}");
                if (!(Math.Abs(axisLine.Start[normal] - revolution.PlaneOrigin[normal]) <= Tolerance)) throw Unsupported($"axis of {revolution.Id}");
                if (Direction(axisLine) is int along && along != normal) axis = along;
                else if (LeaningAxis(axisLine, normal) is var (slanted, lean))
                {
                    (axis, _axisLean[revolution.Id]) = (slanted, lean);
                    // The turned frame knows no arc that ends on the axes of the family, nor an ellipse.
                    foreach (var line in revolution.Loops.SelectMany(loop => loop).Select(curve => _lines.GetValueOrDefault(curve.LineId)))
                        if (line is { Ellipse: not null } || line is { Arc: not null } && QuarterShape(line, normal) != null)
                            throw Unsupported($"curve {line.Id}");
                }
                else throw Unsupported($"axis of {revolution.Id}");
            }
            foreach (var loop in revolution.Loops)
            {
                bool arcs = loop.Any(curve => _lines.TryGetValue(curve.LineId, out var line) && (line.Arc != null || line.Ellipse != null));
                if (loop.Count < (arcs ? 2 : 3)) throw Unsupported($"profile of {revolution.Id}");
                foreach (var curve in loop)
                {
                    if (!_lines.TryGetValue(curve.LineId, out var line) || line.SketchId != revolution.SketchId
                        || !line.IsStraight && line.Arc == null && line.Ellipse == null)
                        throw Unrecognized($"profile curve {curve.LineId} of {revolution.Id}");
                    if (!(Enumerable.Range(0, 3).Sum(c => Math.Abs(line.End[c] - line.Start[c])) > Tolerance)
                        || !(Math.Abs(line.Start[normal] - revolution.PlaneOrigin[normal]) <= Tolerance
                            && Math.Abs(line.End[normal] - revolution.PlaneOrigin[normal]) <= Tolerance))
                        throw Unsupported($"curve {line.Id}");
                    // An arc whose ends are not on the axes through its centre ends where the relations put its ends on its circle.
                    if (line.Arc != null && QuarterShape(line, normal) == null)
                    {
                        if (!TurnsAnyWay(line, normal)) throw Unsupported($"curve {line.Id}");
                        _anyTurn.Add(line.Id);
                    }
                    if (line.Ellipse != null) CheckEllipse(line, normal);
                }
                if (OpenEndOfHalfDisc(loop, normal) is { } open) _unheldEnds.Add(open);
                // The corner no join makes, where the last curve of an open chain meets the first: they end together as saved.
                if (!Joined(loop[^1], loop[0]))
                {
                    var (stop, start) = (_lines[loop[^1].LineId], _lines[loop[0].LineId]);
                    var (a, b) = (loop[^1].Reversed ? stop.Start : stop.End, loop[0].Reversed ? start.End : start.Start);
                    if (!Enumerable.Range(0, 3).All(c => Math.Abs(a[c] - b[c]) <= Tolerance)) throw Unsupported($"profile of {revolution.Id}");
                }
            }
            return (axis, normal);
        }

        /// <summary>The axis of the family a straight line in a plane square to <paramref name="normal"/> runs nearer to, and the angle
        /// it leans from it towards the other axis (at most an eighth of a turn); null for a line along an axis or off the plane.</summary>
        private static (int Axis, double Lean)? LeaningAxis(FamilySketchLine line, int normal)
        {
            if (!line.IsStraight || !(Math.Abs(line.End[normal] - line.Start[normal]) <= Tolerance)) return null;
            int a = (normal + 1) % 3, b = (normal + 2) % 3;
            double runA = line.End[a] - line.Start[a], runB = line.End[b] - line.Start[b];
            if (!(Math.Abs(runA) > Tolerance && Math.Abs(runB) > Tolerance)) return null;
            var (axis, along, across) = Math.Abs(runA) >= Math.Abs(runB) ? (a, runA, runB) : (b, runB, runA);
            // A line has no way: the angle is taken from the way that runs forward along the axis.
            return (axis, Math.Atan2(Math.Sign(along) * across, Math.Abs(along)));
        }

        /// <summary>An ellipse of a profile whose plane is square to <paramref name="normal"/> that the model knows (see
        /// <see cref="EllipseShape"/>), and that the sketch holds at no angle but those it stores.</summary>
        private void CheckEllipse(FamilySketchLine line, int normal)
        {
            if (EllipseShape(line, normal) == null) throw Unsupported($"curve {line.Id}");
            // The angles the sketch holds the ends at are those the curve stores; what else it holds is not known. A half of a
            // whole ellipse has the angles of the closed curve it is a half of.
            var owner = line.CircleId is int closed ? _lines[closed] : line;
            var ellipse = owner.Ellipse!;
            foreach (var held in EllipseAngles(owner))
                if (held.Parameter switch
                {
                    2 => false,
                    5 => !SameAngle(held.Angle, ellipse.StartAngle),
                    6 => !SameAngle(held.Angle, ellipse.EndAngle),
                    _ => true,
                })
                    throw Unrecognized($"angle {held.Parameter} of curve {line.Id}");
            _ellipses.Add(line.Id);
            // What the file names of the whole ellipse is named of its halves.
            if (line.CircleId is int whole) _ellipses.Add(whole);
        }

        /// <summary>The arc and its end that the sketch holds at no angle, in a profile that is one arc of half a circle and the
        /// straight line that joins its two ends (as of a ball), when the sketch holds the other end of the arc at its angle. Half
        /// a circle ends at the two ends of a diameter, and the line lies on it: the free end is the one opposite the held end,
        /// whatever radius a type gives the circle, so the arc keeps its centre and its ends follow its radius. Null for any other
        /// profile. The line must be joined to the two ends of the arc, at different ends of itself: no other join says that the
        /// free end is the one opposite.</summary>
        private (int Arc, int End)? OpenEndOfHalfDisc(IReadOnlyList<FamilyProfileCurve> loop, int normal)
        {
            if (loop.Count != 2) return null;
            var lines = loop.Select(curve => _lines[curve.LineId]).ToList();
            if (lines.FirstOrDefault(line => line.Arc != null) is not { } arc || lines.FirstOrDefault(line => line.IsStraight) is not { } diameter
                || QuarterShape(arc, normal) is not { Quarters: 2 })
                return null;
            bool Joined(int arcEnd, int lineEnd) => records.Joints.Any(j =>
                j.LineId == arc.Id && j.End == arcEnd && j.OtherLineId == diameter.Id && j.OtherEnd == lineEnd
                || j.OtherLineId == arc.Id && j.OtherEnd == arcEnd && j.LineId == diameter.Id && j.End == lineEnd);
            var held = HeldEnds(arc);
            return held[0] != held[1] && (Joined(0, 0) && Joined(1, 1) || Joined(0, 1) && Joined(1, 0)) ? (arc.Id, held[0] ? 1 : 0) : null;
        }

        private static bool SameAngle(double one, double other) => Math.Abs(Math.IEEERemainder(one - other, 2 * Math.PI)) <= Tolerance;

        private IEnumerable<FamilyEllipseAngle> EllipseAngles(FamilySketchLine line) =>
            records.EllipseAngles.Where(held => held.SketchId == line.SketchId && held.LineId == line.Id);

        /// <summary>Whether the sketch holds the turn of an ellipse and the angles of both its ends: else its solver may turn the
        /// ellipse or slide an end along it once something moves.</summary>
        private bool HoldsEllipse(FamilySketchLine line) => line.CircleId is int closed
            // The halves of a whole ellipse end on its first axis, which only its turn moves.
            ? EllipseAngles(_lines[closed]).Any(held => held.Parameter == 2)
            : new[] { 2, 5, 6 }.All(parameter => EllipseAngles(line).Any(held => held.Parameter == parameter));

        /// <summary>The coordinate of the plane of a sketch along its normal, and of the axis along the third axis, and the
        /// corners of the loops (the plane for the coordinate along the normal).</summary>
        private (int Plane, int AxisPosition, int[][][] Corners, int AxisAlong) PlaceRevolution(FamilyRevolutionRecord revolution,
            (int Axis, int Normal) turn)
        {
            // The profile of a ring stands in the plane through the centre of its circle, and its axis goes through it.
            var ring = _rings.GetValueOrDefault(revolution.Id);
            int plane = ring != null ? Centre(ring.Circle, turn.Normal)
                : RevolutionPlane(revolution, turn.Normal);
            PlaceArcPlane(revolution.SketchId, turn.Normal, plane, revolution.Id);
            // A leaning axis is placed by its start, in both coordinates of the plane.
            bool leans = _axisLean.ContainsKey(revolution.Id);
            int axisPosition = ring != null ? Centre(ring.Circle, ring.Out)
                : Slot(_lines[revolution.AxisLineId], leans ? 0 : -1, 3 - turn.Axis - turn.Normal);
            int axisAlong = leans ? Slot(_lines[revolution.AxisLineId], 0, turn.Axis) : -1;
            // The corner between two curves of a loop is where the first stops and the second starts: their join.
            var corners = revolution.Loops.Select(loop => Enumerable.Range(0, loop.Count).Select(i =>
            {
                var previous = loop[(i + loop.Count - 1) % loop.Count];
                var before = _lines[previous.LineId];
                return Enumerable.Range(0, 3).Select(c => c == turn.Normal ? plane : Slot(before, previous.Reversed ? 0 : 1, c)).ToArray();
            }).ToArray()).ToArray();
            // The other end of a corner no join makes: the check of a type holds it to the end it meets (FamilyRevolution.Gaps).
            for (int l = 0; l < revolution.Loops.Count; l++)
            {
                var loop = revolution.Loops[l];
                if (Joined(loop[^1], loop[0])) continue;
                var line = _lines[loop[0].LineId];
                _openCorners.Add((revolution.Id, corners[l][0],
                    [.. Enumerable.Range(0, 3).Select(c => c == turn.Normal ? plane : Slot(line, loop[0].Reversed ? 1 : 0, c))]));
            }
            return (plane, axisPosition, corners, axisAlong);
        }

        /// <summary>Whether <paramref name="half"/> is an arc of the closed arc it names: the same plane, centre and radius. A
        /// hole is drawn the other way round, so the half may turn the other way (the opposite normal).</summary>
        private bool IsHalfOfCircle(FamilySketchLine half) =>
            half.CircleId is int id && _lines.TryGetValue(id, out var whole) && whole.Arc is { } circle && half.Arc is { } part
            && whole.SketchId == half.SketchId
            && Enumerable.Range(0, 3).All(i => Math.Abs(whole.Start[i] - whole.End[i]) <= Tolerance)
            && SameCircle(circle, part);

        // The same plane, centre and radius; the two may turn opposite ways.
        private static bool SameCircle(FamilyArc one, FamilyArc other) =>
            Enumerable.Range(0, 3).All(i => Math.Abs(one.Center[i] - other.Center[i]) <= Tolerance)
            && (Enumerable.Range(0, 3).All(i => Math.Abs(Normal(one)[i] - Normal(other)[i]) <= Tolerance)
                || Enumerable.Range(0, 3).All(i => Math.Abs(Normal(one)[i] + Normal(other)[i]) <= Tolerance))
            && Math.Abs(one.Radius - other.Radius) <= Tolerance;

        // Whether a join of the sketch holds this end of the line to another line.
        private bool Joined(int line, int end) =>
            records.Joints.Any(joint => joint.LineId == line && joint.End == end || joint.OtherLineId == line && joint.OtherEnd == end);

        // The constraint counts the ends of an arc in the turning sense of its sketch: an arc of the profile of an extrusion stored
        // against the normal of the sketch plane has its ends the other way round. (Not shown for the sketches of the other forms.)
        private bool[] HeldEnds(FamilySketchLine line)
        {
            // The copy of an arc that a path was picked from is held as the arc is, end for end.
            if (records.EdgeCopies.TryGetValue(line.Id, out var copy) && _lines.TryGetValue(copy.SourceLine, out var source)) line = source;
            bool against = line.Arc != null
                && _extrusions.Values.FirstOrDefault(extrusion => extrusion.SketchId == line.SketchId || extrusion.Blend?.TopSketchId == line.SketchId)
                    is { } drawn && (drawn.SketchNormal ?? drawn.PlaneNormal) is var normal
                && Enumerable.Range(0, 3).Sum(i => Normal(line.Arc)[i] * normal[i]) < 0;
            return [.. Enumerable.Range(0, 2).Select(end =>
                records.ArcEndAngles?.Any(held => held.SketchId == line.SketchId && held.ArcLineId == line.Id && held.End == (against ? 1 - end : end)) == true
                || _tangentHeld.Contains((line.Id, end)))];
        }

        // The ends of the arcs of extrusions and revolutions that a tangent join holds to a straight line which the sketch keeps
        // along an axis. That line cannot turn, so the join holds the arc at the angle it is drawn at, as a constraint of its own
        // would. A profile of a sweep is a sketch like those; a path has its own reading of tangents (FindTangentBends).
        private readonly HashSet<(int Line, int End)> _tangentHeld = [];

        private void FindTangentHeldEnds()
        {
            var sketches = _extrusions.Values.Select(e => e.SketchId).Concat(_revolutions.Values.Select(r => r.SketchId))
                .Concat(_sweeps.Values.Select(s => s.ProfileSketchId)).Except(_sweeps.Values.Select(s => s.PathSketchId)).ToHashSet();
            foreach (var join in records.Constraints.Where(c => c.Tangent != null && sketches.Contains(c.SketchId)))
                foreach (var ((arcId, arcEnd), (lineId, lineEnd)) in new[]
                {
                    ((join.Tangent!.FirstLineId, join.Tangent.FirstEnd), (join.Tangent.SecondLineId, join.Tangent.SecondEnd)),
                    ((join.Tangent.SecondLineId, join.Tangent.SecondEnd), (join.Tangent.FirstLineId, join.Tangent.FirstEnd)),
                })
                    if (_lines.TryGetValue(arcId, out var arc) && arc.Arc is { } circle && _lines.TryGetValue(lineId, out var line)
                        && line.IsStraight && arc.SketchId == join.SketchId && line.SketchId == join.SketchId
                        // A side with a slope is checked for keeping it once the slopes are read (HoldsTangent).
                        && (Direction(line) == null || KeepsItsAxis(line, AxisOf(Normal(circle)))) && IsTangentAt(arc, circle, arcEnd, line, lineEnd))
                        _tangentHeld.Add((arcId, arcEnd));
        }

        private bool HoldsTangent((int Line, int End) arc, int side) => _tangentHeld.Contains(arc) && _lines.TryGetValue(side, out var line)
            && (Direction(line) != null || _firmSlopes.Contains(side) && !_turningSlopes.Contains(side));

        // Whether a sketch keeps a straight line along the axis it is drawn along (in a plane square to <normal>): by a horizontal
        // or vertical constraint, or by a lock that holds the whole line to a reference plane across that axis.
        private bool KeepsItsAxis(FamilySketchLine line, int? normal) =>
            Direction(line) is int along && normal is int
            && (records.Constraints.Any(c => c.SketchId == line.SketchId && c.ClassName == "VarSketchHorVerConstrObj" && c.CurveId == line.Id)
                || records.Dimensions.Any(d => d is { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag] }
                    && AxisOf(d.Axis) is int across && across != along && across != normal
                    && d.References.Any(r => r.ElementId == line.Id && r.GeometryTag == 0 && r.SubTag == -1)
                    && d.References.Any(r => records.Planes.Any(p => p.ElementId == r.ElementId && AxisOf(p.Normal) == across))));

        // Whether the end of an arc as drawn is the end of a line, and the radius to it is square to the line.
        private static bool IsTangentAt(FamilySketchLine arc, FamilyArc circle, int arcEnd, FamilySketchLine line, int lineEnd)
        {
            var (at, meet) = (arcEnd == 0 ? arc.Start : arc.End, lineEnd == 0 ? line.Start : line.End);
            double[] radius = [.. Enumerable.Range(0, 3).Select(i => at[i] - circle.Center[i])];
            double[] along = [.. Enumerable.Range(0, 3).Select(i => line.End[i] - line.Start[i])];
            double scale = Math.Sqrt(radius.Sum(x => x * x) * along.Sum(x => x * x));
            return Enumerable.Range(0, 3).All(i => Math.Abs(at[i] - meet[i]) <= Tolerance)
                && scale > 0 && Math.Abs(radius.Zip(along, (x, y) => x * y).Sum()) <= Tolerance * scale;
        }

        // A stored end may be any value; only ends 0 and 1 of a curve have a held end.
        private bool IsHeld(FamilySketchLine line, int end) => end is 0 or 1 && HeldEnds(line)[end];

        /// <summary>Whether the loop of the arc <paramref name="line"/> is one circle drawn as quarters: arcs of that circle,
        /// each of whole quarters, that turn four quarters between them, each end joining another of them. An end of such a
        /// circle that the sketch holds at no angle must join an end that it holds (<see cref="FreeEndsJoinHeldEnds"/>).</summary>
        private bool IsCircleOfQuarters(FamilyExtrusionRecord extrusion, IReadOnlyList<int> loop, FamilySketchLine line, int axis)
        {
            var parts = loop.Select(key => _lines[extrusion.ProfileCurves[key].LineId]).ToList();
            var ids = parts.Select(part => part.Id).ToHashSet();
            if (ids.Count != parts.Count || parts.Any(part => part.Arc == null || !SameCircle(line.Arc!, part.Arc))) return false;
            // A part of no whole quarters makes no circle of quarters; it is not refused here.
            if (parts.Any(part => QuarterShape(part, axis) == null)) return false;
            return parts.Sum(part => Shape(part, axis).Quarters) == 4
                // A join is listed from one curve, or from both.
                && parts.All(part => Enumerable.Range(0, 2).All(end => records.Joints.Any(joint => joint.OtherEnd is 0 or 1
                    && (joint.LineId == part.Id && joint.End == end && joint.OtherLineId != part.Id && ids.Contains(joint.OtherLineId)
                        || joint.OtherLineId == part.Id && joint.OtherEnd == end && joint.LineId != part.Id && ids.Contains(joint.LineId)))));
        }

        /// <summary>Whether every end of a circle of quarters (<see cref="IsCircleOfQuarters"/>) that the sketch holds at no angle
        /// joins an end that it holds. A free end then is where the held end it joins is, and the arc keeps the centre and the
        /// radius of the other parts, which the joins and the held ends fix; a free end that joins only a free end has no held end
        /// to be put by, and the circle is refused. Such a circle with more than one free end has CheckUnheldEnds ask the other
        /// relations to imply the angles assumed at them. The angle at a free end of an arc of any other loop is checked by
        /// CheckUnheldEnds alone.</summary>
        private bool FreeEndsJoinHeldEnds(FamilyExtrusionRecord extrusion, IReadOnlyList<int> loop)
        {
            var parts = loop.Select(key => _lines[extrusion.ProfileCurves[key].LineId]).ToList();
            var ids = parts.Select(part => part.Id).ToHashSet();
            return parts.All(part => Enumerable.Range(0, 2).All(end => HeldEnds(part)[end] || records.Joints.Any(joint =>
                joint.LineId == part.Id && joint.End == end && ids.Contains(joint.OtherLineId) && joint.OtherLineId != part.Id
                    && IsHeld(_lines[joint.OtherLineId], joint.OtherEnd)
                || joint.OtherLineId == part.Id && joint.OtherEnd == end && ids.Contains(joint.LineId) && joint.LineId != part.Id
                    && IsHeld(_lines[joint.LineId], joint.End))));
        }

        // Unmapped source IDs share a key, which cannot identify a plane.
        private HashSet<int> UndrawnProfilePlanes() => records.Referrers
            .Where(referrer => referrer is { ClassName: "SweepElem", TargetId: not int.MinValue }
                && referrer.Field is "ProfileData.m_profileRefPlaneId" or "ProfileData.m_thirdRefPlaneId" or "ProfileData.m_fourthRefPlaneId"
                && !_sweeps.ContainsKey(referrer.RecordId) && !IsDrawn(referrer.RecordId)
                && !_planes.ContainsKey(referrer.TargetId) && !_profilePlanes.ContainsKey(referrer.TargetId))
            .Select(referrer => referrer.TargetId).ToHashSet();

        /// <summary>A dimension or an alignment between the lines and profile planes of one profile sketch of a sweep that no type
        /// draws holds only what is never drawn. It is left out where no dimension, angle or alignment of arcs ties that sketch to
        /// anything else and nothing stands on it.</summary>
        private List<FamilyDimensionRecord> LeaveOutInsideUnreadProfiles(List<FamilyDimensionRecord> read, HashSet<int> unread)
        {
            var profiles = records.Referrers.Where(r => r is { ClassName: "SweepElem", Field: "ProfileData.m_profileSketchId" })
                .GroupBy(r => r.TargetId).Where(g => g.All(r => !_sweeps.ContainsKey(r.RecordId) && !IsDrawn(r.RecordId)))
                .ToDictionary(g => g.Key, g => g.Select(r => r.RecordId).ToHashSet());
            if (profiles.Count == 0) return read;
            var member = new Dictionary<int, int>();
            foreach (var line in _lines.Values)
                if (profiles.ContainsKey(line.SketchId)) member[line.Id] = line.SketchId;
            foreach (var group in records.Referrers.Where(r => r.ClassName == "SweepElem" && unread.Contains(r.TargetId)
                    && r.Field is "ProfileData.m_thirdRefPlaneId" or "ProfileData.m_fourthRefPlaneId").GroupBy(r => r.TargetId))
                foreach (var (sketch, sweeps) in profiles)
                    if (group.All(r => sweeps.Contains(r.RecordId))) member[group.Key] = sketch;
            int? Inside(FamilyDimensionRecord dimension)
            {
                if (dimension.References.Count < 2 || !member.TryGetValue(dimension.References[0].ElementId, out int sketch)) return null;
                for (int i = 1; i < dimension.References.Count; i++)
                    if (!member.TryGetValue(dimension.References[i].ElementId, out int other) || other != sketch) return null;
                return sketch;
            }
            // The rest of the family is looked at only where there is something to leave out.
            if (!read.Exists(dimension => Inside(dimension) != null)) return read;
            var tied = new HashSet<int>();
            void Tie(IReadOnlyList<FamilyReference> references)
            {
                for (int i = 0; i < references.Count; i++)
                    if (member.TryGetValue(references[i].ElementId, out int sketch)) tied.Add(sketch);
            }
            foreach (var dimension in records.Dimensions)
                if (Inside(dimension) == null) Tie(dimension.References);
            foreach (var angle in Angles)
                if (angle.References.Any(item => member.ContainsKey(item.ElementId))
                    && angle.References.Select(item => member.GetValueOrDefault(item.ElementId)).Distinct().Count() > 1) Tie(angle.References);
            foreach (var aligned in records.ArcAlignments)
                if (member.GetValueOrDefault(aligned.First.ElementId) != member.GetValueOrDefault(aligned.Second.ElementId))
                    Tie([aligned.First, aligned.Second]);
            foreach (int id in StoodOn)
                if (member.TryGetValue(id, out int sketch)) tied.Add(sketch);
            return [.. read.Where(dimension => Inside(dimension) is not int sketch || tied.Contains(sketch))];
        }

        /// <summary>The records that hold a centre of a circle, indexed from the records at most once and only when a candidate
        /// needs them: the profile sketch of each plane a sweep no type draws names, and the dimensions, angular dimensions,
        /// arc alignments, joints and sketch constraints by what they name. A family with no candidate indexes nothing.</summary>
        private sealed class UnreadProfileHolds(FamilyRecords records, IReadOnlySet<int> unreadPlanes)
        {
            // Plane -> sketch, where exactly one sweep names the plane and that sweep names one profile sketch.
            private Dictionary<int, int>? _profileSketches;
            // Element and axis (null for none) -> the ids of the dimensions naming it.
            private readonly Dictionary<(int Element, int? Axis), List<int>> _dimensions = [];
            private readonly HashSet<int> _angularElements = [];
            private readonly HashSet<int> _alignedElements = [];
            private readonly HashSet<int> _jointLines = [];
            private readonly HashSet<int> _constrainedSketches = [];
            private bool _holdsIndexed;

            private Dictionary<int, int> IndexProfileSketches()
            {
                var profileSketches = new Dictionary<int, int>();
                var sweeping = new Dictionary<int, HashSet<int>>();
                var sketches = new Dictionary<int, HashSet<int>>();
                foreach (var referrer in records.Referrers)
                {
                    if (referrer is not { ClassName: "SweepElem" }) continue;
                    if (referrer.Field is "ProfileData.m_profileRefPlaneId" or "ProfileData.m_thirdRefPlaneId" or "ProfileData.m_fourthRefPlaneId")
                    {
                        if (!unreadPlanes.Contains(referrer.TargetId)) continue;
                        if (!sweeping.TryGetValue(referrer.TargetId, out var sweeps)) sweeping[referrer.TargetId] = sweeps = [];
                        sweeps.Add(referrer.RecordId);
                    }
                    else if (referrer.Field == "ProfileData.m_profileSketchId")
                    {
                        if (!sketches.TryGetValue(referrer.RecordId, out var profiles)) sketches[referrer.RecordId] = profiles = [];
                        profiles.Add(referrer.TargetId);
                    }
                }
                foreach (var (plane, sweeps) in sweeping)
                    if (sweeps.Count == 1 && sketches.TryGetValue(sweeps.First(), out var profiles) && profiles.Count == 1)
                        profileSketches[plane] = profiles.First();
                return profileSketches;
            }

            private void IndexHolds()
            {
                _holdsIndexed = true;
                foreach (var dimension in records.Dimensions)
                {
                    int? axis = AxisOf(dimension.Axis);
                    foreach (var reference in dimension.References)
                    {
                        if (!_dimensions.TryGetValue((reference.ElementId, axis), out var ids))
                            _dimensions[(reference.ElementId, axis)] = ids = [];
                        ids.Add(dimension.Id);
                    }
                }
                foreach (var angle in records.AngularDimensions ?? [])
                    foreach (var reference in angle.References) _angularElements.Add(reference.ElementId);
                foreach (var aligned in records.ArcAlignments)
                {
                    _alignedElements.Add(aligned.First.ElementId);
                    _alignedElements.Add(aligned.Second.ElementId);
                }
                foreach (var joint in records.Joints)
                {
                    _jointLines.Add(joint.LineId);
                    _jointLines.Add(joint.OtherLineId);
                }
                foreach (var constraint in records.Constraints) _constrainedSketches.Add(constraint.SketchId);
            }

            /// <summary>Whether <paramref name="plane"/> is the profile plane of exactly one sweep and the profile sketch of
            /// that sweep is <paramref name="sketch"/>.</summary>
            public bool ProfileSketchIs(int plane, int sketch) =>
                (_profileSketches ??= IndexProfileSketches()).TryGetValue(plane, out var profile) && profile == sketch;

            /// <summary>Whether anything besides <paramref name="dimension"/> holds the centre of <paramref name="circle"/>:
            /// a dimension along <paramref name="axis"/> or along no axis, an angular dimension, an arc alignment, a joint or
            /// a constraint in <paramref name="sketch"/>.</summary>
            public bool HoldsCentre(int circle, int sketch, int axis, int dimension)
            {
                if (!_holdsIndexed) IndexHolds();
                return NameDimension(circle, null, dimension) || NameDimension(circle, axis, dimension)
                    || _angularElements.Contains(circle) || _alignedElements.Contains(circle)
                    || _jointLines.Contains(circle) || _constrainedSketches.Contains(sketch);
            }

            private bool NameDimension(int element, int? axis, int excluded) =>
                _dimensions.TryGetValue((element, axis), out var ids) && ids.Any(id => id != excluded);
        }

        /// <summary>Whether segment <paramref name="segment"/> of the dimension measures from the centre of a circle of the profile
        /// sketch of a sweep that no type draws (and nothing reads) to a plane that profile stands on, and nothing else holds
        /// that centre along the axis: no other dimension or alignment along it (or along no axis), no angular dimension, arc
        /// alignment or joint naming the circle, and no constraint in its sketch. The circle is no part of any shape, so a weak
        /// distance to a plane that follows the path of that sweep moves nothing that is drawn.</summary>
        private bool OnlyPlacesUnreadCircle(FamilyDimensionRecord dimension, int segment, HashSet<int> unreadPlanes, UnreadProfileHolds holds)
        {
            if (dimension.References.Count != 2 || segment != 0 || AxisOf(dimension.Axis) is not int axis) return false;
            var (plane, centre) = unreadPlanes.Contains(dimension.References[0].ElementId) ? (dimension.References[0], dimension.References[1])
                : (dimension.References[1], dimension.References[0]);
            if (unreadPlanes.Contains(centre.ElementId) || centre is not { GeometryTag: 1, SubTag: -1 }
                || !_lines.TryGetValue(centre.ElementId, out var circle) || circle.Arc == null
                || !holds.ProfileSketchIs(plane.ElementId, circle.SketchId))
                return false;
            return !holds.HoldsCentre(circle.Id, circle.SketchId, axis, dimension.Id);
        }

        private static bool NamesPlane(FamilyDimensionRecord dimension, HashSet<int> planes)
        {
            foreach (var reference in dimension.References)
                if (planes.Contains(reference.ElementId)) return true;
            return false;
        }

        private IEnumerable<FamilyDimensionRecord> LeaveOutDrivenProfileDistances(FamilyDimensionRecord dimension, HashSet<int> unreadPlanes, UnreadProfileHolds holds)
        {
            bool TouchesUnreadPlane(int segment) => unreadPlanes.Contains(dimension.References[segment].ElementId)
                || unreadPlanes.Contains(dimension.References[segment + 1].ElementId);
            int segments = dimension.SegmentFlags.Count;
            // An unread plane can follow a drawn path. Keep the original dimension (and its refusal) unless every
            // segment touching an unread plane is computed from other constraints by the dimension manager, or only
            // places a circle that belongs to the sweep that plane is of.
            if (segments == 0 || !dimension.OnlyShows || dimension.References.Count != segments + 1 || dimension.ParameterIds.Count != segments
                || dimension.SegmentValues.Count != segments
                || !dimension.References.Any(reference => unreadPlanes.Contains(reference.ElementId))
                || Enumerable.Range(0, segments).Any(i => TouchesUnreadPlane(i) && !dimension.DrivenSegments.Contains(i)
                    && !OnlyPlacesUnreadCircle(dimension, i, unreadPlanes, holds)))
            {
                yield return dimension;
                yield break;
            }

            // Other segments can still place geometry through weak equations.
            for (int i = 0; i < segments; i++)
            {
                if (TouchesUnreadPlane(i)) continue;
                yield return dimension with
                {
                    References = [dimension.References[i], dimension.References[i + 1]],
                    SegmentFlags = [dimension.SegmentFlags[i]],
                    SegmentValues = [dimension.SegmentValues[i]],
                    ParameterIds = [dimension.ParameterIds[i]],
                    DrivenSegments = dimension.DrivenSegments.Contains(i) ? new HashSet<int> { 0 } : new HashSet<int>(),
                    RefPoints = dimension.RefPoints is { } points && points.Count == dimension.References.Count
                        ? [points[i], points[i + 1]] : null,
                };
            }
        }

        /// <summary>Whether the dimension measures a control icon (the arrow that flips an element), which has no place the
        /// family keeps. One that is unlocked and unlabelled only shows a distance and holds nothing; any other would hold
        /// something to a place this does not know.</summary>
        private bool OnControlIcon(FamilyDimensionRecord dimension)
        {
            var icon = dimension.References.Where(reference => records.ControlIconIds?.Contains(reference.ElementId) == true)
                .Select(reference => (FamilyReference?)reference).FirstOrDefault();
            if (icon == null) return false;
            return dimension.OnlyShows ? true : throw Unrecognized($"reference of {Text(dimension.Id)} to element {icon.Value.ElementId}");
        }

        /// <summary>Whether the dimension only places an element nothing else hangs from, a model text no type shows or a connector
        /// on a reference plane: unlabelled, it measures from the element to a plane, or to a whole line across the axis, along an
        /// axis the element is free to move along (<see cref="MovesAlong"/>), and no other dimension places the element along that
        /// axis. The element moves nothing else, so the dimension holds nothing of the shape. A connector bound to the loop of edges
        /// of a face is placed by that face and only drags a line after it (<see cref="FollowsLoopConnector"/>). Any other dimension
        /// to it is refused where it is measured.</summary>
        private bool OnlyPlacesLooseElement(FamilyDimensionRecord dimension)
        {
            if (CentresConnectorOfUndrawnForm(dimension)) return true;
            // A dimension that only shows a distance holds nothing, and a connector is no place it could be read at.
            if (dimension.OnlyShows && dimension.References.Any(reference => records.Connectors?.ContainsKey(reference.ElementId) == true)) return true;
            if (dimension.References is not [var first, var second] || IsLoose(first.ElementId) == IsLoose(second.ElementId)
                || !dimension.HasKnownFlags || dimension.IsEquality || dimension.ParameterIds.Any(parameter => parameter != -1)
                || AxisOf(dimension.Axis) is not int axis) return false;
            var (loose, other) = IsLoose(first.ElementId) ? (first, second) : (second, first);
            bool places = records.Connectors?.GetValueOrDefault(loose.ElementId) is { OnLoop: true } onLoop
                ? FollowsLoopConnector(loose, onLoop, other, axis, dimension)
                : MovesAlong(loose, axis) && IsPlace(other, loose.ElementId, axis);
            if (!places || records.Dimensions.Count(measuring =>
                    !measuring.OnlyShows && measuring.References.Any(reference => reference.ElementId == loose.ElementId) && AxisOf(measuring.Axis) == axis) != 1)
                return false;
            if (_planes.ContainsKey(other.ElementId)) _placedLoose.Add((loose.ElementId, other.ElementId));
            return true;
        }

        /// <summary>Whether the dimension only makes a filled region follow the model. A filled region is a drawing of one view that
        /// no solid depends on; the dimension is a locked alignment of a line of its sketch to another element that is older, which
        /// is the one that stays (<see cref="IsYounger"/>), and every other relation that names a line of that sketch is such an
        /// alignment too, so nothing holds the region by itself and the alignment holds nothing of the shape.</summary>
        private bool OnlyDragsRegion(FamilyDimensionRecord dimension) => RegionDraggedBy(dimension) is int sketch
            // Nothing else names a line of the region but the sketch, the lines that join it and such alignments.
            && NamingRegion(sketch).All(id => records.Dimensions.FirstOrDefault(other => other.Id == id) is { } other && RegionDraggedBy(other) != null);

        // The sketch of the filled region that a locked alignment to an older element drags.
        private int? RegionDraggedBy(FamilyDimensionRecord d) => d is { IsAlignment: true, HasKnownFlags: true,
            SegmentFlags: [FamilyRules.LockedSegmentFlag], References: [var first, var second] } ? YoungerRegion(first, second) : null;

        // The sketch of the filled region one of the two is a line of, where the other is older and of no filled region.
        private int? YoungerRegion(FamilyReference first, FamilyReference second)
        {
            bool Region(int element) => _lines.TryGetValue(element, out var line)
                && records.Referrers.Any(r => r is { ClassName: "FilledRegion", Field: "SketchedRegion.m_sketchId" } && r.TargetId == line.SketchId);
            if (Region(first.ElementId) == Region(second.ElementId)) return null;
            var (drawn, other) = Region(first.ElementId) ? (first.ElementId, second.ElementId) : (second.ElementId, first.ElementId);
            return IsYounger(drawn, other) ? _lines[drawn].SketchId : null;
        }

        // What names a line of the sketch, but the sketch itself and its own lines.
        private IEnumerable<int> NamingRegion(int sketch)
        {
            var lines = _lines.Values.Where(line => line.SketchId == sketch).Select(line => line.Id).ToHashSet();
            return records.Referrers.Where(r => lines.Contains(r.TargetId) && r.RecordId != sketch && !lines.Contains(r.RecordId))
                .Select(r => r.RecordId).Distinct();
        }

        /// <summary>Whether the unlocked alignment of two arcs only makes a filled region follow the model: the arc of the region is
        /// the younger one, and everything else that names a line of the region is such an alignment or a length between the region
        /// and one older element that no parameter gives. The region follows and no parameter reaches the form through it.</summary>
        private bool OnlyDragsRegion(FamilyArcAlignment alignment)
        {
            bool Follows(int id) => records.UnlockedArcAlignments.FirstOrDefault(a => a.Id == id) is { } arcs
                ? FamilyRules.IsKnownDimensionFlags(true, arcs.Flags) && YoungerRegion(arcs.First, arcs.Second) != null
                : records.Dimensions.FirstOrDefault(d => d.Id == id) is { HasKnownFlags: true, ParameterIds: [-1],
                    DrivenSegments.Count: 0, References: [var first, var second] } && YoungerRegion(first, second) != null;
            return YoungerRegion(alignment.First, alignment.Second) is int sketch && NamingRegion(sketch).All(Follows);
        }

        /// <summary>Whether the dimension only keeps a connector midway between two planes: an equality of a plane, a connector and a
        /// plane, unlabelled, along an axis the connector's own plane faces, whose connector is bound to a face of a form no type
        /// draws, and which no other dimension names. That face places the connector, so the dimension can only ask the planes to
        /// be symmetric about the face, which the form no type draws is in every type the file stores. The planes stay where the
        /// rest of the family puts them: each is older than the connector and held by another dimension that holds, so the
        /// connector is what gives way. A plane that stands only because its group stays where the file has it is not held so, and
        /// refuses the dimension (<see cref="Anchor"/>).</summary>
        private bool CentresConnectorOfUndrawnForm(FamilyDimensionRecord dimension)
        {
            if (dimension is not { IsAlignment: false, IsEquality: true, SpacesArray: false, References: [var low, var middle, var high] }
                || !dimension.HasKnownFlags || AxisOf(dimension.Axis) is not int axis
                || dimension.SegmentFlags.Count != 2 || dimension.SegmentFlags.Any(flags => flags != FamilyRules.EqualSegmentFlag)
                || dimension.ParameterIds.Any(parameter => parameter != -1) || dimension.DrivenSegments.Count > 0
                || records.Connectors?.GetValueOrDefault(middle.ElementId) is not { OnLoop: true, Pinned: false } connector
                || records.UndrawnForms?.Contains(connector.Host) != true || middle.SubTag != -1
                || !connector.CentrePlanes.TryGetValue(middle.GeometryTag, out var normal) || !(Math.Abs(Math.Abs(normal[axis]) - 1) <= Tolerance)
                || low.ElementId == high.ElementId
                || records.Dimensions.Any(other => other.Id != dimension.Id && other.References.Any(reference => reference.ElementId == middle.ElementId)))
                return false;
            bool Stays(FamilyReference place) => place is { GeometryTag: 0, SubTag: -1 }
                && _planes.TryGetValue(place.ElementId, out var plane) && AxisOf(plane.Normal) == axis && IsYounger(middle.ElementId, place.ElementId)
                && records.Dimensions.Any(other => other.Id != dimension.Id && !other.OnlyShows && AxisOf(other.Axis) == axis
                    && other.References.Any(reference => reference.ElementId == place.ElementId));
            if (!Stays(low) || !Stays(high)) return false;
            foreach (var plane in new[] { low, high }) _centred.Add((dimension.Id, middle.ElementId, plane.ElementId));
            return true;
        }

        /// <summary>Whether <paramref name="place"/> names a place the loose <paramref name="element"/> stands at along the axis: a
        /// plane the file stores, square to the axis, as <see cref="Resolve"/> takes it; or a whole straight line across the axis,
        /// older than the element. A line is younger than the plane it is drawn on, and so is what is younger than the line, so
        /// that cannot hold the place of the line, along the normal of its sketch either, where the model does not follow the
        /// line. An element older than the line might. shortcut: a line moved to a newer work plane is older than that plane,
        /// which the records do not show; read the plane of the sketch of a model line if that case turns up.</summary>
        private bool IsPlace(FamilyReference place, int element, int axis) =>
            _planes.TryGetValue(place.ElementId, out var plane) ? AxisOf(plane.Normal) == axis
            : _lines.TryGetValue(place.ElementId, out var line) && place is { GeometryTag: 0, SubTag: -1 or 0 or 1 }
                // Either end of a reference line across the axis is where the line is; a form's line keeps to the whole of it.
                && (place.SubTag == -1 || !FormSketches().Contains(line.SketchId)) && Direction(line) is int along && along != axis && IsYounger(element, line.Id);

        /// <summary>Whether the dimension only drags a line after a connector bound to the loop of edges of a face. The face places
        /// the connector, so the dimension holds nothing of the form only when it is the line that moves: a straight reference line
        /// across the axis, younger than the connector (the older element stays, <see cref="FamilyStay"/>), that no form is drawn
        /// from and that nothing else of the family places along the axis (it is the only line of its sketch, which stands across
        /// another axis; no other length, angle, joint, constraint or association holds it, and it refers to nothing but what
        /// <see cref="NamesNothingElse"/> allows), and that is not pinned, as it is the one that has to move. Its own plane places
        /// it along the normal of its sketch, so that one is not a way it follows. A sketch no form is drawn from is the one
        /// <see cref="ReferenceSketchNormal"/> returns a normal for. The dimension must be one readable segment
        /// (<see cref="KnownSegments"/>), so that nothing it would hold is dropped with it. The line may not be the one a face
        /// splitter is drawn with: a dimension to the splitter resolves to that line.</summary>
        private bool FollowsLoopConnector(FamilyReference loose, FamilyConnectorRecord connector, FamilyReference place, int axis,
            FamilyDimensionRecord dimension) =>
            !connector.Pinned && loose.SubTag == -1 && connector.CentrePlanes.TryGetValue(loose.GeometryTag, out var normal)
            && Math.Abs(Math.Abs(normal[axis]) - 1) <= Tolerance && KnownSegments(dimension)
            && _lines.TryGetValue(place.ElementId, out var line) && place is { GeometryTag: 0, SubTag: -1 } && !line.Pinned
            && !_splitters.ContainsValue(line.Id)
            && Direction(line) is int along && along != axis
            && ReferenceSketchNormal(line.SketchId) is { } sketchNormal && AxisOf(sketchNormal) is int across && across != axis
            && IsYounger(line.Id, loose.ElementId)
            && StandsAlone(line.SketchId, [.. _lines.Values.Where(other => other.SketchId == line.SketchId)])
            && _lines.Values.Count(other => other.SketchId == line.SketchId) == 1
            && NamesNothingElse(line)
            && !Angles.Any(angle => angle.References.Any(reference => reference.ElementId == line.Id))
            && records.Dimensions.Where(other => other.Id != dimension.Id && other.References.Any(reference => reference.ElementId == line.Id))
                .All(other => AxisOf(other.Axis) is int measured && measured != axis);

        // Whether the line, the only one of its sketch, refers to nothing but what every line names: the family that owns it, the
        // level it is listed at, its line style category, its sketch and the sketch plane it is drawn on, which has to be the plane its sketch stands on
        // (the one whose normal is read). Any other reference of the line, such as a side alignment to another line or the stick of
        // an end to a face, holds it to something else, and moves it with that.
        private bool NamesNothingElse(FamilySketchLine line) => records.Referrers.Where(r => r.RecordId == line.Id).All(r =>
            r.TargetId == line.Id || r.Field is "Element.m_famId" or "Element.m_assocLevelId" or "CurveElem.m_categoryId" or "GLine.GInfo.m_categoryId"
            || r.Field == "SketchMembership.GroupMembership.m_groupId" && r.TargetId == line.SketchId
            || r.Field == "CurveElem.m_sketchPlaneId" && records.Referrers.Any(sketch => sketch.RecordId == line.SketchId
                && sketch.TargetId == r.TargetId && sketch.Field.EndsWith("Sketch.m_sketchPlaneId", StringComparison.Ordinal)));

        private bool IsYounger(int element, int than) =>
            records.SourceIds.GetValueOrDefault(element, (long)element) > records.SourceIds.GetValueOrDefault(than, (long)than);

        private bool IsLoose(int element) =>
            records.HiddenTexts?.ContainsKey(element) == true || records.Connectors?.ContainsKey(element) == true || IsFreeInstance(element);

        /// <summary>An instance of a loaded family that has no geometry in any type and stands on nothing, unpinned: it draws
        /// nothing and moves freely, so a dimension that only places it holds nothing of the shape. Nothing may follow it either: only
        /// dimensions refer to it, no plane or instance that stands on a plane of it.</summary>
        private bool IsFreeInstance(int element) =>
            _instances.TryGetValue(element, out var instance) && instance is { Shown: false, DrawsNothing: true, Pinned: false, HostId: <= 0 }
            && !_instances.Values.Any(other => other.Host?.ElementId == element || other.HostId == element)
            && records.Referrers.All(r => r.TargetId != element || r.RecordId == element || r.ClassName is "LinearDimString" or "Alignment");

        /// <summary>Whether what the reference names moves freely along the axis: an unpinned text along an axis of its work plane,
        /// an unpinned connector by one of its own planes that faces along the axis, in the plane it stands on.</summary>
        private bool MovesAlong(FamilyReference reference, int axis)
        {
            if (records.HiddenTexts?.GetValueOrDefault(reference.ElementId) is { } text)
                return !text.Pinned && Math.Abs(text.Normal[axis]) <= Tolerance;
            // A free instance moves as a whole along any axis, whatever of it the reference names.
            if (IsFreeInstance(reference.ElementId)) return true;
            var connector = records.Connectors![reference.ElementId];
            if (connector.Pinned || reference.SubTag != -1 || !connector.CentrePlanes.TryGetValue(reference.GeometryTag, out var normal)
                || !(Math.Abs(Math.Abs(normal[axis]) - 1) <= Tolerance))
                return false;
            // One on a straight line slides along that line only. Its own plane that faces the axis holds the axis of the connector
            // (the normal of the plane it stands on), so it stands on a plane through the line, not on one square to it.
            if (_lines.TryGetValue(connector.Host, out var line)) return Direction(line) == axis; // null for a curve
            return _planes.TryGetValue(connector.Host, out var host) && host.Normal.Length == 3 && Math.Abs(host.Normal[axis]) <= Tolerance;
        }

        // The locked dimensions across two slanted sides of one profile that run beside each other (see Parallels).
        private readonly List<(int Dimension, FamilySketchLine First, FamilySketchLine Second, int U, int V)> _thicknesses = [];

        /// <summary>Whether a dimension is a locked length without a label across two parallel slanted sides of the profile of an
        /// extrusion, whose slopes no angle holds: the thickness of a bent sheet. It holds one side beside the other, at whatever
        /// slope the other takes, which no linear relation of places says.</summary>
        private bool IsThickness(FamilyDimensionRecord dimension)
        {
            if (dimension.IsAlignment || !dimension.HasKnownFlags || dimension.SegmentFlags is not [FamilyRules.LockedSegmentFlag]
                || dimension.ParameterIds is not [-1] || dimension.SegmentValues is not [var value] || AxisOf(dimension.Axis) != null
                || dimension.Axis.Length != 3 || records.Turned != null
                || dimension.References is not [{ GeometryTag: 0, SubTag: -1 } a, { GeometryTag: 0, SubTag: -1 } b]
                || !_lines.TryGetValue(a.ElementId, out var first) || !_lines.TryGetValue(b.ElementId, out var second)
                || first.Id == second.Id || first.SketchId != second.SketchId || !first.IsStraight || !second.IsStraight
                || !_slanted.Contains(first.Id) || !_slanted.Contains(second.Id)
                || !_extrusions.Values.Any(form => form.SketchId == first.SketchId && form.Blend == null)
                || Angles.Any(angle => angle.References.Any(r => r.ElementId == first.Id || r.ElementId == second.Id))
                || LineSketchNormal(first.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal)
                return false;
            int u = (normal + 1) % 3, v = (normal + 2) % 3;
            var (runU, runV) = (first.End[u] - first.Start[u], first.End[v] - first.Start[v]);
            var (otherU, otherV) = (second.End[u] - second.Start[u], second.End[v] - second.Start[v]);
            double length = Math.Sqrt(runU * runU + runV * runV), other = Math.Sqrt(otherU * otherU + otherV * otherV);
            double size = Math.Sqrt(dimension.Axis.Sum(component => component * component));
            double apart = (runU * (second.Start[v] - first.Start[v]) - runV * (second.Start[u] - first.Start[u])) / length;
            if (!(Math.Abs(runU * otherV - runV * otherU) <= Tolerance * length * other)
                || !(Math.Abs(dimension.Axis[u] * runU + dimension.Axis[v] * runV) <= 1.0 / DirectionGrid * size * length)
                || !(Math.Abs(dimension.Axis[normal]) <= Tolerance * size)
                || !(Math.Abs(Math.Abs(apart) - Math.Abs(value)) <= Tolerance))
                return false;
            _thicknesses.Add((dimension.Id, first, second, u, v));
            return true;
        }

        /// <summary>The thicknesses as relations of the model: one side, both ends of it left free on one axis by every other
        /// relation and placed on the other, follows the other side, which the relations place whole.</summary>
        private List<FamilyParallel> Parallels(Func<int, int> variable)
        {
            var related = _equations.SelectMany(equation => equation.Terms.Select(term => Root(term.Node))).ToHashSet();
            var found = new List<FamilyParallel>();
            foreach (var (dimension, first, second, u, v) in _thicknesses)
            {
                bool Free(FamilySketchLine line, int end, int axis) =>
                    Root(Slot(line, end, axis)) is var root && !related.Contains(root) && !_nodes[root].Anchored;
                var ways = new[] { (Leader: first, Follower: second), (Leader: second, Follower: first) }
                    .SelectMany(pair => new[] { (pair.Leader, pair.Follower, Along: u, Across: v), (pair.Leader, pair.Follower, Along: v, Across: u) })
                    .Where(way => Enumerable.Range(0, 2).All(end => Free(way.Follower, end, way.Across) && !Free(way.Follower, end, way.Along)
                        && !Free(way.Leader, end, u) && !Free(way.Leader, end, v))).ToList();
                if (ways is not [var (leader, follower, along, across)])
                    throw new Refused("unsupported-construct", $"slanted dimension {Text(dimension)} measured to line {first.Id}");
                double runU = leader.End[along] - leader.Start[along], slope = (leader.End[across] - leader.Start[across]) / runU;
                double Offset(double[] point) => (point[across] - leader.Start[across] - slope * (point[along] - leader.Start[along]))
                    / Math.Sqrt(1 + slope * slope);
                int[] Places(FamilySketchLine line) => [.. new[] { (0, along), (0, across), (1, along), (1, across) }
                    .Select(place => variable(Slot(line, place.Item1, place.Item2)))];
                found.Add(new(Places(leader), Places(follower), Offset(follower.Start), dimension));
            }
            return found;
        }

        private int[] Measured(FamilyDimensionRecord dimension)
        {
            string id = Text(dimension.Id);
            if (!dimension.HasKnownFlags) throw Unrecognized($"flags {dimension.Flags} of dimension {id}");
            if (!KnownSegments(dimension)) throw Unrecognized($"segments of dimension {id}");
            if (records.Turned is { } turned && (turned.Cross.Contains(dimension.Id) || turned.Rotated.Contains(dimension.Id)))
                return Across(dimension, turned);
            if (AxisOf(dimension.Axis) is not int axis) return Slanted(dimension);
            return [.. dimension.References.Select(reference => Resolve(reference, axis, dimension.Id))];
        }

        /// <summary>The places of a dimension between the leaning branch and a reference plane of the rest across X or Z. An alignment
        /// along X or Z (the file's axis) places an end of a line of the branch, which is a point of two coordinates of the frame of
        /// the branch, against that plane: the place of the end along the axis is made of them (as <see cref="PlaceAlong"/> does for
        /// a direction along no axis), and the plane is its datum. A length along an axis of the branch (the dimension is turned with
        /// it) measures a plane of the rest from the point the file keeps for it, which stays where it is, as there.</summary>
        private int[] Across(FamilyDimensionRecord dimension, FamilyTurnedSet turned)
        {
            string id = Text(dimension.Id);
            double cos = Math.Cos(turned.Angle), sin = Math.Sin(turned.Angle);
            var nodes = new int[dimension.References.Count];
            if (turned.Cross.Contains(dimension.Id))
            {
                if (!dimension.IsAlignment || AxisOf(dimension.Axis) is not int world || world == 1)
                    throw Unsupported($"dimension {id} between the leaning forms and the rest");
                // The coordinate of a point (u, w) of the branch along X is cos u - sin w, along Z sin u + cos w.
                double[] weights = world == 0 ? [cos, -sin] : [sin, cos];
                for (int i = 0; i < nodes.Length; i++)
                {
                    var reference = dimension.References[i];
                    if (!turned.Ids.Contains(reference.ElementId))
                    {
                        nodes[i] = Resolve(reference, world, dimension.Id);
                        continue;
                    }
                    if (!_lines.TryGetValue(reference.ElementId, out var line) || !line.IsStraight || reference is not { GeometryTag: 0, SubTag: 0 or 1 })
                        throw Unsupported($"dimension {id} measured to element {reference.ElementId}");
                    var (first, second) = (Slot(line, reference.SubTag, 0), Slot(line, reference.SubTag, 2));
                    var corner = reference.SubTag == 1 ? line.End : line.Start;
                    int place = Add(weights[0] * corner[0] + weights[1] * corner[2]);
                    _equations.Add(new([(place, 1), (first, -weights[0]), (second, -weights[1])], null, 1, 0, dimension.Id, false, IsMixed: true));
                    nodes[i] = place;
                }
                return nodes;
            }
            int along = AxisOf(dimension.Axis)!.Value;
            for (int i = 0; i < nodes.Length; i++)
            {
                var reference = dimension.References[i];
                if (turned.Ids.Contains(reference.ElementId))
                {
                    nodes[i] = Resolve(reference, along, dimension.Id);
                    continue;
                }
                // A plane across X or Z, at the point the file keeps for it, which has to lie in the plane.
                if (!_planes.TryGetValue(reference.ElementId, out var plane) || plane.Origin.Length != 3 || AxisOf(plane.Normal) is not int across
                    || across == 1 || dimension.RefPoints is not { } points || points.Count != dimension.References.Count
                    || !points[i].All(double.IsFinite) || !(Math.Abs(points[i][across] - plane.Origin[across]) <= Tolerance))
                    throw Unsupported($"dimension {id} measured to element {reference.ElementId}");
                int datum = Resolve(reference, across, dimension.Id);
                if (!plane.Stays) _stays.Add((new List<int> { datum }, plane.ElementId, false));
                double[] point = [cos * points[i][0] + sin * points[i][2], points[i][1], -sin * points[i][0] + cos * points[i][2]];
                nodes[i] = Add(point[along], anchored: true);
            }
            return nodes;
        }

        /// <summary>The places along the direction of a dimension along no axis, in the order of its references. A place is a
        /// coordinate along that direction, the sum of the two coordinates of a point of the sketch of a form that its components
        /// pick: of an end of a straight line, or of the whole line when it runs across the direction and keeps its slope. A
        /// reference plane across an axis is the point the file keeps for it (<see cref="FamilyDimensionRecord.RefPoints"/>), and that
        /// point stays where it is: a type that moves the plane is refused. Any other reference is not read.</summary>
        private int[] Slanted(FamilyDimensionRecord dimension)
        {
            string id = Text(dimension.Id);
            double length = Math.Sqrt(dimension.Axis.Sum(component => component * component));
            // An alignment along no axis is read where it aligns slanted sides of profiles, each by its line or by the side face it
            // makes: what it holds is then that the two stand on one plane, which is what a locked alignment holds along an axis.
            if (dimension.IsAlignment && !dimension.References.All(reference => SideLine(reference) != null || IsWholeLine(reference)
                    || IsArcCentre(reference) || IsLineEnd(reference))
                || dimension.Axis.Length != 3 || !(length > Tolerance))
                throw Unsupported($"slanted dimension {id}");
            double[] snapped = [.. dimension.Axis.Select(component => Math.Round(component / length * DirectionGrid) / DirectionGrid)];
            double size = Math.Sqrt(snapped.Sum(component => component * component));
            double[] direction = [.. snapped.Select(component => component / size)];
            var nodes = new int[dimension.References.Count];
            for (int i = 0; i < nodes.Length; i++)
                nodes[i] = PlaceAlong(dimension, i, direction);
            // The way of a segment saved without a length is not told by its places; an alignment has none to tell.
            for (int i = 0; i + 1 < nodes.Length && !dimension.IsAlignment; i++)
                if (Math.Abs(_nodes[nodes[i + 1]].Stored - _nodes[nodes[i]].Stored) <= Tolerance)
                    throw Unsupported($"slanted dimension {id} without a length");
            return nodes;
        }

        private bool IsArcCentre(FamilyReference reference) =>
            _hooks.Contains(reference.ElementId) && reference is { GeometryTag: 1, SubTag: -1 };

        private bool IsLineEnd(FamilyReference reference) =>
            (_hooks.Contains(reference.ElementId) || _hookLegs.Contains(reference.ElementId) || _leaning.Contains(reference.ElementId))
            && reference is { GeometryTag: 0, SubTag: 0 or 1 };

        private bool IsWholeLine(FamilyReference reference) =>
            _lines.TryGetValue(reference.ElementId, out var line) && line.IsStraight && reference is { GeometryTag: 0, SubTag: -1 };

        /// <summary>The line of a profile whose side a reference names as a face: of a plain extrusion, itself or as a member of a
        /// combination (a face of a combination is one of its member's, as the steps that added the members say); null otherwise.
        /// A side of a blend leans, and has no one line.</summary>
        private FamilySketchLine? SideLine(FamilyReference reference)
        {
            int id = reference.ElementId, tag = reference.GeometryTag;
            if (_combinations.TryGetValue(id, out var combination))
            {
                if (combination.Faces?.GetValueOrDefault(tag) is not { } origin || !combination.Members.Contains(origin.Member)) return null;
                (id, tag) = (origin.Member, origin.Tag);
            }
            return reference.SubTag == -1 && _extrusions.TryGetValue(id, out var extrusion) && extrusion.Blend == null
                && extrusion.FaceHistory.TryGetValue(tag, out var face) && face is [3, var key]
                && extrusion.ProfileCurves.TryGetValue(key, out var curve) && _lines.TryGetValue(curve.LineId, out var line)
                && line.IsStraight ? line : null;
        }

        // The points a dimension along no axis keeps on a plane no stay holds, which slide with the plane across it (see PlaceAlong):
        // the plane's place, the point's, the tie of the two and the plane.
        private readonly List<(int Datum, int Moving, Equation Tie, int Plane)> _slidPoints = [];

        /// <summary>A point slides with its plane only where the other relations place the plane. Where none does, which of the plane
        /// and the side that is measured from it Revit moves was not seen, so the plane stays where it is saved and the dimension
        /// moves the side, as for a plane no type moves; a type that moves it is refused.</summary>
        private void HoldUnplacedSlidPoints()
        {
            if (_slidPoints.Count == 0) return;
            var sliding = _slidPoints.Select(slid => Root(slid.Moving)).ToHashSet();
            var staying = _planes.Values.Where(plane => plane.Stays && _keys.TryGetValue(("datum", plane.ElementId), out _))
                .Select(plane => Root(_keys[("datum", plane.ElementId)])).ToHashSet();
            var others = new FamilyModel([.. Enumerable.Range(0, _nodes.Count).Select(node => new FamilyVariable(_nodes[node].Stored,
                    _nodes[Root(node)].Anchored || staying.Contains(Root(node))))],
                [.. _equations.Where(e => !e.IsWeak && !e.IsAssumed && !e.Terms.Any(term => sliding.Contains(Root(term.Node))))
                    .Select(e => new FamilyEquation([.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                        e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))], []);
            foreach (var (datum, moving, tie, plane) in _slidPoints.Where(slid => Undetermined(others, [Root(slid.Datum)])))
            {
                _equations.RemoveAll(equation => ReferenceEquals(equation, tie));
                _nodes[moving].Anchored = true;
                _stays.Add(([datum], plane, false));
            }
        }

        private int PlaceAlong(FamilyDimensionRecord dimension, int index, double[] direction)
        {
            var reference = dimension.References[index];
            if (dimension.IsAlignment && SideLine(reference) is { } side) reference = new(side.Id, 0, -1);
            string what = $"slanted dimension {Text(dimension.Id)} measured to element {reference.ElementId}";
            if (_planes.TryGetValue(reference.ElementId, out var plane))
            {
                // A plane across no axis, measured square to itself: its place is its distance from the origin, signed by the way the
                // dimension runs, and it stays where it is.
                if (plane.Origin.Length == 3 && AxisOf(plane.Normal) == null && _fixedPlanes.Contains(plane.ElementId)
                    && dimension.RefPoints is { } slantedPoints
                    && slantedPoints.Count == dimension.References.Count && slantedPoints[index].All(double.IsFinite))
                {
                    double size = Math.Sqrt(plane.Normal.Sum(component => component * component));
                    double[] unit = [.. plane.Normal.Select(component => component / size)];
                    double facing = Enumerable.Range(0, 3).Sum(axis => direction[axis] * unit[axis]);
                    double offset = Enumerable.Range(0, 3).Sum(axis => unit[axis] * plane.Origin[axis]);
                    if (!(Math.Abs(Math.Abs(facing) - 1) <= Tolerance)
                        || !(Math.Abs(Enumerable.Range(0, 3).Sum(axis => unit[axis] * slantedPoints[index][axis]) - offset) <= Tolerance))
                        throw Unsupported(what);
                    int slantedDatum = Keyed(("slanted datum", plane.ElementId), offset, plane.ElementId);
                    _nodes[slantedDatum].Anchored = true;
                    if (facing > 0) return slantedDatum;
                    int behind = Add(-offset);
                    _equations.Add(new([(behind, 1), (slantedDatum, 1)], null, 1, 0, dimension.Id, false));
                    return behind;
                }
                if (plane.Origin.Length != 3 || AxisOf(plane.Normal) is not int across || dimension.RefPoints is not { } points
                    || points.Count != dimension.References.Count || !points[index].All(double.IsFinite)
                    || !(Math.Abs(points[index][across] - plane.Origin[across]) <= Tolerance))
                    throw Unsupported(what);
                var point = points[index];
                // Where the plane is, the point is, and it stays there: the plane it is on may not move in a type.
                int datum = Resolve(reference, across, dimension.Id);
                if (!plane.Stays && Math.Abs(direction[across]) > Tolerance)
                {
                    // The point is where the dimension meets the plane, and it moves with the plane across it (and no other way).
                    int moving = Add(Enumerable.Range(0, 3).Sum(axis => direction[axis] * point[axis]));
                    var tie = new Equation([(moving, 1), (datum, -direction[across])], null, 1,
                        Enumerable.Range(0, 3).Where(axis => axis != across).Sum(axis => direction[axis] * point[axis]), dimension.Id, false);
                    _equations.Add(tie);
                    _slidPoints.Add((datum, moving, tie, plane.ElementId));
                    return moving;
                }
                if (!plane.Stays) _stays.Add((new List<int> { datum }, plane.ElementId, false));
                return Add(Enumerable.Range(0, 3).Sum(axis => direction[axis] * point[axis]), anchored: true);
            }
            if (IsArcCentre(reference) && _lines[reference.ElementId] is { Arc: { } circle } round
                && AxisOf(Normal(circle)) is int square && Math.Abs(direction[square]) <= Tolerance)
            {
                // The centre of an arc in the plane of the direction is a point of two coordinates, as the end of a line is.
                int p = (square + 1) % 3, q = (square + 2) % 3;
                int spot = Add(direction[p] * circle.Center[p] + direction[q] * circle.Center[q]);
                _equations.Add(new([(spot, 1), (Centre(round, p), -direction[p]), (Centre(round, q), -direction[q])],
                    null, 1, 0, dimension.Id, false, IsMixed: true));
                return spot;
            }
            if (!_lines.TryGetValue(reference.ElementId, out var line) || reference is not { GeometryTag: 0, SubTag: -1 or 0 or 1 }
                || !(line.IsStraight || line.Arc != null && _hooks.Contains(line.Id) && reference.SubTag is 0 or 1)
                || LineSketchNormal(line.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal
                || Math.Abs(direction[normal]) > Tolerance || Math.Abs(line.End[normal] - line.Start[normal]) > Tolerance)
                throw Unsupported(what);
            int u = (normal + 1) % 3, v = (normal + 2) % 3;
            int end = reference.SubTag == 1 ? 1 : 0;
            _measuredSlanted.Add((dimension.Id, line.Id));
            if (reference.SubTag == -1)
            {
                // A whole line is measured to across its own direction, which it keeps in every type or it is no place.
                double along = direction[u] * (line.End[u] - line.Start[u]) + direction[v] * (line.End[v] - line.Start[v]);
                if (!_slanted.Contains(line.Id) || Math.Abs(along) > Tolerance) throw Unsupported(what);
                _measuredAcross.Add((dimension.Id, line.Id));
                if (dimension.References.Any(other => _planes.TryGetValue(other.ElementId, out var side) && side.Origin.Length == 3
                        && AxisOf(side.Normal) == null))
                    if (!_parallelToPlane.TryAdd(line.Id, (dimension.Id, direction))
                        || Enumerable.Range(0, 3).Any(axis => Math.Abs(_parallelToPlane[line.Id].Direction[axis] - direction[axis]) > Tolerance))
                        throw Unsupported(what);
            }
            var corner = end == 1 ? line.End : line.Start;
            int place = Add(direction[u] * corner[u] + direction[v] * corner[v]);
            _equations.Add(new([(place, 1), (Slot(line, end, u), -direction[u]), (Slot(line, end, v), -direction[v])],
                null, 1, 0, dimension.Id, false, IsMixed: true));
            return place;
        }

        /// <summary>The coordinate along <paramref name="axis"/> of a face of an imported drawing, which only a locked alignment names:
        /// the face lies where the other reference of that alignment lies. The drawing stands where the file has it (see
        /// <see cref="CheckImports"/>), so that place is held where it is saved and a type that moves it is refused.</summary>
        private int OnImport(int import, FamilyReference reference, int axis, int source)
        {
            var alignment = records.Dimensions.FirstOrDefault(dimension => dimension.Id == source);
            var others = alignment?.References.Where(other => other.ElementId != import).ToList();
            // A partner that is an import or a model text itself would name no place, and asking for its place would ask for this one in turn.
            if (reference.SubTag != -1 || alignment is not { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag] }
                    || alignment.SegmentValues is not [var gap] || Math.Abs(gap) > Tolerance || others is not [var partner]
                    || records.Imports!.Contains(partner.ElementId) || _texts.ContainsKey(partner.ElementId))
                throw Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {import}");
            int node = Resolve(partner, axis, source);
            if (double.IsNaN(_nodes[node].Stored)) throw Unsupported($"reference of {source} to tag {reference.GeometryTag} of element {import}");
            _stays.Add(([node], import, false));
            return node;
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
                // An end of an arc, or of a line along no axis, outside the profile is a place of its own that no form stands
                // on: it takes part as it is.
                if (reference.SubTag is 0 or 1)
                    // The ends of a closed curve that is read as its halves are tied to nothing of it.
                    return (line.IsStraight || line.Arc != null || _ellipses.Contains(id) || _storedLines.Contains(id)) && !_halved.Contains(id)
                        ? Slot(line, reference.SubTag, axis)
                        : throw Unsupported($"curve {id} measured by {source}");
            }
            if (_ellipses.Contains(id) || _storedLines.Contains(id) && _lines[id].Ellipse != null && reference is { GeometryTag: 1, SubTag: -1 })
                return OnEllipse(_lines[id], reference, axis, source);
            // The centre of an arc, likewise; of a profile arc, along an axis of its plane. What is measured to the whole arc
            // is no place.
            if (_lines.TryGetValue(id, out var arc) && arc.Arc != null && reference is { GeometryTag: 1, SubTag: -1 })
                return !IsProfileArc(id) || AxisOf(Normal(arc.Arc)) is int square && square != axis
                    ? Centre(arc, axis) : throw Unsupported($"centre of arc {id} measured by {source}");
            if (_extrusions.TryGetValue(id, out var extrusion)) return OnExtrusion(extrusion, reference, axis, source);
            if (_profilePlanes.TryGetValue(id, out var drawn)) return OnProfilePlane(drawn.Sweep, drawn.Plane, axis, source);
            if (_storedProfilePlanes.TryGetValue(id, out var storedPlane)) return OnStoredProfilePlane(storedPlane.Sweep, storedPlane.Plane, axis, source);
            // A plane of a swept blend through its path line is where the line is along the axis it is across.
            if (_blendPlanes.TryGetValue(id, out var through) && reference is { GeometryTag: 0, SubTag: -1 } && through.Axis == axis)
                return Slot(_lines[through.Line], -1, axis);
            if (_sweeps.TryGetValue(id, out var sweep)) return OnSweep(sweep, reference, axis, source);
            if (_revolutions.TryGetValue(id, out var revolution)) return OnRevolution(revolution, reference, axis, source);
            if (_instances.TryGetValue(id, out var instance)) return OnInstance(instance, reference, axis, source);
            if (_texts.TryGetValue(id, out var text)) return OnText(text, reference, axis, source);
            if (records.Imports?.Contains(id) == true) return OnImport(id, reference, axis, source);
            // A face splitter is measured as the line it is drawn with.
            if (_splitters.TryGetValue(id, out int splitLine) && reference is { GeometryTag: 0, SubTag: -1 })
                return Resolve(new(splitLine, 0, -1), axis, source);
            // A face of a combination is a face of one of its members, as the steps that added the members say.
            // An edge of one is an edge of a member, as the same steps say.
            if (_combinations.TryGetValue(id, out var combination))
            {
                FamilyFaceOrigin origin = default, onEdge = default;
                bool face = combination.Faces?.TryGetValue(reference.GeometryTag, out origin) == true;
                bool edge = combination.Edges?.TryGetValue(reference.GeometryTag, out onEdge) == true;
                if (edge) origin = onEdge;
                // The member reads a tag as a face of its own first: where it has a face with the number of the edge, which one the
                // reference names is not known.
                bool both = edge && _extrusions.TryGetValue(origin.Member, out var memberForm) && memberForm.FaceHistory.ContainsKey(origin.Tag);
                return face != edge && !both && combination.Members.Contains(origin.Member)
                    ? Resolve(new(origin.Member, origin.Tag, reference.SubTag), axis, source)
                    : throw Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {id}");
            }
            // A member of an array, to a dimension that keeps them spaced: its tag is the axis, and the place of the group along it is
            // that of its one instance, as far from it in every member, as they are copies. The saved state checks that.
            if (_arrayGroups.TryGetValue(id, out var member))
                return _spacings.Contains(source) && reference.GeometryTag == axis && reference.SubTag == -1
                    ? OriginNode(member.Instance, axis)
                    : throw Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {id}");
            throw Unrecognized($"reference of {source} to element {id}");
        }

        /// <summary>An array whose members some type shows is read when each member is a group of one instance the family shows,
        /// and each of its dimensions keeps the members spaced (<see cref="FamilyDimensionRecord.SpacesArray"/>), measuring them in
        /// their order. One whose members no type shows places nothing that is drawn, and is not read.</summary>
        private void CheckArrays()
        {
            foreach (var array in records.Arrays)
            {
                var members = array.Groups.Select(group => records.Referrers
                    .Where(r => r is { ClassName: "ElementGroup", Field: FamilyEmptyContent.GroupMemberField } && r.RecordId == group)
                    .Select(r => _instances.GetValueOrDefault(r.TargetId)).ToList()).ToList();
                if (members.All(held => held.All(instance => instance is { Shown: false })))
                {
                    _unseenGroups.UnionWith(array.Groups);
                    continue;
                }
                // One member spaces nothing, and no array of Revit has so few.
                if (array.Groups.Count < 2) throw Unsupported($"array {array.Id}");
                for (int index = 0; index < array.Groups.Count; index++)
                    if (members[index] is not [{ Shown: true } instance]
                        || _arrayGroups.Values.Any(other => other.Instance.Id == instance.Id)
                        || !_arrayGroups.TryAdd(array.Groups[index], (array, index, instance)))
                        throw Unsupported($"group {array.Groups[index]} of array {array.Id}");
                bool Spaces(int id) => records.Dimensions.FirstOrDefault(dimension => dimension.Id == id) is { SpacesArray: true } spacing
                    && (spacing.References.Select(reference => reference.ElementId).SequenceEqual(array.Groups)
                        || spacing.References.Select(reference => reference.ElementId).SequenceEqual(array.Groups.Reverse()));
                if (!array.DimensionIds.All(Spaces)) throw Unrecognized($"dimensions of array {array.Id}");
            }
        }

        /// <summary>A radial array whose members some type shows is read when each member is a group of one instance the family
        /// shows, the instances are copies of one another that stand as the array turns the original about the circle of its
        /// radius (the saved state is checked here: the stored places and, where the members turn, the stored stands), and one
        /// dimension measures that radius and nothing else names a member. Nothing else holds a member where it stands in the
        /// plane of the turn, so a type places them all from the radius (<see cref="RelateRadii"/>). The count and angles are
        /// those the file stores; a different count is safe only when neither the members nor their placements are needed.</summary>
        private void CheckRadialArrays()
        {
            foreach (var array in records.RadialArrays)
            {
                var dimensions = records.RadialDimensions ?? [];
                // A radius dimension may only measure. Even without it, the placements are only known for the saved count.
                int radiusDimensions = dimensions.Count(radial => radial.Arc.ElementId == array.Id);
                if (array.CountParameterId == null && radiusDimensions == 0) continue;
                var members = array.Groups.Select(group => records.Referrers
                    .Where(r => r is { ClassName: "ElementGroup", Field: FamilyEmptyContent.GroupMemberField } && r.RecordId == group)
                    .Select(r => _instances.GetValueOrDefault(r.TargetId)).ToList()).ToList();
                if (members.All(held => held.All(instance => instance is { Shown: false }))) continue;
                var refused = Unsupported($"radial array {array.Id}");
                if (array.Groups.Count < 2 || members.Any(held => held is not [{ Shown: true }])) throw refused;
                var instances = members.Select(held => held[0]!).ToList();
                if (radiusDimensions == 0)
                {
                    // Only the count is driven. Keep the stored stands without imposing the radius solver's frame.
                    Register();
                    continue;
                }
                var (circle, first) = (array.Circle, instances[0]);
                double[] normal = [circle.XAxis[1] * circle.YAxis[2] - circle.XAxis[2] * circle.YAxis[1],
                    circle.XAxis[2] * circle.YAxis[0] - circle.XAxis[0] * circle.YAxis[2],
                    circle.XAxis[0] * circle.YAxis[1] - circle.XAxis[1] * circle.YAxis[0]];
                if (AxisOf(normal) is not int about || array.Offset.Any(offset => Math.Abs(offset) > Tolerance)
                    || Math.Abs(array.Angles[0]) > Tolerance || !(circle.Radius > Tolerance)
                    || Math.Abs(normal.Sum(c => c * c) - 1) > Tolerance
                    || instances.Any(instance => instance.SymbolId != first.SymbolId || instance.MasterSymbolId != first.MasterSymbolId
                        || instance.HostId != first.HostId || instance.Host != first.Host
                        || records.CutForms.Values.Any(cutters => cutters.Contains(instance.Id))))
                    throw refused;
                // The turn of a vector about the axis through the centre by an angle, counter-clockwise looking against the normal.
                double[] Turn(double[] vector, double angle)
                {
                    double along = normal[0] * vector[0] + normal[1] * vector[1] + normal[2] * vector[2];
                    double[] cross = [normal[1] * vector[2] - normal[2] * vector[1], normal[2] * vector[0] - normal[0] * vector[2],
                        normal[0] * vector[1] - normal[1] * vector[0]];
                    return [.. Enumerable.Range(0, 3).Select(i => vector[i] * Math.Cos(angle) + cross[i] * Math.Sin(angle)
                        + normal[i] * along * (1 - Math.Cos(angle)))];
                }
                double[] Around(double[] point) => [.. Enumerable.Range(0, 3).Select(i => point[i] - circle.Center[i])];
                double distance = Math.Sqrt(Around(first.Origin).Where((_, i) => i != about).Sum(c => c * c));
                if (!(Math.Abs(distance - circle.Radius) <= Tolerance)) throw refused;
                for (int index = 0; index < instances.Count; index++)
                {
                    var (instance, angle) = (instances[index], array.Angles[index]);
                    var place = Turn(Around(first.Origin), angle);
                    bool stands = Enumerable.Range(0, 3).All(i => Math.Abs(circle.Center[i] + place[i] - instance.Origin[i]) <= Tolerance)
                        && Enumerable.Range(0, 3).All(column => Enumerable.Range(0, 3).All(row => Math.Abs(
                            (array.TurnsMembers ? Turn(first.Basis[column], angle) : first.Basis[column])[row] - instance.Basis[column][row]) <= Tolerance));
                    if (!stands) throw refused;
                }
                var ids = array.Groups.Concat(instances.Select(instance => instance.Id)).Append(array.Id).ToHashSet();
                // At most one dimension of the radius; no other relation names the array, a group or a member.
                if (radiusDimensions > 1
                    || dimensions.Any(radial => radial.Arc.ElementId != array.Id && ids.Contains(radial.Arc.ElementId))
                    || records.Dimensions.Any(dimension => dimension.References.Any(reference => ids.Contains(reference.ElementId)))
                    || Angles.Any(angle => angle.References.Any(reference => ids.Contains(reference.ElementId)))
                    || records.ArcAlignments.Any(alignment => ids.Contains(alignment.First.ElementId) || ids.Contains(alignment.Second.ElementId)))
                    throw Unrecognized($"dimensions of radial array {array.Id}");
                Register();

                void Register()
                {
                    var occupied = _arrayGroups.Values.Select(member => member.Instance.Id)
                        .Concat(_radialGroups.Values.Select(member => member.Instance.Id)).ToHashSet();
                    for (int index = 0; index < instances.Count; index++)
                        if (!occupied.Add(instances[index].Id) || !_radialGroups.TryAdd(array.Groups[index], (array, index, instances[index])))
                            throw refused;
                    _radialArrays.Add(array.Id, array);
                }
            }
        }

        // Arrays whose placements are needed even if the members are hidden. For a linear array held by its last member, only
        // the interior positions change. A radial array stores angles only for its saved count, so guard every member it hosts on.
        private HashSet<int> ReadBetween()
        {
            var between = _arrayGroups.Values
                .Where(member => member.Array.LastHeld && member.Index > 0 && member.Index < member.Array.Groups.Count - 1)
                .Select(member => (Instance: member.Instance.Id, Array: member.Array.Id))
                .Concat(_radialGroups.Values
                    .Select(member => (Instance: member.Instance.Id, Array: member.Array.Id)))
                .ToDictionary(member => member.Instance, member => member.Array);
            return [.. records.Dimensions.Where(d => !d.OnlyShows).SelectMany(d => d.References)
                .Concat(Angles.SelectMany(angle => angle.References))
                .Select(reference => reference.ElementId)
                // What stands on a member moves with it.
                .Concat(StoodOn)
                // An instance on a plane that is not followed names its host alone.
                .Concat((records.Instances ?? []).Where(instance => instance.Host == null).Select(instance => instance.HostId))
                .Where(between.ContainsKey).Select(id => between[id])];
        }

        private bool IsArrayMember(int instance) => _arrayGroups.Values.Any(member => member.Instance.Id == instance)
            || _radialGroups.Values.Any(member => member.Instance.Id == instance);

        /// <summary>Each instance that cuts a form out is a shown instance of the family that no type hides by a parameter, and an
        /// array of cutters is made of cutters only, all of them cutting the same forms.</summary>
        private void CheckCutters()
        {
            foreach (var (form, cutters) in records.CutForms)
                foreach (int cutter in cutters)
                    if (_instances.GetValueOrDefault(cutter) is not { Shown: true } || BoundOf(cutter, BuiltInParameter.IS_VISIBLE_PARAM) != null)
                        throw Unsupported($"cutter {cutter} of element {form}");
            foreach (var array in _arrayGroups.Values.Select(member => member.Array).Distinct())
            {
                var members = _arrayGroups.Values.Where(member => member.Array == array).Select(member => member.Instance.Id).ToList();
                foreach (var cutters in records.CutForms.Values)
                    if (members.Count(cutters.Contains) is > 0 and var some && some != members.Count)
                        throw Unsupported($"array {array.Id} of cutters and other instances");
            }
        }

        // The family parameter a property of an element is bound to, when one is.
        private long? BoundOf(int element, BuiltInParameter property) => records.Associations
            .Where(a => a.ElementId == element && a.ElementPropertyId == (long)property)
            .Select(a => (long?)a.FamilyParameterId).FirstOrDefault();

        /// <summary>The stand of an instance is a turn or a reflection, and the plane it stands on, when it names one, is square
        /// to an axis.</summary>
        private void CheckInstance(FamilyInstanceRecord instance)
        {
            if (!_symbols.ContainsKey(instance.SymbolId) || !_symbols.ContainsKey(instance.MasterSymbolId))
                throw Unrecognized($"symbol of instance {instance.Id}");
            var basis = instance.Basis;
            double Dot(int a, int b) => Enumerable.Range(0, 3).Sum(row => basis[a][row] * basis[b][row]);
            if (instance.Origin.Length != 3 || basis.Length != 3 || basis.Any(column => column.Length != 3)
                || !Enumerable.Range(0, 3).All(a => Enumerable.Range(0, 3).All(b => Math.Abs(Dot(a, b) - (a == b ? 1 : 0)) <= Tolerance)))
                throw Unsupported($"stand of instance {instance.Id}");
            // The cuff of an outlet leg stands on a face square to the leg, which is read after this first look (FindOutletLegs).
            if (instance.HostId > 0 && (instance.HostNormal == null || AxisOf(instance.HostNormal) == null && _outletLegsFound && !_outletCuffs.ContainsKey(instance.Id)))
                throw Unsupported($"work plane of instance {instance.Id}");
        }

        // A model text stands in its work plane, which is square to an axis, and a parameter may only show or hide it. It has no
        // symbol: a dimension to it is a reference to an element that takes no part.
        private void CheckText(FamilyInstanceRecord text)
        {
            if (text.HostNormal == null || AxisOf(text.HostNormal) == null) throw Unsupported($"work plane of model text {text.Id}");
            if (records.Associations.FirstOrDefault(a => a.ElementId == text.Id
                    && a.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM) is { } driven)
                throw Unrecognized($"association {driven.ElementPropertyId} of element {text.Id}");
        }

        /// <summary>The coordinate along <paramref name="axis"/> of a plane of the symbol of an instance, which is the coordinate
        /// of the point the instance stands at when the plane goes through it. Where a plane that does not goes depends on the
        /// parameters of the family it is of: it stands as far from that point as the saved type has it, in the types that give
        /// the instance what the saved type does (see <see cref="FamilyHeldPlane"/>). So does a planar face of the shape the file
        /// stores for the symbol, or a straight reference line of it across the axis, wherever it is.</summary>
        private int OnInstance(FamilyInstanceRecord instance, FamilyReference reference, int axis, int source)
        {
            CheckInstance(instance);
            var symbol = _symbols[instance.SymbolId];
            // What a dimension measures of an instance that turns with a revolution would turn with it: only the plane its image is
            // aligned to, in the frame before the turn, and a planar face of its stored shape of an instance off the axis, which the
            // loaded family places again for the turn (FamilyHeldPlaces), are read.
            if (_stands.ContainsKey(instance.Id))
            {
                bool imaged = _standImages.TryGetValue(instance.Id, out var image);
                bool aligned = imaged && image.Alignment == source;
                bool onFace = _offAxis.ContainsKey(instance.Id) && reference.SubTag == -1 && symbol.Faces.ContainsKey(reference.GeometryTag)
                    && !symbol.Planes.ContainsKey(reference.GeometryTag) && !symbol.Lines.ContainsKey(reference.GeometryTag);
                // The plane of the image is placed before the turn, whoever measures it.
                if (!(aligned || onFace) || imaged && image.PlaneTag == reference.GeometryTag && !aligned)
                    throw Unsupported($"measure of {source} to instance {instance.Id} that turns");
            }
            // An instance turned by an angle keeps only the point it turns about, and the planes square to the axis it turns about.
            int? turnsAbout = _spins.TryGetValue(instance.Id, out var spin) ? 3 - spin.Across - spin.Normal : null;
            int tag = reference.GeometryTag;
            // A vector of the symbol as the stand turns it into the frame of the family.
            double[] Turned(double[] vector) =>
                [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(column => vector[column] * instance.Basis[column][row]))];
            if (reference.SubTag != -1)
            {
                // An end of a reference line of the symbol that the stored extent of the line puts on the plane across the axis through
                // the point the instance stands at: it is that place, as long as the instance is given what the saved type gives it.
                if (reference.SubTag is not (0 or 1) || symbol.Planes.ContainsKey(tag) || symbol.Faces.ContainsKey(tag)
                        || !symbol.Lines.TryGetValue(tag, out var end) || double.IsNaN(reference.SubTag == 0 ? end.Start : end.End)
                        || Math.Abs(Turned([.. Enumerable.Range(0, 3).Select(i => end.Origin[i]
                            + (reference.SubTag == 0 ? end.Start : end.End) * end.Direction[i])])[axis]) > Tolerance)
                    throw Unrecognized($"reference of {source} to tag {tag} of element {instance.Id}");
                string what = $"end of line {tag} of instance {instance.Id} measured by {source}";
                // The end of a line that starts at the point the instance stands at is that point.
                if (end.Origin.All(c => Math.Abs(c) <= Tolerance) && Math.Abs(reference.SubTag == 0 ? end.Start : end.End) <= Tolerance)
                    return HeldNode(instance, tag, axis, 0, what);
                // Any other end moves with the turn of an instance, except along the axis it turns about. It is there in the saved type
                // only: the loaded family may put it elsewhere when it is given something else.
                return turnsAbout is int about && axis != about ? throw Unsupported($"measure of {source} to instance {instance.Id} that turns")
                    : HeldNode(instance, tag, axis, 0, what, reference.SubTag);
            }
            // A reference line of the symbol along the axis the instance turns about, through its origin, is where the origin is across
            // that axis whatever the turn.
            bool onTurnAxis = turnsAbout is int spinAxis && !symbol.Planes.ContainsKey(tag) && !symbol.Faces.ContainsKey(tag)
                && symbol.Lines.TryGetValue(tag, out var spun) && AxisOf(Turned(spun.Direction)) == spinAxis
                && Enumerable.Range(0, 3).Where(i => i != spinAxis).All(i => Math.Abs(Turned(spun.Origin)[i]) <= Tolerance);
            if (turnsAbout is int turnedAbout && axis != turnedAbout && !onTurnAxis) throw Unsupported($"measure of {source} to instance {instance.Id} that turns");
            if (symbol.Planes.TryGetValue(tag, out var plane))
            {
                string what = $"plane {tag} of instance {instance.Id} measured by {source}";
                if (AxisOf(Turned(plane.Normal)) != axis) throw Unsupported(what);
                // The stand is a turn or a reflection, so the plane is as far from the point along its turned normal as in the symbol.
                double distance = Enumerable.Range(0, 3).Sum(i => plane.Normal[i] * plane.Origin[i]);
                // A plane through the saved origin can move when the loaded family changes type.
                return HeldNode(instance, tag, axis, Turned(plane.Normal)[axis] * distance, what);
            }
            // A face of the stored shape or a reference line is where the saved type has it even through the origin. A tag both
            // have does not say which is measured.
            if (symbol.Faces.ContainsKey(tag) && symbol.Lines.ContainsKey(tag))
                throw Unrecognized($"reference of {source} to tag {tag} of element {instance.Id}");
            if (symbol.Faces.TryGetValue(tag, out var face))
            {
                string what = $"face {tag} of instance {instance.Id} measured by {source}";
                return AxisOf(Turned(face.Normal)) == axis ? HeldNode(instance, tag, axis, Turned(face.Origin)[axis], what)
                    : throw Unsupported(what);
            }
            if (symbol.Lines.TryGetValue(tag, out var line))
            {
                string what = $"line {tag} of instance {instance.Id} measured by {source}";
                return Math.Abs(Turned(line.Direction)[axis]) <= Tolerance ? HeldNode(instance, tag, axis, Turned(line.Origin)[axis], what)
                    : throw Unsupported(what);
            }
            // A face or an edge of a form that the type of the symbol hides is not stored: it lies where the other reference of the locked
            // alignment that names it lies in the saved type. A type that gives the instance other numbers is refused (HoldSymbol).
            // A partner that may be placed by an alignment itself could ask for this place in turn, without end: none is read.
            if (symbol.FormParts.ContainsKey(tag) && records.Dimensions.FirstOrDefault(dimension => dimension.Id == source)
                    is { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag], SegmentValues: [var gap] } alignment
                && Math.Abs(gap) <= Tolerance && alignment.References.Where(other => other.ElementId != instance.Id).ToList() is [var partner]
                && !_instances.ContainsKey(partner.ElementId) && !_texts.ContainsKey(partner.ElementId)
                && records.Imports?.Contains(partner.ElementId) != true)
            {
                double at = _nodes[Resolve(partner, axis, source)].Stored;
                string what = $"form part {tag} of instance {instance.Id} measured by {source}";
                return !double.IsNaN(at) ? HeldNode(instance, tag, axis, at - instance.Origin[axis], what) : throw Unsupported(what);
            }
            throw Unrecognized($"reference of {source} to tag {tag} of element {instance.Id}");
        }

        /// <summary>The coordinate along <paramref name="axis"/> of a plane of a model text, which only a locked alignment names: the
        /// plane lies where the other reference of that alignment lies in the saved type, so it stands as far from the origin of the
        /// text in every type, which no type changes.</summary>
        private int OnText(FamilyInstanceRecord text, FamilyReference reference, int axis, int source)
        {
            var alignment = records.Dimensions.FirstOrDefault(dimension => dimension.Id == source);
            var key = ("text plane", text.Id, reference.GeometryTag, axis);
            if (_keys.TryGetValue(key, out int known)) return Root(known);
            var others = alignment?.References.Where(other => other.ElementId != text.Id).ToList();
            if (reference.SubTag != -1 || alignment is not { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag] }
                    || alignment.SegmentValues is not [var gap] || Math.Abs(gap) > Tolerance || others is not [var partner]
                    || _texts.ContainsKey(partner.ElementId)) // it would ask for this place in turn
                throw Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {text.Id}");
            double at = _nodes[Resolve(partner, axis, source)].Stored;
            if (double.IsNaN(at)) throw Unsupported($"reference of {source} to tag {reference.GeometryTag} of element {text.Id}");
            int node = Keyed(key, at, text.Id);
            _equations.Add(new([(node, 1), (OriginNode(text, axis), -1)], null, 1, at - text.Origin[axis], text.Id, false));
            return node;
        }

        /// <summary>The coordinate along <paramref name="axis"/> of what the symbol of an instance has <paramref name="offset"/>
        /// from the point the instance stands at in the saved type, held there (see <see cref="FamilyHeldPlane"/>). An
        /// <paramref name="end"/> of a line is a place of its own, not that of the whole line.</summary>
        private int HeldNode(FamilyInstanceRecord instance, int tag, int axis, double offset, string what, int? end = null)
        {
            int origin = OriginNode(instance, axis);
            object key = end is int one ? ("instance line end", instance.Id, tag, one, axis) : ("instance plane", instance.Id, tag, axis);
            int node = Keyed(key, instance.Origin[axis] + offset, instance.Id);
            _equations.Add(new([(node, 1), (origin, -1)], null, 1, offset, instance.Id, false, Held: (tag, axis, end)));
            HoldSymbol(instance, what);
            return Root(node);
        }

        /// <summary>What an instance takes from the family it is of stays as the saved type has it: a type that gives the instance
        /// another of its numbers is refused (see <see cref="FamilyHeldPlane"/>).</summary>
        private void HoldSymbol(FamilyInstanceRecord instance, string what)
        {
            if (!_heldPlanes.ContainsKey(instance.Id))
                _heldPlanes.Add(instance.Id, new(instance.Id, [.. records.Associations
                    .Where(association => association.ElementId == instance.Id
                        && association.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM)
                    .Concat(new[] { instance.SymbolId, instance.MasterSymbolId }.Distinct().SelectMany(id => _symbols[id].Associations))
                    .Select(association => association.FamilyParameterId).Distinct().Order()], what));
        }

        // The instances that stand on a cap of a revolution whose angle a parameter gives, which turn with it.
        private readonly Dictionary<int, FamilyStandTurn> _stands = [];

        // The stands whose instance is off the axis of its revolution, with the revolution.
        private readonly Dictionary<int, FamilyRevolutionRecord> _offAxis = [];

        // The coordinate of the sketch plane of a revolution along its normal, which an instance that stands off its axis follows too.
        private readonly Dictionary<int, int> _revolutionPlanes = [];

        private int RevolutionPlane(FamilyRevolutionRecord revolution, int normal)
        {
            if (!_revolutionPlanes.TryGetValue(revolution.Id, out int plane))
                _revolutionPlanes.Add(revolution.Id, plane = PlaneNode(revolution.PlaneHost, revolution.PlaneOrigin[normal], normal, revolution.Id));
            return plane;
        }

        /// <summary>A sketch of reference lines that no form is drawn from, nothing stands on, and nothing refers to but dimensions
        /// of known flags (no angle, no radius) that name no parameter: its lines are placed by reference planes that are older than they are, which
        /// stay where they are while the lines follow them (the younger gives way: <see cref="IsYounger"/>), and it draws nothing.
        /// A scaffold, whose lines only show distances to planes older than every line of it, holds nothing whatever the age of its
        /// sketch; a parameter may show or hide its lines.
        /// Along each axis it relates to one plane only, or to planes the family's own dimensions hold to each other
        /// (<see cref="HeldTogether"/>), so it holds no two planes to each other. Its lines are then no relation of
        /// the model, and what names them is read by nothing.</summary>
        private void FindDraggedSketches()
        {
            var forms = FormSketches();
            foreach (int sketch in _lines.Values.Select(line => line.SketchId).Where(id => id > 0).Distinct().Order().ToList())
            {
                var lines = _lines.Values.Where(line => line.SketchId == sketch).ToList();
                var ids = lines.Select(line => line.Id).ToHashSet();
                if (forms.Contains(sketch) || _inertSketches.Contains(sketch) || _apartSketches.Contains(sketch)
                    || lines.Any(line => line.IsRevolutionAxis || line.Ellipse != null || line.CircleId != null || line.Member != null)
                    || records.Constraints.Any(constraint => constraint.SketchId == sketch
                        && constraint.ClassName is not ("VarSketchPPConstrObj" or "VarSketchPtOnArcConstrObj" or "VarSketchArcEndAngleConstrObj")))
                    continue;
                // A held end angle of an arc is let by only where the sketch draws arcs alone and places them by alignments: a line
                // or a length beside it can make a guide that ties radii.
                bool heldAngle = records.Constraints.Any(constraint => constraint.SketchId == sketch
                    && constraint.ClassName == "VarSketchArcEndAngleConstrObj");
                if (heldAngle && (lines.Any(line => line.Arc == null) || records.Dimensions.Any(dimension => !dimension.IsAlignment
                        && !dimension.OnlyShows && dimension.References.Any(reference => ids.Contains(reference.ElementId)))))
                    continue;
                var inside = new HashSet<int>(ids) { sketch };
                var dimensions = records.Dimensions.Where(dimension => dimension.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
                var radii = (records.RadialDimensions ?? []).Where(radial => ids.Contains(radial.Arc.ElementId)).ToList();
                var angles = Angles.Where(angle => angle.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
                var named = dimensions.Select(dimension => dimension.Id).Concat(radii.Select(radial => radial.Id))
                    .Concat(angles.Select(angle => angle.Id)).ToHashSet();
                // The only other things that name the sketch or one of its lines are these, and the plane it is drawn on. What stands on
                // a line follows it: the sketch then places that.
                if (inside.Any(IsStoodOn) || records.ArcAlignments.Any(alignment => ids.Contains(alignment.First.ElementId) || ids.Contains(alignment.Second.ElementId))
                    || records.Referrers.Any(referrer => inside.Contains(referrer.TargetId) && !inside.Contains(referrer.RecordId)
                        && !named.Contains(referrer.RecordId) && referrer.ClassName is not ("SketchPlane" or "PostedWarningElem") && !IsIdleConnector(referrer))
                    || named.Count == 0
                    // A sketch of straight lines only may be a guide, whose angles are read and checked as they were; where arcs
                    // are drawn it is no guide: its angles name no parameter and are read, and what a radius is labelled with no line of it reads.
                    || (angles.Count > 0 || radii.Count > 0) && (!lines.Any(line => line.Arc != null)
                        || angles.Any(angle => angle.ParameterId != -1 || angle.Driven || !IsReadAngle(angle)) || radii.Any(radial => radial.Driven))
                    || dimensions.Any(dimension => !(dimension.HasKnownFlags || dimension.IsUnlockedShown141)
                        // A length names the ends of the lines only: to a whole line it is no place that is read.
                        || !dimension.IsAlignment && dimension.References.Any(reference => ids.Contains(reference.ElementId) && reference.SubTag == -1)))
                    continue;
                // A scaffold that only shows distances: every dimension between it and anything else is unlocked and unlabelled. An
                // unlocked length still keeps the younger of its two ends at the older one, so every line is younger than the planes.
                bool scaffold = angles.Count == 0 && radii.Count == 0 && dimensions.All(dimension => (dimension.OnlyShows
                        || dimension.References.All(reference => ids.Contains(reference.ElementId)))
                    && dimension.References.All(reference => ids.Contains(reference.ElementId) || _planes.ContainsKey(reference.ElementId)
                        && ids.All(id => IsYounger(id, reference.ElementId))));
                // Showing or hiding a line that no form is drawn from changes no form (as in CheckAssociations).
                if (records.Associations.Any(association => (association.ElementId == sketch || ids.Contains(association.ElementId))
                        && (records.LinesAreShape || association.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM)))
                    continue;
                // What each of them relates the sketch to: planes across an axis that are older than every line of it.
                // A plane across the normal of the sketch plane would hold the sketch plane to it, which no line follows.
                int? normalAxis = records.SketchPlanes.TryGetValue(sketch, out var drawnOn) ? AxisOf(drawnOn.Normal) : null;
                bool Plane(FamilyReference reference, out FamilyPlaneRecord plane)
                {
                    if (!_planes.TryGetValue(reference.ElementId, out plane!)) return false;
                    var found = plane;
                    return normalAxis != null && found.Origin.Length == 3 && AxisOf(found.Normal) is int axis && axis != normalAxis
                        && ids.All(id => IsYounger(id, found.ElementId));
                }
                var held = new Dictionary<int, HashSet<int>>();
                // Planes drawn after the sketch: the sketch may hold one, unless the family's dimensions place it with another.
                var later = new List<int>();
                bool dragged = true;
                foreach (var reference in dimensions.SelectMany(dimension => dimension.References.Select(r => (Dimension: dimension, Reference: r)))
                             .Where(pair => !ids.Contains(pair.Reference.ElementId)))
                {
                    if (!Plane(reference.Reference, out var plane)) { dragged = false; continue; }
                    if (!IsYounger(sketch, plane.ElementId)) later.Add(plane.ElementId);
                    // A length that is not equal and not locked or labelled only shows a distance.
                    if (!reference.Dimension.OnlyShows)
                    {
                        if (!held.TryGetValue(AxisOf(plane.Normal)!.Value, out var across)) held[AxisOf(plane.Normal)!.Value] = across = [];
                        across.Add(plane.ElementId);
                    }
                }
                // Planes along one axis that the family's own dimensions hold to each other cannot be held by the sketch too,
                // as long as no length of the sketch is locked or labelled: one could ask for another distance.
                dragged = dragged && held.All(across => across.Value.Count == 1
                        || dimensions.All(dimension => dimension.IsAlignment || dimension.OnlyShows) && HeldTogether(across.Value, across.Key, ids))
                    && later.All(plane => held.Values.Any(across => across.Count > 1 && across.Contains(plane)));
                foreach (var reference in angles.SelectMany(angle => angle.References).Where(reference => !ids.Contains(reference.ElementId)))
                    dragged &= Plane(reference, out var turned) && IsYounger(sketch, turned.ElementId);
                if (!dragged && !scaffold) continue;
                _inertLines.UnionWith(ids);
                _inertSketches.Add(sketch);
                _inertRecords.UnionWith(named);
            }
        }

        /// <summary>Whether the lengths, equalities and alignments between reference planes alone, none of them naming the
        /// <paramref name="sketch"/>, fix the distances between these planes across <paramref name="axis"/>: each of their
        /// differences is a combination of what those say.</summary>
        private bool HeldTogether(IReadOnlySet<int> planes, int axis, HashSet<int> sketch)
        {
            // Rows in echelon form, each with its first plane: a difference the dimensions fix reduces to nothing against them.
            var rows = new Dictionary<int, Dictionary<int, double>>();
            Dictionary<int, double> Reduce(Dictionary<int, double> row)
            {
                while (row.Count > 0 && rows.TryGetValue(row.Keys.Min(), out var lead))
                {
                    double factor = row[row.Keys.Min()] / lead[row.Keys.Min()];
                    foreach (var (plane, weight) in lead)
                        if (Math.Abs(row[plane] = row.GetValueOrDefault(plane) - factor * weight) <= 1e-9) row.Remove(plane);
                }
                return row;
            }
            void Add(params (int Plane, double Weight)[] terms)
            {
                var row = new Dictionary<int, double>();
                foreach (var (plane, weight) in terms)
                    if (Math.Abs(row[plane] = row.GetValueOrDefault(plane) + weight) <= 1e-9) row.Remove(plane);
                if (Reduce(row) is { Count: > 0 } left) rows.Add(left.Keys.Min(), left);
            }
            foreach (var dimension in records.Dimensions)
            {
                var ends = dimension.References.Select(reference => reference.SubTag == -1
                    && _planes.TryGetValue(reference.ElementId, out var plane) && !sketch.Contains(reference.ElementId)
                    && plane.Origin.Length == 3 && AxisOf(plane.Normal) == axis ? plane : null).ToList();
                if (dimension.OnlyShows || !dimension.HasKnownFlags || ends.Any(end => end == null)) continue;
                int Id(int end) => ends[end]!.ElementId;
                // The segment from one plane to the next, pointing the way it is measured in the file.
                double Way(int segment) => Math.Sign(ends[segment + 1]!.Origin[axis] - ends[segment]!.Origin[axis]);
                int? equal = null;
                for (int segment = 0; segment + 1 < ends.Count && segment < dimension.SegmentFlags.Count; segment++)
                {
                    long flags = dimension.SegmentFlags[segment];
                    if (dimension.DrivenSegments.Contains(segment)) continue;
                    // A label that only measures holds nothing.
                    if (flags == FamilyRules.LockedSegmentFlag || dimension.ParameterIds.ElementAtOrDefault(segment) is (> 0 or < -1) and var label
                            && !records.AssumedMeasured.Contains((int)label))
                        Add((Id(segment + 1), 1), (Id(segment), -1));
                    if (flags != FamilyRules.EqualSegmentFlag) continue;
                    if (equal is int first)
                        Add((Id(segment + 1), Way(segment)), (Id(segment), -Way(segment)), (Id(first + 1), -Way(first)), (Id(first), Way(first)));
                    else equal = segment;
                }
            }
            int one = planes.First();
            return planes.All(other => other == one || Reduce(new() { [one] = 1, [other] = -1 }).Count == 0);
        }

        // The instances a labelled angle to a reference line turns about their own origin (FindSpins), the angles that do (and the
        // ones that say the same through reference lines aligned to the instance), and the lines and dimensions that only say it.
        private readonly Dictionary<int, FamilyAngleTurn> _spins = [];
        private readonly Dictionary<int, List<int>> _spinImages = [];
        private readonly HashSet<FamilyAngularDimension> _spinAngles = [];
        // Lines no relation of the model reads, their sketches, and the dimensions, angles and radii of those lines that were checked to
        // hold nothing the model keeps (the images of FindSpins, and the sketches FindDraggedSketches finds).
        private readonly HashSet<int> _inertLines = [];
        private readonly HashSet<int> _inertSketches = [];
        private readonly HashSet<int> _inertRecords = [];

        /// <summary>An instance on a work plane turns in it by the labelled angle between one of its planes and a reference line of
        /// the plane that no type turns (a locked, unlabelled angle holds the line at a slope to a plane across an axis), about its
        /// own origin: the angle is the one of the file at the saved type, and the plane stands at the angle each type gives. A
        /// reference line the family draws in a sketch of its own and aligns to a plane or a line of the instance is a copy of that
        /// direction (an <c>image</c>); the angles it takes part in (to the line, and between two images square to each other) say
        /// the same and are no relation of the model once they agree with the instance at the saved type.</summary>
        private void FindSpins()
        {
            var found = _instances.Values.Where(instance => instance.Shown && instance.HostId > 0)
                .Select(instance => (Instance: instance, Spin: SpinOf(instance))).Where(item => item.Spin != null)
                .ToDictionary(item => item.Instance.Id, item => item.Spin!.Value);
            // The sketch of the images holds no line that is none: a line apart in it may be held by what no angle here says.
            for (bool dropped = true; dropped;)
            {
                var images = found.Values.SelectMany(item => item.Lines).ToHashSet();
                var apart = records.Lines.Where(line => !images.Contains(line.Id) && found.Values.Any(item => item.Lines.Any(image => _lines[image].SketchId == line.SketchId)))
                    .Select(line => line.SketchId).ToHashSet();
                var drop = found.Where(item => item.Value.Lines.Any(image => apart.Contains(_lines[image].SketchId))).Select(item => item.Key).ToList();
                dropped = drop.Count > 0;
                foreach (int id in drop) found.Remove(id);
            }
            foreach (var (id, item) in found)
            {
                _spins.Add(id, item.Turn);
                _spinImages.Add(id, item.Lines);
                _spinAngles.UnionWith(item.Angles);
                _inertRecords.UnionWith(item.Dimensions);
                _inertRecords.UnionWith(item.Angles.Select(angle => angle.Id));
                _inertLines.UnionWith(item.Lines);
                _inertSketches.UnionWith(item.Lines.Select(line => _lines[line].SketchId));
            }
        }

        private (FamilyAngleTurn Turn, List<FamilyAngularDimension> Angles, List<int> Dimensions, List<int> Lines)? SpinOf(FamilyInstanceRecord instance)
        {
            if (instance.HostNormal == null || AxisOf(instance.HostNormal) is not int axis || !_symbols.TryGetValue(instance.SymbolId, out var symbol)
                || IsArrayMember(instance.Id) || _stands.ContainsKey(instance.Id)
                || records.CutForms.Values.Any(cutters => cutters.Contains(instance.Id)))
                return null;
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            // The direction in the plane across the axis of what a reference names of the instance as it stands: a plane of the symbol
            // across that plane, or a straight reference line along it. Null for any other.
            double[]? DirectionOf(FamilyReference reference)
            {
                if (reference.ElementId != instance.Id || reference.SubTag != -1) return null;
                double[] Turned(double[] vector) =>
                    [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(column => vector[column] * instance.Basis[column][row]))];
                double[] direction;
                if (symbol.Planes.TryGetValue(reference.GeometryTag, out var plane) && !symbol.Lines.ContainsKey(reference.GeometryTag))
                {
                    var normal = Turned(plane.Normal);
                    if (Math.Abs(normal[axis]) > Tolerance) return null;
                    // Its line in the plane the instance is in is square to its normal.
                    direction = new double[3];
                    (direction[u], direction[v]) = (-normal[v], normal[u]);
                }
                else if (symbol.Lines.TryGetValue(reference.GeometryTag, out var line) && !symbol.Planes.ContainsKey(reference.GeometryTag)
                    && !symbol.Faces.ContainsKey(reference.GeometryTag))
                    direction = Turned(line.Direction);
                else return null;
                double size = Math.Sqrt(direction.Sum(c => c * c));
                return Math.Abs(direction[axis]) <= Tolerance && size > Tolerance ? [.. direction.Select(c => c / size)] : null;
            }
            // The direction of a straight line of a reference sketch across the axis, as it is drawn.
            double[]? DrawnDirection(int id)
            {
                if (!_lines.TryGetValue(id, out var line) || !line.IsStraight || line.Arc != null || line.Ellipse != null || line.IsRevolutionAxis
                    || LineSketchNormal(line.SketchId) is not { } normal || AxisOf(normal) != axis) return null;
                double[] run = [.. Enumerable.Range(0, 3).Select(i => line.End[i] - line.Start[i])];
                double size = Math.Sqrt(run.Sum(c => c * c));
                return Math.Abs(run[axis]) <= Tolerance && size > Tolerance ? [.. run.Select(c => c / size)] : null;
            }
            // The direction in the plane across the axis of a reference plane that stands across it, as its line in that plane.
            double[]? DatumDirection(int id)
            {
                if (!_planes.TryGetValue(id, out var datum) || datum.Normal.Length != 3 || Math.Abs(datum.Normal[axis]) > Tolerance) return null;
                double[] direction = new double[3];
                (direction[u], direction[v]) = (-datum.Normal[v], datum.Normal[u]);
                double size = Math.Sqrt(direction.Sum(c => c * c));
                return size > Tolerance ? [.. direction.Select(c => c / size)] : null;
            }
            double Turn(double[] from, double[] to) => Math.Atan2(from[u] * to[v] - from[v] * to[u], from[u] * to[u] + from[v] * to[v]);
            // Whether two angles are one modulo a half turn, which is all that a line has of a way.
            static bool Alike(double a, double b)
            {
                double apart = Math.Abs(a - b) % Math.PI;
                return Math.Min(apart, Math.PI - apart) <= Tolerance;
            }

            var mine = Angles.Where(angle => angle.References.Any(reference => reference.ElementId == instance.Id)).ToList();
            if (mine is not [{ ParameterId: not -1, Driven: false } labelled] || !IsReadAngle(labelled) || labelled.References is not [var first, var second]) return null;
            var (instanceReference, lineReference) = first.ElementId == instance.Id ? (first, second) : (second, first);
            // The line is one the family draws, or a reference plane that no other angle turns, which the label alone then holds.
            bool onPlane = !_lines.ContainsKey(lineReference.ElementId) && _planes.ContainsKey(lineReference.ElementId);
            if (lineReference is not { GeometryTag: 0, SubTag: -1 } || DirectionOf(instanceReference) is not { } planeDirection
                || (onPlane ? DatumDirection(lineReference.ElementId) : DrawnDirection(lineReference.ElementId)) is not { } lineDirection)
                return null;
            // The angle the file draws, from the line to the plane or from the plane to the line.
            double drawn = Turn(lineDirection, planeDirection);
            if (!(labelled.Value > 0 && labelled.Value < Math.PI) || Alike(drawn, labelled.Value) == Alike(-drawn, labelled.Value)) return null;
            int factor = Alike(drawn, labelled.Value) ? 1 : -1;
            if (onPlane)
                return Angles.Any(angle => angle != labelled && angle.References.Any(reference => reference.ElementId == lineReference.ElementId))
                    ? null : (new(labelled.ParameterId, labelled.Value, u, v, factor), [labelled], [], []);
            // The line is held at one slope to a plane across an axis by a locked angle of its own, which no type changes, and is
            // named by no other angle but those of the images of the instance.
            var line = _lines[lineReference.ElementId];
            var angles = new List<FamilyAngularDimension> { labelled };
            var dimensions = new List<int>();
            var images = new List<int>();
            var lineAngles = Angles.Where(angle => angle.References.Any(reference => reference.ElementId == line.Id)).ToList();
            bool slope = false;
            foreach (var angle in lineAngles.Where(angle => angle != labelled))
            {
                if (angle.ParameterId == -1 && !angle.Driven && IsReadAngle(angle) && angle.SegmentFlags == FamilyRules.LockedSegmentFlag
                    && angle.References is [var a, var b] && (a.ElementId == line.Id ? b : a) is { GeometryTag: 0, SubTag: -1 } plane
                    && (a.ElementId == line.Id ? a : b) is { GeometryTag: 0, SubTag: -1 }
                    && _planes.TryGetValue(plane.ElementId, out var held) && held.Origin.Length == 3 && AxisOf(held.Normal) is int across && across != axis)
                {
                    slope = true;
                    continue;
                }
                // The angle between the line and an image of the instance, with the label the plane has.
                if (!(angle.ParameterId == labelled.ParameterId && !angle.Driven && IsReadAngle(angle) && angle.References is [var c, var d]
                        && (c.ElementId == line.Id ? d : c) is { GeometryTag: 0, SubTag: -1 } image
                        && ImageOf(image.ElementId, out var imageAlignment, out var imageDirection)
                        && Alike(Turn(lineDirection, imageDirection), angle.Value) == (factor == 1)
                        && Alike(Turn(lineDirection, imageDirection), -angle.Value) == (factor != 1)))
                    return null;
                angles.Add(angle);
                images.Add(image.ElementId);
                dimensions.Add(imageAlignment);
            }
            if (!slope) return null;
            // The images square to each other, and one that is found so is looked at as the others are.
            for (int at = 0; at < images.Count; at++)
            {
                int image = images[at];
                var squares = Angles.Where(angle => angle.References.Any(reference => reference.ElementId == image) && !angles.Contains(angle)).ToList();
                foreach (var angle in squares)
                {
                    if (!(angle.ParameterId == -1 && !angle.Driven && IsReadAngle(angle) && angle.SegmentFlags == FamilyRules.LockedSegmentFlag
                            && angle.References is [var a, var b] && (a.ElementId == image ? b : a) is { GeometryTag: 0, SubTag: -1 } other
                            && ImageOf(other.ElementId, out var otherAlignment, out var otherDirection)
                            && ImageOf(image, out _, out var imageDirection) && Alike(angle.Value, Math.PI / 2)
                            && Math.Abs(imageDirection[u] * otherDirection[u] + imageDirection[v] * otherDirection[v]) <= Tolerance))
                        return null;
                    angles.Add(angle);
                    if (!images.Contains(other.ElementId))
                    {
                        images.Add(other.ElementId);
                        dimensions.Add(otherAlignment);
                    }
                }
            }
            // Nothing else holds an image: the only dimensions that name one but these are lengths that show a distance.
            foreach (int image in images)
                if (records.Associations.Any(association => association.ElementId == image || association.ElementId == _lines[image].SketchId)
                    || records.Dimensions.Any(dimension => dimension.References.Any(reference => reference.ElementId == image)
                        && !dimensions.Contains(dimension.Id) && !dimension.OnlyShows)
                    || (records.RadialDimensions ?? []).Any(radial => radial.Arc.ElementId == image)
                    || records.Referrers.Any(referrer => referrer.TargetId == image && referrer.RecordId != image
                        && referrer.RecordId != _lines[image].SketchId && !images.Contains(referrer.RecordId)
                        && !angles.Any(angle => angle.Id == referrer.RecordId) && !dimensions.Contains(referrer.RecordId)
                        && referrer.ClassName != "LinearDimString"))
                    return null;
            dimensions.AddRange(records.Dimensions.Where(dimension => dimension.OnlyShows
                && dimension.References.Any(reference => images.Contains(reference.ElementId))).Select(dimension => dimension.Id));
            return (new(labelled.ParameterId, labelled.Value, u, v, factor), angles, dimensions, images);

            // A line of a sketch that a locked alignment to what the instance has makes a copy of its direction: where the file
            // draws the two, and the alignment that does it.
            bool ImageOf(int id, out int alignment, out double[] direction)
            {
                alignment = 0;
                direction = [];
                var found = records.Dimensions.Where(dimension => dimension.IsAlignment && dimension.References.Any(reference => reference.ElementId == id)).ToList();
                if (found is not [{ References: [var x, var y], SegmentFlags: [FamilyRules.LockedSegmentFlag] } one] || !one.HasKnownFlags
                    || (x.ElementId == id ? x : y) is not { GeometryTag: 0, SubTag: -1 }
                    || DirectionOf(x.ElementId == id ? y : x) is not { } instanceDirection
                    || DrawnDirection(id) is not { } drawnDirection
                    || Math.Abs(instanceDirection[u] * drawnDirection[v] - instanceDirection[v] * drawnDirection[u]) > Tolerance)
                    return false;
                (alignment, direction) = (one.Id, drawnDirection);
                return true;
            }
        }

        /// <summary>An instance that stands on the cap of a revolution whose angle a parameter gives turns with the angle about the
        /// axis of the revolution (<see cref="FamilyStandTurn"/>). The cap must be one the history of the faces names. An instance on
        /// the axis, which that turn leaves where it is, is turned in its basis only. One off the axis is turned about it in its
        /// origin too, as the cap carries it; it is read on the end cap of a turn that the file runs down from its start angle to an
        /// end angle of zero, whose cap is the sketch plane itself, and stands in that plane. Its axis must be along a coordinate
        /// axis because the stand frame turns in the plane of the other two axes. Nothing else of the instance is held to the revolution.</summary>
        private void FindStand(FamilyInstanceRecord instance, IReadOnlyDictionary<int, (int Axis, int Normal)> turns)
        {
            if (instance.Host is not { } host || !_revolutions.TryGetValue(host.ElementId, out var revolution)) return;
            long? start = BoundOf(revolution.Id, BuiltInParameter.REVOLUTION_START_ANGLE);
            long? end = BoundOf(revolution.Id, BuiltInParameter.REVOLUTION_END_ANGLE);
            if (start == null && end == null) return;
            var unsupported = Unsupported($"stand of instance {instance.Id}");
            var (axis, normal) = turns[revolution.Id];
            int across = 3 - axis - normal;
            var axisLine = _lines[revolution.AxisLineId];
            bool onAxis = Math.Abs(instance.Origin[across] - axisLine.Start[across]) <= Tolerance
                && Math.Abs(instance.Origin[normal] - axisLine.Start[normal]) <= Tolerance;
            // Which cap the history numbers 1 and which 2 was seen for a turn that runs up from the start angle only, and for the end
            // cap of one that runs down to an end angle of zero.
            bool runsDown = revolution.EndAngle == 0 && revolution.StartAngle > 0;
            if (host.SubTag != -1 || !(onAxis ? revolution.EndAngle > revolution.StartAngle : runsDown)
                || revolution.CapFaces?.TryGetValue(host.GeometryTag, out int cap) != true
                || (cap == 1 ? start : end) == null || _rings.ContainsKey(revolution.Id)
                || !onAxis && (cap != 2 || _axisLean.ContainsKey(revolution.Id)
                    || !(Math.Abs(instance.Origin[normal] - axisLine.Start[normal]) <= Tolerance))
                || records.CutForms.Values.Any(cutters => cutters.Contains(instance.Id))
                || IsArrayMember(instance.Id))
                throw unsupported;
            // The side of the axis the profile stands on, as the builder of the revolution takes it.
            int side = Curves(revolution).SelectMany(line => new[] { line.Start, line.End })
                .Select(point => Math.Abs(point[across] - axisLine.Start[across]) > Tolerance ? Math.Sign(point[across] - axisLine.Start[across]) : 0)
                .FirstOrDefault(sign => sign != 0);
            if (side == 0) throw unsupported;
            _stands.Add(instance.Id, new(revolution.Id, start, revolution.StartAngle, end, revolution.EndAngle, cap == 2, across, normal,
                side * -Math.Sign(revolution.PlaneNormal[normal])));
            if (!onAxis)
            {
                _offAxis.Add(instance.Id, revolution);
                FindStandImage(instance, axis, across, normal);
            }
        }

        // The instances off the axis of their revolution that one locked alignment holds a plane of to a line that a label turns
        // (FindStandImage): the alignment, the line, and the label.
        private readonly Dictionary<int, (int Alignment, FamilySketchLine Line, FamilyAngularDimension Label, int PlaneTag)> _standImages = [];

        /// <summary>The one dimension that names an instance off the axis of its revolution may be a locked alignment of a plane of
        /// the instance, across the axis <paramref name="across"/> of the turn, to a line of a sketch square to the axis of the
        /// turn. The line lies in that plane in the saved type, starts where two locked alignments to planes put it, and is turned
        /// about its start by one label, an angle to a plane across the same axis that is zero in the saved type. The way a growing
        /// label turns the line is the one the sector the angle is drawn in tells (<see cref="SectorSides"/>); a line that it turns
        /// from the first axis of the turn towards the second is not read, nor one with anything standing on a work plane that
        /// follows it or its sketch. The alignment then holds in the frame the instance has
        /// before it turns, and holds after it too where the line and the cap turn alike (<see cref="FamilyStandTurn.Turned"/>
        /// checks that in each type): the label is no relation of the model.</summary>
        private void FindStandImage(FamilyInstanceRecord instance, int axis, int across, int normal)
        {
            var symbol = _symbols[instance.SymbolId];
            double[] Turned(double[] vector) =>
                [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(column => vector[column] * instance.Basis[column][row]))];
            bool Placed(FamilyReference reference, int along) => reference is { GeometryTag: 0, SubTag: -1 }
                && _planes.TryGetValue(reference.ElementId, out var held) && held.Origin.Length == 3 && AxisOf(held.Normal) == along;
            var named = records.Dimensions.Where(dimension => dimension.References.Any(reference => reference.ElementId == instance.Id)).ToList();
            if (named is not [{ IsAlignment: true, References: [var x, var y], SegmentFlags: [FamilyRules.LockedSegmentFlag] } alignment]
                || !alignment.HasKnownFlags || alignment.SegmentValues is not [var gap] || !(Math.Abs(gap) <= Tolerance)
                || (x.ElementId == instance.Id) == (y.ElementId == instance.Id)
                || Angles.Any(angle => angle.References.Any(reference => reference.ElementId == instance.Id)))
                return;
            var (mine, other) = x.ElementId == instance.Id ? (x, y) : (y, x);
            if (mine.SubTag != -1 || !symbol.Planes.TryGetValue(mine.GeometryTag, out var plane) || symbol.Lines.ContainsKey(mine.GeometryTag)
                || symbol.Faces.ContainsKey(mine.GeometryTag) || AxisOf(Turned(plane.Normal)) != across
                || other is not { GeometryTag: 0, SubTag: -1 } || !_lines.TryGetValue(other.ElementId, out var line)
                || !line.IsStraight || line.Arc != null || line.Ellipse != null || LineSketchNormal(line.SketchId) is not { } sketchNormal
                || AxisOf(sketchNormal) != axis || records.Constraints.Any(constraint => constraint.CurveId == line.Id))
                return;
            // It lies in the plane of the instance as saved, along the other axis of the turn, and is not a point.
            double distance = Enumerable.Range(0, 3).Sum(i => plane.Normal[i] * plane.Origin[i]);
            double[] run = [.. Enumerable.Range(0, 3).Select(i => line.End[i] - line.Start[i])];
            if (!(Math.Abs(run[across]) <= Tolerance && Math.Abs(run[axis]) <= Tolerance && Math.Abs(run[normal]) > Tolerance
                    && Math.Abs(line.Start[across] - instance.Origin[across] - Turned(plane.Normal)[across] * distance) <= Tolerance))
                return;
            // One label turns it, from a plane across the same axis, at zero in the saved type.
            if (Angles.Where(angle => angle.References.Any(reference => reference.ElementId == line.Id)).ToList()
                    is not [{ ParameterId: not -1, Driven: false } label] || !IsReadAngle(label) || label.References is not [var p, var q]
                || (p.ElementId == line.Id ? p : q) is not { GeometryTag: 0, SubTag: -1 }
                || !Placed(p.ElementId == line.Id ? q : p, across) || !(Math.Abs(label.Value) <= Tolerance)
                || label.Sector is not { } sector || AxisOf(sector.Normal) != axis
                || SectorSides(sector, normal, across, axis, _planes[(p.ElementId == line.Id ? q : p).ElementId].Origin[across],
                    line.Start[axis]) is not { } side
                || Math.Sign(run[normal]) != side.Along || side.Along != side.Across)
                return;
            // Its start is held by two locked alignments to planes across the two axes of the turn, and nothing else names it but
            // the alignment of the instance and a locked length of the line itself.
            bool HoldsStart(FamilyDimensionRecord dimension, int along) => dimension.IsAlignment && dimension.HasKnownFlags
                && dimension.SegmentFlags is [FamilyRules.LockedSegmentFlag] && dimension.References is [var a, var b]
                && (a is { GeometryTag: 0, SubTag: 0 } && a.ElementId == line.Id && Placed(b, along)
                    || b is { GeometryTag: 0, SubTag: 0 } && b.ElementId == line.Id && Placed(a, along));
            bool StartOn(int along) => records.Dimensions.Any(dimension => HoldsStart(dimension, along));
            var known = records.Dimensions.Where(dimension => dimension.References.Any(reference => reference.ElementId == line.Id)).ToList();
            if (!StartOn(across) || !StartOn(normal)
                // What stands on a work plane that follows the line would have to turn with it, which is not computed.
                || IsStoodOn(line.Id) || IsStoodOn(line.SketchId)
                // Either curve can record the join. Only the start of the line stays put when the label turns it.
                || records.Joints.Any(joint => joint.LineId == line.Id && joint.End != 0
                    || joint.OtherLineId == line.Id && joint.OtherEnd != 0)
                || known.Any(dimension => dimension != alignment && !(dimension.IsAlignment
                    ? HoldsStart(dimension, across) || HoldsStart(dimension, normal)
                    : dimension.SegmentFlags is [FamilyRules.LockedSegmentFlag] && dimension.References.All(reference => reference.ElementId == line.Id)))
                || (records.RadialDimensions ?? []).Any(radial => radial.Arc.ElementId == line.Id)
                || records.Referrers.Any(referrer => referrer.TargetId == line.Id && referrer.RecordId != line.Id && referrer.RecordId != line.SketchId
                    && referrer.RecordId != label.Id && known.All(dimension => dimension.Id != referrer.RecordId) && referrer.ClassName is not "SketchPlane"))
                return;
            _standImages.Add(instance.Id, (alignment.Id, line, label, mine.GeometryTag));
            _inertRecords.Add(label.Id);
        }

        /// <summary>Two images of a turned instance that start at one point, each aligned to a line of the symbol through the
        /// origin of the instance, cross at that origin: the instance stands where they start. A length of zero that the file
        /// draws from that start to a plane across an axis says the plane is where the start stands along the axis.</summary>
        private void PlaceSpinOrigins()
        {
            foreach (var (id, images) in _spinImages)
            {
                var instance = _instances[id];
                var symbol = _symbols[instance.SymbolId];
                int normal = AxisOf(instance.HostNormal!)!.Value;
                // The lines of the symbol the images are aligned to start at its origin.
                var aligned = images.Where(image => records.Dimensions.Any(dimension => dimension.IsAlignment
                    && dimension.References.Any(r => r.ElementId == image)
                    && dimension.References.Any(r => r.ElementId == id && r.SubTag == -1 && symbol.Lines.TryGetValue(r.GeometryTag, out var line)
                        && line.Origin.All(c => Math.Abs(c) <= Tolerance)))).ToList();
                // Two of them that cross start together; a length from the start of either one is a length from that point. Two lines through
                // the origin that do not cross are one line, and the start may be anywhere along it.
                int u = (normal + 1) % 3, v = (normal + 2) % 3;
                bool Crosses(int first, int second)
                {
                    double[] a = [_lines[first].End[u] - _lines[first].Start[u], _lines[first].End[v] - _lines[first].Start[v]];
                    double[] b = [_lines[second].End[u] - _lines[second].Start[u], _lines[second].End[v] - _lines[second].Start[v]];
                    return Math.Abs(a[0] * b[1] - a[1] * b[0]) > Tolerance * Math.Sqrt((a[0] * a[0] + a[1] * a[1]) * (b[0] * b[0] + b[1] * b[1]));
                }
                var together = aligned.Where(first => aligned.Any(second => second != first && Crosses(first, second)
                    && records.Joints.Any(j => j.End == 0 && j.OtherEnd == 0
                        && (j.LineId == first && j.OtherLineId == second || j.LineId == second && j.OtherLineId == first)))).ToHashSet();
                if (together.Count < 2) continue;
                foreach (var dimension in records.Dimensions.Where(d => d.OnlyShows && !d.IsAlignment && d.References is [_, _]
                    && d.References.Any(r => together.Contains(r.ElementId) && r.SubTag == 0 && r.GeometryTag == 0)))
                {
                    // A length between two of the starts is one point's distance from itself: it says nothing of the plane.
                    if (dimension.References.All(r => together.Contains(r.ElementId))) continue;
                    var plane = dimension.References.First(r => !together.Contains(r.ElementId));
                    if (plane.SubTag != -1 || !_planes.TryGetValue(plane.ElementId, out var held) || AxisOf(held.Normal) is not int axis || axis == normal
                        || !(Math.Abs(dimension.SegmentValues.FirstOrDefault(double.NaN)) <= Tolerance))
                        throw Unsupported($"length {dimension.Id} to the start of an image of instance {id}");
                    int node = Resolve(plane, axis, dimension.Id);
                    // A length that only shows a distance holds only what the others leave free.
                    _equations.Add(new([(OriginNode(instance, axis), 1), (node, -1)], null, 1, instance.Origin[axis] - _nodes[node].Stored,
                        dimension.Id, true));
                }
            }
        }

        /// <summary>The coordinate along <paramref name="axis"/> of the point an instance stands at. An instance on a work plane
        /// stands as far from what the plane follows as it stood, unless an alignment moves it off; one on a plane that follows
        /// nothing keeps its place unless it is moved off the same way, which a pinned one is not. One that turns with a revolution keeps it too
        /// (<see cref="FindStand"/>).</summary>
        private int OriginNode(FamilyInstanceRecord instance, int axis)
        {
            int node = Keyed(("origin", instance.Id, axis), instance.Origin[axis], instance.Id);
            if (_outletCuffs.TryGetValue(instance.Id, out var cuff))
            {
                // It goes with the start of its leg, which Revit was shown to move in the plane of the leg. What it does where that plane
                // itself moves was not shown: such a type is refused (the stays of the model).
                if (axis == cuff.Normal && cuff.Sweep.PathHost is { } plane && Stays(plane.ElementId)) _nodes[Root(node)].Anchored = true;
                else _equations.Add(new([(node, 1), (axis == cuff.Normal ? SweepPlane(cuff.Sweep) : Slot(cuff.Leg, cuff.End, axis), -1)],
                    null, 1, 0, instance.Id, false));
                return Root(node);
            }
            if (axis == 2 && !_stands.ContainsKey(instance.Id) && records.OffsetFromLevel(instance, out long offset, out double level))
            {
                if (_stood.Add(instance.Id))
                    _equations.Add(new([(node, 1), (Add(level, anchored: true), -1)], offset, 1, 0, instance.Id, false, IsOffset: true));
                return Root(node);
            }
            if (_stands.ContainsKey(instance.Id))
            {
                // One off the axis stands as far from the sketch plane as the file has it, and the plane goes where it goes.
                if (_offAxis.TryGetValue(instance.Id, out var turned) && axis == _stands[instance.Id].Normal)
                {
                    int plane = RevolutionPlane(turned, axis);
                    _equations.Add(new([(node, 1), (plane, -1)], null, 1, instance.Origin[axis] - _nodes[plane].Stored, instance.Id, true, WorkPlane: true));
                }
                else _nodes[Root(node)].Anchored = true;
                return Root(node);
            }
            // An instance on a face of one that turns with a revolution, off its axis, stands where it was across the face: the
            // face is checked to stay as it was across (FamilyHeldPlaces), whatever the turn does to its place along its normal.
            if (instance.HostId > 0 && AxisOf(instance.HostNormal!) != axis && instance.Host is { } onFace && _offAxis.ContainsKey(onFace.ElementId))
                _nodes[Root(node)].Anchored = true;
            if (instance.HostId > 0 && AxisOf(instance.HostNormal!) == axis && _stood.Add(instance.Id))
            {
                if (instance.Host is { } followedReference)
                {
                    if (StandsOnMovingSketchPlane(followedReference, axis)) throw Unsupported($"work plane of instance {instance.Id}");
                    int followed = Resolve(followedReference, axis, instance.Id);
                    if (double.IsNaN(_nodes[followed].Stored)) _nodes[followed].Stored = instance.Origin[axis];
                    // An alignment moves an instance off the offset it has from its work plane: the offset yields to it.
                    _equations.Add(new([(node, 1), (followed, -1)], null, 1, instance.Origin[axis] - _nodes[followed].Stored,
                        instance.Id, true, WorkPlane: true));
                }
                // A pinned one is not moved by anything.
                else if (instance.Pinned) _nodes[Root(node)].Anchored = true;
                else _equations.Add(new([(node, 1)], null, 1, instance.Origin[axis], instance.Id, true, WorkPlane: true));
            }
            return Root(node);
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
                    // The sides of a blend lean from one profile to the other.
                    [3, var key] when axis != ext && extrusion.Blend == null && Across(key) => Slot(Line(key), -1, axis),
                    _ => throw unknown,
                };
            }
            if (!extrusion.EdgeHistory.TryGetValue(reference.GeometryTag, out var edge)) throw unknown;
            // The edge of a side of a blend on one of its caps is the edge of the profile curve the side runs to there, which lies
            // across the axis where that curve does. A blend numbers its caps by profile, whichever offset is the larger: 0 for the
            // top profile (at the end), 1 for the bottom one. Other edges are not read.
            if (extrusion.Blend != null)
            {
                if (edge is not [13, var side, var capNumber and (0 or 1)] || axis == ext
                    || extrusion.Blend.Steps != null || extrusion.Loops[0].ToList().IndexOf(side) is not (>= 0 and var at))
                    throw unknown;
                var curve = extrusion.ProfileCurves[extrusion.Loops[capNumber == 0 ? 1 : 0][at]];
                if (!_lines.TryGetValue(curve.LineId, out var edgeLine)) throw unknown;
                if (Direction(edgeLine) is not int edgeAlong)
                {
                    // The edge of a half of a circle ends where the circle is split.
                    return reference.SubTag is 0 or 1 && EndAtRefPoint(extrusion, edgeLine, null, reference, source) is int split
                        ? SplitPoint(edgeLine, split, axis) ?? throw unknown : throw unknown;
                }
                if (edgeAlong != axis) return reference.SubTag == -1 ? Slot(edgeLine, -1, axis) : throw unknown;
                // An end of an edge along the axis is the end of the profile line that the point kept for the reference is at.
                return reference.SubTag is 0 or 1 && EndAtRefPoint(extrusion, edgeLine, null, reference, source) is int named
                    ? Slot(edgeLine, named, axis) : throw unknown;
            }
            switch (edge)
            {
                // The edge of a profile curve on a cap. The history numbers the caps by their offsets, 0 for the larger (see
                // FamilyCapEdge): the end cap, where the end is the larger. Which cap a number names where the start is not below
                // the end was not read from the file for a dimension, so a reference that depends on the number is not read there,
                // but for the end of a curve, which the point the file keeps for the reference tells (see EndAtRefPoint); the edge
                // of a curve across the axis is where the curve is on either cap.
                case [1, var key, var cap and (0 or 1)]:
                    bool numbered = extrusion.Start < extrusion.End;
                    if (axis == ext) return numbered ? Cap(extrusion, cap == 0) : throw unknown;
                    var line = Line(key);
                    if (Across(key)) return Slot(line, -1, axis);
                    if (reference.SubTag is not (0 or 1)) throw unknown;
                    if (!numbered) return Slot(line, EndAtRefPoint(extrusion, line, cap, reference, source) ?? throw unknown, axis);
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

        // The end of a half of a circle where the circle is split along the axis: a radius from the centre along it.
        private int? SplitPoint(FamilySketchLine half, int end, int axis)
        {
            if (half is not { Arc: { } arc, CircleId: int circle }) return null;
            double angle = end == 0 ? arc.StartAngle : arc.EndAngle;
            double side = Math.Cos(angle) * arc.XAxis[axis] + Math.Sin(angle) * arc.YAxis[axis];
            if (!(Math.Abs(Math.Abs(side) - 1) <= Tolerance)) return null;
            bool added = !_keys.ContainsKey(("split", half.Id, end, axis));
            // As the centre and the radius, the split is the circle's: the id of a half is of no element.
            int node = Keyed(("split", half.Id, end, axis), (end == 0 ? half.Start : half.End)[axis], circle);
            if (added) _equations.Add(new([(node, 1), (Centre(half, axis), -1), (Radius(half), -Math.Sign(side))], null, 1, 0, half.Id, false));
            return node;
        }

        /// <summary>The end (0 or 1) of the straight line of a profile curve that a reference to the edge of that curve on cap number
        /// <paramref name="cap"/> names where the start of the extrusion is not below its end, from the point the file keeps for the
        /// reference (<see cref="FamilyDimensionRecord.RefPoints"/>): the end of the line projected to that cap. Null when the
        /// dimension keeps no such point, names the reference twice, or the point is at neither end of the line there or at both.
        /// Without a cap number the point is matched across the extrusion only: a dimension of a plan keeps it in its own plane.</summary>
        private int? EndAtRefPoint(FamilyExtrusionRecord extrusion, FamilySketchLine line, int? cap, FamilyReference reference, int source)
        {
            if (records.Dimensions.FirstOrDefault(dimension => dimension.Id == source) is not { RefPoints: { } points } measuring
                || measuring.References.Count(other => other == reference) != 1)
                return null;
            int index = measuring.References.ToList().IndexOf(reference);
            if (index >= points.Count || points[index].Length != 3 || !points[index].All(double.IsFinite)) return null;
            // Cap 0 is the one with the larger offset.
            int axis = AxisOf(extrusion.PlaneNormal)!.Value;
            double at = extrusion.PlaneOrigin[axis]
                + Math.Sign(extrusion.PlaneNormal[axis]) * (cap == 0 ? Math.Max(extrusion.Start, extrusion.End) : Math.Min(extrusion.Start, extrusion.End));
            bool Lies(double[] end) => Enumerable.Range(0, 3).All(c => c == axis && cap == null || Math.Abs(points[index][c] - (c == axis ? at : end[c])) <= Tolerance);
            return (Lies(line.Start), Lies(line.End)) switch
            {
                (true, false) => 0,
                (false, true) => 1,
                _ => null,
            };
        }

        // A circle that an end of a profile curve turns about the axis. The point the file keeps for the reference is that end:
        // along an axis of the plane of the sketch the circle is measured there, on the side of the profile.
        private int OnRevolution(FamilyRevolutionRecord revolution, FamilyReference reference, int axis, int source)
        {
            var unknown = Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {revolution.Id}");
            // The face a straight curve square to the axis of the turn sweeps is a plane across that axis, at the place of the curve
            // along it.
            if (reference.SubTag == -1 && revolution.SideFaces?.TryGetValue(reference.GeometryTag, out int curve) == true
                && _lines.TryGetValue(curve, out var swept) && swept is { IsStraight: true, Arc: null, Ellipse: null }
                && Direction(_lines[revolution.AxisLineId]) == axis && Direction(swept) is int run && run != axis)
                return Slot(swept, -1, axis);
            // A locked alignment of a line across the axis of the turn to a circle edge (SubTag -1) puts the line where the circle is
            // along the axis: at the end of the curve that is where the line stands in the saved state, when it is at one end only.
            if (reference.SubTag == -1 && revolution.CircleEdges?.TryGetValue(reference.GeometryTag, out int curveId) == true
                && _lines.TryGetValue(curveId, out var curveLine) && _lines.TryGetValue(revolution.AxisLineId, out var turned)
                && Direction(turned) == axis && Math.Abs(Math.Abs(revolution.EndAngle - revolution.StartAngle) - 2 * Math.PI) <= Tolerance
                && records.Dimensions.FirstOrDefault(dimension => dimension.Id == source) is { IsAlignment: true, References.Count: 2 } alignment)
            {
                var others = alignment.References.Where(other => !(other.ElementId == revolution.Id && other.GeometryTag == reference.GeometryTag
                    || _combinations.TryGetValue(other.ElementId, out var joined) && joined.Edges?.TryGetValue(other.GeometryTag, out var made) == true
                        && made == new FamilyFaceOrigin(revolution.Id, reference.GeometryTag))).ToList();
                if (others is [{ GeometryTag: 0, SubTag: -1 } named] && _lines.TryGetValue(named.ElementId, out var across)
                    && across.IsStraight && Math.Abs(across.Start[axis] - across.End[axis]) <= Tolerance)
                {
                    bool On(double[] end) => Math.Abs(end[axis] - across.Start[axis]) <= Tolerance;
                    return (On(curveLine.Start), On(curveLine.End)) switch
                    {
                        (true, false) => Slot(curveLine, 0, axis),
                        (false, true) => Slot(curveLine, 1, axis),
                        _ => throw unknown,
                    };
                }
                throw unknown;
            }
            // Only a whole turn was seen dimensioned this way.
            if (reference.SubTag != 0 || axis == AxisOf(revolution.PlaneNormal)
                || Math.Abs(Math.Abs(revolution.EndAngle - revolution.StartAngle) - 2 * Math.PI) > Tolerance
                || revolution.CircleEdges?.TryGetValue(reference.GeometryTag, out int id) != true || !_lines.TryGetValue(id, out var line)
                || records.Dimensions.FirstOrDefault(dimension => dimension.Id == source) is not { RefPoints: { } points } measuring)
                throw unknown;
            int index = measuring.References.ToList().IndexOf(reference);
            if (index < 0 || index >= points.Count) throw unknown;
            bool At(double[] end) => Enumerable.Range(0, 3).All(c => Math.Abs(points[index][c] - end[c]) <= Tolerance);
            return (At(line.Start), At(line.End)) switch
            {
                (true, false) => Slot(line, 0, axis),
                (false, true) => Slot(line, 1, axis),
                _ => throw unknown,
            };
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
            if (Direction(line) is int along && along != axis)
            {
                // A line that may turn has a place across itself for each end, so that nothing asks for one place for the line.
                if (turning != null && turning.TryGetValue(line.Id, out int across) && across == axis)
                    return end is 0 or 1 ? Keyed(("slot", line.Id, end, axis), end == 1 ? line.End[axis] : line.Start[axis], line.Member ?? line.CircleId ?? line.Id)
                        : throw Unsupported($"line {line.Id} that turns");
                end = -1;
            }
            int node = Keyed(("slot", line.Id, end, axis), end == 1 ? line.End[axis] : line.Start[axis],
                line.Member ?? line.CircleId ?? line.Id);
            // A line apart stays where the file has it.
            if (_apartLines.Contains(line.Id)) _nodes[node].Anchored = true;
            return node;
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

        private static double[] Normal(FamilyArc arc) =>
        [
            arc.XAxis[1] * arc.YAxis[2] - arc.XAxis[2] * arc.YAxis[1], arc.XAxis[2] * arc.YAxis[0] - arc.XAxis[0] * arc.YAxis[2],
            arc.XAxis[0] * arc.YAxis[1] - arc.XAxis[1] * arc.YAxis[0],
        ];

        /// <summary>The arc of a curve whose plane is square to <paramref name="axis"/>, when it makes one to three quarter
        /// turns and both its ends lie on the axes through its centre, which is what lets the ends be linear in the centre and
        /// the radius.</summary>
        private static ArcShape Shape(FamilySketchLine line, int axis) => QuarterShape(line, axis) ?? throw Unsupported($"curve {line.Id}");

        private static ArcShape? QuarterShape(FamilySketchLine line, int axis)
        {
            var arc = line.Arc!;
            var normal = Normal(arc);
            double sweep = arc.EndAngle - arc.StartAngle;
            double quarters = Math.Abs(sweep) / (Math.PI / 2);
            int whole = (int)Math.Round(quarters);
            if (AxisOf(normal) != axis || !(Math.Abs(quarters - whole) <= Tolerance) || whole is < 1 or > 3
                || !(arc.Radius > Tolerance))
                return null;
            return Towards(line, axis, arc.StartAngle) is { } start && Towards(line, axis, arc.EndAngle) is { } end
                ? new(Math.Sign(normal[axis]) * Math.Sign(sweep), whole, start, end) : null;
        }

        /// <summary>The direction from the centre of an arc square to <paramref name="axis"/> to its point at <paramref name="angle"/>,
        /// as its components along the two axes that follow: one is 1 or -1 and the other 0, the point lying on an axis through the
        /// centre. Null for any other.</summary>
        private static (int U, int V)? Towards(FamilySketchLine line, int axis, double angle) =>
            Towards(line.Arc!.XAxis, line.Arc.YAxis, axis, angle);

        private static (int U, int V)? Towards(double[] xAxis, double[] yAxis, int axis, double angle)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            double along(int component) => Math.Cos(angle) * xAxis[component] + Math.Sin(angle) * yAxis[component];
            // Compared as doubles: a frame of any size is refused, and no int is made of one that does not fit.
            double du = Math.Round(along(u)), dv = Math.Round(along(v));
            return Math.Abs(du) + Math.Abs(dv) == 1 && Math.Abs(along(u) - du) <= Tolerance
                && Math.Abs(along(v) - dv) <= Tolerance ? ((int)du, (int)dv) : null;
        }

        /// <summary>The ellipse of a curve whose plane is square to <paramref name="axis"/>, when its own axes run along the two
        /// axes that follow and it makes one to three quarter turns of its angle from an end on one of them: its ends then lie on
        /// the axes through its centre, and are linear in the centre and the semi-axes as those of an arc are in its radius. Null
        /// for any other.</summary>
        private static ArcShape? EllipseShape(FamilySketchLine line, int axis)
        {
            var ellipse = line.Ellipse!;
            var normal = Normal(new FamilyArc(ellipse.Center, ellipse.XAxis, ellipse.YAxis, 0, 0, 0));
            double sweep = ellipse.EndAngle - ellipse.StartAngle;
            double quarters = Math.Abs(sweep) / (Math.PI / 2);
            int whole = (int)Math.Round(quarters);
            if (AxisOf(normal) != axis || !(Math.Abs(quarters - whole) <= Tolerance) || whole is < 1 or > 3
                || !(ellipse.XRadius > Tolerance && ellipse.YRadius > Tolerance))
                return null;
            // Its own axes are along those of the plane, so the angles of whole quarters are on them.
            return Towards(ellipse.XAxis, ellipse.YAxis, axis, ellipse.StartAngle) is { } start
                && Towards(ellipse.XAxis, ellipse.YAxis, axis, ellipse.EndAngle) is { } end
                && Towards(ellipse.XAxis, ellipse.YAxis, axis, 0) is { } && Towards(ellipse.XAxis, ellipse.YAxis, axis, Math.PI / 2) is { }
                ? new(Math.Sign(normal[axis]) * Math.Sign(sweep), whole, start, end) : null;
        }

        /// <summary>The node of the semi-axis of an ellipse along the axis <paramref name="component"/> of its plane, which one of
        /// its own axes runs along (see <see cref="EllipseShape"/>).</summary>
        private int SemiAxis(FamilySketchLine line, int component)
        {
            var ellipse = line.Ellipse!;
            bool first = Math.Abs(ellipse.XAxis[component]) > 0.5;
            int node = Keyed(("semiaxis", line.CircleId ?? line.Id, first), first ? ellipse.XRadius : ellipse.YRadius, line.CircleId ?? line.Id);
            _nodes[node].Length = true;
            return node;
        }

        // Each end of an ellipse is the centre plus the semi-axis along the direction the end has from it. An ellipse the sketch does
        // not wholly hold stays as the file draws it, and a type that would move it is refused, as an arc whose end is not held.
        private void RelateEllipse(FamilySketchLine line, int axis)
        {
            var shape = EllipseShape(line, axis)!;
            var own = new List<int>();
            foreach (var (end, direction) in new[] { (0, shape.StartDirection), (1, shape.EndDirection) })
                foreach (var (component, along) in new[] { ((axis + 1) % 3, direction.U), ((axis + 2) % 3, direction.V) })
                {
                    List<(int Node, double Coefficient)> terms = [(Slot(line, end, component), 1), (Centre(line, component), -1)];
                    if (along != 0) terms.Add((SemiAxis(line, component), -along));
                    own.Add(_equations.Count);
                    _equations.Add(new(terms, null, 1, 0, line.Id, false));
                }
            if (!HoldsEllipse(line))
                _unheldEllipses.Add((own,
                    [Centre(line, (axis + 1) % 3), Centre(line, (axis + 2) % 3), SemiAxis(line, (axis + 1) % 3), SemiAxis(line, (axis + 2) % 3)],
                    [.. new[] { 0, 1 }.SelectMany(end => new[] { Slot(line, end, (axis + 1) % 3), Slot(line, end, (axis + 2) % 3) })],
                    // Only a quarter was seen to take its semi-axes from labels while its centre stays.
                    line.CircleId == null && Math.Abs(Math.Abs(line.Ellipse!.EndAngle - line.Ellipse.StartAngle) - Math.PI / 2) <= Tolerance));
        }

        // An ellipse the sketch does not wholly hold stays as the file draws it, and a type that would move it is refused, unless
        // the strong relations other than those that put its ends on its axes place its centre, its semi-axes and both its ends: its
        // solver then has nothing to turn or slide, and the relations of the ends only have to hold. A semi-axis or a centre that
        // those relations place goes where they put it: where they give both semi-axes of an ellipse that is not a closed one,
        // the labels size it, as Revit was seen to do of a quarter; otherwise both stay as drawn.
        private void KeepUnheldEllipses()
        {
            if (_unheldEllipses.Count == 0) return;
            var variables = Enumerable.Range(0, _nodes.Count)
                .Select(node => new FamilyVariable(_nodes[node].Stored, _nodes[Root(node)].Anchored)).ToList();
            var ends = _unheldEllipses.SelectMany(ellipse => ellipse.Own).ToHashSet();
            var others = new FamilyModel(variables,
                [.. _equations.Where((e, index) => !e.IsWeak && !e.IsAssumed && !ends.Contains(index)).Select(e => new FamilyEquation(
                    [.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                    e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))],
                []);
            foreach (var (_, shape, tips, open) in _unheldEllipses)
                if (shape.Concat(tips).Any(node => Undetermined(others, [Root(node)])))
                    foreach (var (node, at) in shape.Select((node, at) => (node, at)))
                        if (at >= 2 && !(open && !Undetermined(others, [Root(shape[2])]) && !Undetermined(others, [Root(shape[3])]))
                            || shape.Length < 4 || Undetermined(others, [Root(node)])) _nodes[Root(node)].Anchored = true;
        }

        // The straight profile of a drawn extrusion that nothing names stays where the file draws it, when a dimension of the
        // family places the extrusion itself (a cap of it is aligned or measured): no equation holds any of its corners, no
        // dimension or other element refers to its lines, no label reaches its sketch, and its only constraints join its curves or
        // keep a line level (an arc's centre and radius, or a label on a line, are left free or refused by the rest of the builder).
        // Everything it holds then holds for the corners where they are, and no type has a relation to move one by. A form that
        // nothing places at all is left to the old refusal.
        private void KeepBareProfiles(Dictionary<int, int[][][]> vertices)
        {
            var named = _equations.SelectMany(equation => equation.Terms.Select(term => Root(term.Node))).ToHashSet();
            foreach (var extrusion in _extrusions.Values.Where(form => form.Blend == null && IsDrawn(form.Id)))
            {
                var ids = _lines.Values.Where(line => line.SketchId == extrusion.SketchId).Select(line => line.Id).ToHashSet();
                var corners = vertices[extrusion.Id].SelectMany(loop => loop.SelectMany(corner => corner)).Where(node => node >= 0)
                    .Select(Root).Distinct().ToList();
                if (corners.Count == 0 || corners.Any(named.Contains)
                    || !records.Dimensions.Any(d => d.References.Any(r => r.ElementId == extrusion.Id))
                    || records.Constraints.Any(c => c.SketchId == extrusion.SketchId && c.ClassName is not ("VarSketchPPConstrObj" or "VarSketchHorVerConstrObj"))
                    || records.Referrers.Any(r => ids.Contains(r.TargetId) && r.RecordId != extrusion.SketchId && !ids.Contains(r.RecordId))
                    || records.Associations.Any(a => a.ElementId == extrusion.SketchId))
                    continue;
                foreach (int node in corners) _nodes[node].Anchored = true;
            }
        }

        // The end of a leaning axis that no relation but its slope places stays where the file draws it, as a free end does: a type
        // that moves the other end then breaks the slope and is refused, where the slope alone would carry it along (Revit turns the line).
        private void KeepFreeAxisEnds()
        {
            if (_axisNodes.Count == 0) return;
            var variables = Enumerable.Range(0, _nodes.Count)
                .Select(node => new FamilyVariable(_nodes[node].Stored, _nodes[Root(node)].Anchored)).ToList();
            var others = new FamilyModel(variables,
                [.. _equations.Where(e => !e.IsAssumed && !(e.IsSlope && _axisLean.ContainsKey(e.Source))).Select(e => new FamilyEquation(
                    [.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                    e.Parameter, e.Sign, e.Constant, e.Source, e.IsWeak, e.IsOffset, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))],
                []);
            foreach (int node in _axisNodes.SelectMany(nodes => nodes))
                if (Undetermined(others, [Root(node)])) _nodes[Root(node)].Anchored = true;
        }

        // An arc of a revolution that the sketch holds at no angle stays as the file draws it. The one exception is an arc that no
        // radial dimension sizes, and whose centre is aligned to no plane where no end is held at an angle, whose centre and radius
        // the relations of its ends place (the ends joined to curves that the other relations hold, as a quarter that rounds a corner
        // of a profile): they are what places it in a type, and a type whose ends do not fit it is refused as inconsistent. Revit was
        // seen to move such an arc with its ends in every type of one family (one end held, a coordinate of the centre on a plane); an
        // arc that is sized or aligned with no end held, or whose ends nothing places, stays as drawn, as the types that Revit gave
        // other families were.
        private void KeepArcs(HashSet<int> carriedByRings)
        {
            if (_keptArcs.Count == 0) return;
            var variables = Enumerable.Range(0, _nodes.Count)
                .Select(node => new FamilyVariable(_nodes[node].Stored, _nodes[Root(node)].Anchored)).ToList();
            var others = new FamilyModel(variables,
                [.. _equations.Where(e => (!e.IsWeak || IsCoincidence(e)) && !e.IsAssumed && !e.IsLevel).Select(e => new FamilyEquation(
                    [.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                    e.Parameter, e.Sign, e.Constant, e.Source, false, e.IsOffset, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))],
                []);
            foreach (var (shape, asDrawn) in _keptArcs)
            {
                var nodes = shape.Where(node => !carriedByRings.Contains(Root(node))).ToList();
                if (asDrawn || nodes.Any(node => Undetermined(others, [Root(node)])))
                    foreach (int node in nodes) _nodes[Root(node)].Anchored = true;
            }
        }

        // An unlocked dimension that shows no distance between two places (the saved state has them as one) is the only weak relation
        // that is known to place an arc with its ends (seen in every type of one family); one that shows a distance only measures it.
        private static bool IsCoincidence(Equation equation) =>
            equation is { Parameter: null, IsSlope: false, IsGuide: false } && equation.Terms.Count == 2 && equation.Terms.Sum(term => term.Coefficient) == 0
            && Math.Abs(equation.Constant) <= Tolerance;

        // An arc held at one end whose centre and radius the other relations place (those of the held end among them, not those of the
        // free end) is placed by them; else it stays as the file draws it, and a type that would move it is refused. Where they place
        // it and the free end does not fit, the solver refuses the type as inconsistent.
        private void KeepUnheldArcs()
        {
            if (_unheldArcs.Count == 0) return;
            var variables = Enumerable.Range(0, _nodes.Count)
                .Select(node => new FamilyVariable(_nodes[node].Stored, _nodes[Root(node)].Anchored)).ToList();
            var ends = _unheldArcs.SelectMany(arc => arc.Own).ToHashSet();
            var others = new FamilyModel(variables,
                [.. _equations.Where((e, index) => !e.IsWeak && !e.IsAssumed && !ends.Contains(index)).Select(e => new FamilyEquation(
                    [.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                    e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))],
                []);
            var carriedByRings = _ringCarried.Select(Root).ToHashSet();
            foreach (var (_, shape) in _unheldArcs)
                if (shape.Any(node => Undetermined(others, [Root(node)])))
                    foreach (int node in shape.Where(node => !carriedByRings.Contains(Root(node)))) _nodes[Root(node)].Anchored = true;
        }

        /// <summary>What the relations leave free of an ellipse — a semi-axis that its ends tie to nothing else (the ends of half
        /// of one lie on its other axis), or to places that nothing else ties together — the solver of Revit keeps in a way that is
        /// not known. When the shapes are not determined and holding every ellipse of the profiles where the file draws it
        /// determines them, the ellipses stay so, as ones whose sketch does not wholly hold them: a type that would move one is
        /// refused. That does not depend on the values.</summary>
        private static FamilyModel KeepLooseEllipses(FamilyModel model)
        {
            var ellipses = model.Revolutions.SelectMany(revolution => revolution.Arcs ?? [])
                .Concat(model.Extrusions.SelectMany(extrusion => extrusion.Arcs ?? []))
                .Concat(model.Sweeps.SelectMany(sweep => sweep.Arcs ?? [])).SelectMany(loop => loop)
                .OfType<FamilyArcSegment>().Where(arc => arc.RadiusV != null)
                .SelectMany(arc => new[] { arc.CenterU, arc.CenterV, arc.Radius, arc.RadiusV!.Value }).ToHashSet();
            if (ellipses.Count == 0) return model;
            var any = model.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.TrigParameterId }).OfType<long>().Distinct().ToDictionary(id => id, _ => 0.0);
            if (FamilySolver.Solve(model, any, structureOnly: true).Refusal?.Code != "underdetermined") return model;
            var kept = model with
            {
                Variables = [.. model.Variables.Select((variable, index) => ellipses.Contains(index) ? variable with { Anchored = true } : variable)],
            };
            return FamilySolver.Solve(kept, any, structureOnly: true).Refusal?.Code == "underdetermined" ? model : kept;
        }

        /// <summary>The coordinate along <paramref name="axis"/> of what a reference names of an ellipse of a profile, as the file
        /// stores its reference geometry: 1 the line through its centre square to its plane, 4 and 5 the halves of its first and its
        /// second axis, each from its end to the centre, 6 and 7 the ends of those (the centre plus a semi-axis along its axis), 8
        /// and 9 those on the other side. Along an axis across the half or the end it names, that is where the centre is. A focus
        /// (2, 3) is no place the model keeps, nor is a half of an axis along it, nor anything along the normal of the plane.</summary>
        private int OnEllipse(FamilySketchLine line, FamilyReference reference, int axis, int source)
        {
            var ellipse = line.Ellipse!;
            if (reference.GeometryTag is 2 or 3 || AxisOf(Normal(new FamilyArc(ellipse.Center, ellipse.XAxis, ellipse.YAxis, 0, 0, 0))) == axis)
                throw Unsupported($"curve {line.Id} measured by {source}");
            if (reference.SubTag != -1 || reference.GeometryTag is not (1 or 4 or 5 or 6 or 7 or 8 or 9))
                throw Unrecognized($"reference of {source} to tag {reference.GeometryTag} of element {line.Id}");
            if (reference.GeometryTag == 1) return Centre(line, axis);
            bool first = reference.GeometryTag is 4 or 6 or 8;
            var own = first ? ellipse.XAxis : ellipse.YAxis;
            if (!(Math.Abs(own[axis]) > 0.5)) return Centre(line, axis);
            if (reference.GeometryTag is 4 or 5) throw Unsupported($"curve {line.Id} measured by {source}");
            int sign = (reference.GeometryTag is 6 or 7 ? 1 : -1) * Math.Sign(own[axis]);
            var key = ("ellipse end", line.Id, reference.GeometryTag, axis);
            bool known = _keys.ContainsKey(key);
            int point = Keyed(key, ellipse.Center[axis] + sign * (first ? ellipse.XRadius : ellipse.YRadius), line.Id);
            if (!known) _equations.Add(new([(point, 1), (Centre(line, axis), -1), (SemiAxis(line, axis), -sign)], null, 1, 0, line.Id, false));
            return point;
        }

        // The quarter turns an arc makes, a part of one counted as one.
        private int Quarters(FamilySketchLine line, int axis) => _anyTurn.Contains(line.Id)
            ? (int)Math.Ceiling(Math.Abs(line.Arc!.EndAngle - line.Arc.StartAngle) / (Math.PI / 2) - Tolerance)
            : Shape(line, axis).Quarters;

        /// <summary>Whether the arc of a curve, square to <paramref name="axis"/> in a frame of unit axes at right angles, turns more
        /// than nothing and less than a whole turn about a radius above zero: an arc of any turn, which the model takes whatever
        /// the quarters (see <see cref="FamilyArcEnd"/>).</summary>
        private static bool TurnsAnyWay(FamilySketchLine line, int axis)
        {
            var arc = line.Arc!;
            double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            double sweep = Math.Abs(arc.EndAngle - arc.StartAngle);
            return line.CircleId == null && AxisOf(Normal(arc)) == axis && arc.Radius > Tolerance
                && Math.Abs(Dot(arc.XAxis, arc.XAxis) - 1) <= Tolerance && Math.Abs(Dot(arc.YAxis, arc.YAxis) - 1) <= Tolerance
                && Math.Abs(Dot(arc.XAxis, arc.YAxis)) <= Tolerance && sweep > Tolerance && sweep < 2 * Math.PI - Tolerance;
        }

        /// <summary>The way an arc of any turn turns in the two axes that follow <paramref name="axis"/>, and the directions from its
        /// centre to its start and to its end there, in radians from the first axis towards the second.</summary>
        private static (int Way, double Start, double End) AnyTurn(FamilySketchLine line, int axis)
        {
            var arc = line.Arc!;
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            double AngleAt(double angle) => Math.Atan2(Math.Cos(angle) * arc.XAxis[v] + Math.Sin(angle) * arc.YAxis[v],
                Math.Cos(angle) * arc.XAxis[u] + Math.Sin(angle) * arc.YAxis[u]);
            return (Math.Sign(Normal(arc)[axis]) * Math.Sign(arc.EndAngle - arc.StartAngle), AngleAt(arc.StartAngle),
                AngleAt(arc.EndAngle));
        }

        /// <summary>An arc of a profile that turns about its centre by the angle between its ends: no end is held at an angle, and
        /// the one angle that measures it (a label, or a lock at the saved angle) is the one between its ends; an equality puts
        /// its ends at one distance from a plane that its centre is locked to, so that the circle of the radius about the centre
        /// has them at half that angle either side of the way its middle points. That way is a multiple of a quarter turn whichever
        /// the angle (the equality leaves two such ways, and the one the file draws is kept, as Revit keeps the side an arc is
        /// drawn on). A type that gives the angle half a turn or more is refused by the solver unless the saved angle is past half a
        /// turn too: nothing shows the side of the circle Revit keeps the arc on otherwise.</summary>
        private SpanArc? SpanOf(FamilySketchLine line, int axis)
        {
            if (HeldEnds(line).Any(held => held)) return null;
            var own = Angles.Where(angle => angle.References.Any(reference => reference.ElementId == line.Id)).ToList();
            if (own is not [var angle] || !IsSpan(angle, line)
                || !(angle.ParameterId != -1 || angle.SegmentFlags == FamilyRules.LockedSegmentFlag))
                return null;
            // The only equality that names it: the two ends of the arc with a plane between them.
            var equalities = records.Dimensions.Where(d => d.IsEquality && d.References.Any(reference => reference.ElementId == line.Id)).ToList();
            if (equalities is not [{ IsLockedEquality: false, HasKnownFlags: true, References: [var first, var plane, var last] } equality]
                || equality.SegmentFlags.Count != 2 || first != new FamilyReference(line.Id, 0, 0) && first != new FamilyReference(line.Id, 0, 1)
                || last != new FamilyReference(line.Id, 0, 1 - first.SubTag) || plane is not { GeometryTag: 0, SubTag: -1 }
                || !_planes.TryGetValue(plane.ElementId, out var across) || AxisOf(across.Normal) is not int mirror
                || mirror == axis || AxisOf(equality.Axis) != mirror)
                return null;
            // The centre is on the plane, so that mirrored ends are at angles that add up to twice the direction across it.
            int? measured = null;
            if (!LockedTo(line, mirror, 1, -1).Any(reference => reference.ElementId == plane.ElementId)
                && (measured = CentreMeasuredOnPlane(line, plane.ElementId, mirror)) == null) return null;
            var (way, start, _) = AnyTurn(line, axis);
            // The equality keeps the two ends at one distance from the plane, each on the side the file draws it, so the middle
            // points along the plane or square to it: a multiple of a quarter turn. The only other arcs with their ends at one
            // distance have them across the circle from each other, which has no one middle; those with a middle at a quarter
            // turn have the ends on the axes (whole quarters, no arc of any turn), and the rest have a middle that is none.
            double middle = start + way * Math.Abs(line.Arc!.EndAngle - line.Arc.StartAngle) / 2;
            double quarter = Math.Round(middle / (Math.PI / 2)) * (Math.PI / 2);
            if (Math.Abs(middle - quarter) > Tolerance) return null;
            // Held only for an arc that is read as a turn: for any other the dimension only shows a distance.
            if (measured is int dimensionId) _centreOnPlane.Add(dimensionId);
            return new(angle, quarter, way);
        }

        // Dimensions that only measure the centre of an arc to a plane it is on (nothing locks them): the centre is held on the plane
        // as saved. Only a plane that stays where it is whatever a type gives qualifies: a plane a type moves would carry the centre
        // along as a lock does, where an unlocked dimension leaves the centre where it is.
        private readonly HashSet<int> _centreOnPlane = [];

        private int? CentreMeasuredOnPlane(FamilySketchLine line, int plane, int mirror)
        {
            if (!Stays(plane)) return null;
            var measures = records.Dimensions.Where(d => d is { IsAlignment: false, IsEquality: false, HasKnownFlags: true }
                && d.References.Count == 2 && d.References.Contains(new(line.Id, 1, -1)) && d.References.Contains(new(plane, 0, -1))
                && d.SegmentFlags is [FamilyRules.UnlockedSegmentFlag] && d.ParameterIds is [-1] && d.DrivenSegments.Count == 0
                && d.SegmentValues is [var value] && Math.Abs(value) <= Tolerance && AxisOf(d.Axis) == mirror).ToList();
            return measures is [var only] ? only.Id : null;
        }

        // The halves of a closed circle share its centre and radius, and are the element it is.
        private int Centre(FamilySketchLine line, int axis) =>
            Keyed(("centre", line.CircleId ?? line.Id, axis), (line.Arc?.Center ?? line.Ellipse!.Center)[axis], line.CircleId ?? line.Id);

        private int Radius(FamilySketchLine line)
        {
            int node = Keyed(("radius", line.CircleId ?? line.Id), line.Arc!.Radius, line.CircleId ?? line.Id);
            _nodes[node].Length = true;
            return node;
        }

        // An arc whose radius no relation gives keeps the radius it has.
        // Only a relation between radii gives one: a radius or a diameter does, and an alignment passes it on, but the arc it
        // names may itself have its radius from this one. A type that changes any other radius is refused.
        private void KeepRadii(List<(FamilySketchLine Line, int Axis)> arcs)
        {
            if (arcs.Count == 0) return;
            var ungiven = _keys.Where(key => key.Key is ("radius", int)).Select(key => Root(key.Value)).ToHashSet();
            var giving = _equations.Where(equation => !equation.IsWeak)
                .Select(equation => equation.Terms.Select(term => Root(term.Node)).Distinct().ToList())
                .Where(nodes => nodes.All(ungiven.Contains)).ToList();
            for (bool given = true; given;)
            {
                given = false;
                foreach (var radii in giving)
                    if (radii.Where(ungiven.Contains).ToList() is [int only]) given |= ungiven.Remove(only);
            }
            foreach (var circle in arcs.GroupBy(arc => Root(Radius(arc.Line))).Where(circle => ungiven.Contains(circle.Key)))
                _stays.Add(([circle.Key], circle.First().Line.Id, false));
        }

        // An arc no held angle holds keeps its radius, and its centre keeps its place from both ends: Revit 2022 moved such
        // an arc with its ends in every type it was seen in. These yield to what does hold the circle; where the ends move
        // apart they contradict each other and the type is refused.
        private void KeepShapes(List<(FamilySketchLine Line, int Axis)> arcs)
        {
            foreach (var (line, axis) in arcs)
            {
                int radius = Radius(line);
                _equations.Add(new([(radius, 1)], null, 1, _nodes[Root(radius)].Stored, line.Id, true, KeepsShape: true));
                foreach (int component in new[] { (axis + 1) % 3, (axis + 2) % 3 })
                {
                    int centre = Centre(line, component);
                    foreach (int end in new[] { 0, 1 })
                    {
                        int at = Slot(line, end, component);
                        _equations.Add(new([(centre, 1), (at, -1)], null, 1, _nodes[Root(centre)].Stored - _nodes[Root(at)].Stored,
                            line.Id, true, KeepsShape: true));
                    }
                }
            }
        }

        private static bool Undetermined(FamilyModel model, IReadOnlyList<int>? asked = null)
        {
            var any = model.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.TrigParameterId }).OfType<long>().Distinct().ToDictionary(id => id, _ => 0.0);
            return FamilySolver.Solve(model, any, structureOnly: true, asked).Refusal?.Code == "underdetermined";
        }

        // A centre aligned to a plane goes with it, the arc as it is drawn, only where strong relations other than those of
        // such arcs place the two. Where such an arc would be what places a plane, through its centre or an end, whether Revit
        // moves the plane or changes the arc is not known, and the centres are kept as the radii are.
        private void KeepUnplacedCentres()
        {
            if (_alignedCentres.Count == 0) return;
            var arcs = _alignedCentres.Select(centre => centre.Arc).ToHashSet();
            var variables = Enumerable.Range(0, _nodes.Count)
                .Select(node => new FamilyVariable(_nodes[node].Stored, _nodes[Root(node)].Anchored)).ToList();
            FamilyModel Strong(Func<Equation, bool> taken) => new(variables,
                [.. _equations.Where(e => !e.IsWeak && taken(e)).Select(e => new FamilyEquation(
                    [.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                    e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))],
                []);
            var every = Strong(_ => true);
            var others = Strong(e => !e.IsAssumed && !arcs.Contains(e.Source));
            bool drives = _planeNodes.Select(Root).Distinct()
                .Any(node => !Undetermined(every, [node]) && Undetermined(others, [node]));
            foreach (int node in _alignedCentres.Select(centre => Root(centre.Node))
                         .Where(node => drives || Undetermined(others, [node])).ToList())
                _nodes[node].Anchored = true;
        }

        /// <summary>Where an arc tangent to a slanted leg touches its legs follows from the legs and its radius, which the builder of
        /// the faces finds and no variable of the model has. So nothing may hold that place, or hang from it: the arc would leave what
        /// holds it, or what hangs from it would stay where it was saved, in a type that turns the leg or changes the radius.</summary>
        private void CheckTangentBends()
        {
            if (_tangentArcs.Count == 0 || _tangentArcs.All(arc => _hooks.Contains(arc) || _fixedBends.ContainsKey(arc) || _turned.ContainsKey(arc))) return;
            var model = new FamilyModel([.. Enumerable.Range(0, _nodes.Count).Select(node => new FamilyVariable(_nodes[node].Stored, _nodes[Root(node)].Anchored))],
                [.. _equations.Select(e => new FamilyEquation([.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                    e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))], []);
            var stays = _stays.SelectMany(stay => stay.Nodes).Select(Root).ToHashSet();
            foreach (var sweep in _sweeps.Values)
                foreach (int index in _shapes[sweep.Id].Tangent)
                {
                    var arc = _lines[sweep.Path[index].LineId];
                    // The places of a hook are what its reference lines put (see RelateSlopes), which checks them.
                    // The places of a turned bend are what its relations put (see RelateTurned).
                    if (_hooks.Contains(arc.Id) || _fixedBends.ContainsKey(arc.Id) || _turned.ContainsKey(arc.Id)) continue;
                    // The arc of a leg that runs tangent to it is placed by its other end (the axis leg it touches) and its radius:
                    // only the place where it touches the leg is left to the builder of the faces, and nothing may hold or use that.
                    if (_pointed.Values.FirstOrDefault(pointed => pointed.Arc == arc.Id) is { Arc: > 0 } touching)
                    {
                        int plane = _shapes[sweep.Id].Normal;
                        foreach (int node in new[] { Slot(arc, touching.End, (plane + 1) % 3), Slot(arc, touching.End, (plane + 2) % 3) })
                            if (!Undetermined(model, [Root(node)]) || stays.Contains(Root(node))) throw Unsupported($"place of curve {arc.Id}");
                        continue;
                    }
                    int normal = _shapes[sweep.Id].Normal, before = sweep.Path[index - 1].LineId, after = sweep.Path[index + 1].LineId;
                    int along = Direction(_lines[before]) ?? Direction(_lines[after])!.Value;
                    int touches = Direction(_lines[before]) == null == sweep.Path[index].Reversed ? 1 : 0;
                    foreach (int node in new[] { Centre(arc, along), Slot(arc, touches, along), Slot(arc, 1 - touches, along), Slot(arc, touches, 3 - normal - along) })
                        if (!Undetermined(model, [Root(node)]) || stays.Contains(Root(node))) throw Unsupported($"place of curve {arc.Id}");
                }
        }
        // Each end of an arc is the centre plus the radius along the direction the end has from it.
        private void RelateArcs(Dictionary<int, int> axes, Dictionary<int, (int Axis, int Normal)> turns)
        {
            var profiles = _extrusions.Values.Select(e => (Axis: axes[e.Id], Curves: Curves(e), Turned: false))
                .Concat(_revolutions.Values.Select(r => (Axis: turns[r.Id].Normal, Curves: Curves(r), Turned: true)))
                .Concat(_sweeps.Values.Select(s => (Axis: _shapes[s.Id].Along, Curves: Curves(s), Turned: false)))
                // The arcs of a path are in the plane of the path.
                .Concat(_sweeps.Values.Select(s => (Axis: _shapes[s.Id].Normal, Curves: PathCurves(s), Turned: false)));
            var sweepArcs = _sweeps.Values.SelectMany(sweep => Curves(sweep)).Select(line => line.Id).ToHashSet();
            foreach (int id in _heldArcs)
            {
                var line = _lines[id];
                int axis = AxisOf(Normal(line.Arc!))!.Value;
                RelateQuarter(line, axis);
                ArcPlane(line, axis);
                // No contour is drawn from it whose checks would refuse a radius that a type turns inside out: its ends are checked.
                var shape = Shape(line, axis);
                foreach (var (end, direction) in new[] { (0, shape.StartDirection), (1, shape.EndDirection) })
                    _arcEnds.Add((Slot(line, end, (axis + 1) % 3), Slot(line, end, (axis + 2) % 3), Centre(line, (axis + 1) % 3),
                        Centre(line, (axis + 2) % 3), Radius(line), Math.Atan2(direction.V, direction.U), id, null));
            }
            foreach (var sweep in _sweeps.Values)
                if (_shapes[sweep.Id].Turn is { } turn) RelateTurn(_lines[turn.Arc], _shapes[sweep.Id].Normal, turn);
            foreach (var (axis, curves, turned) in profiles)
            {
                foreach (var line in curves.Where(line => _ellipses.Contains(line.Id)).DistinctBy(line => line.Id)) RelateEllipse(line, axis);
                foreach (var line in curves.Where(line => line.Arc != null && !_turnArcs.Contains(line.Id)).DistinctBy(line => line.Id))
                {
                    if (_tangentArcs.Contains(line.Id))
                    {
                        RelateTangentBend(line, axis);
                        continue;
                    }
                    // An end of an arc of any turn is on its circle: at its angle where the sketch holds it there, else where the
                    // circle meets what holds the end.
                    if (_anyTurn.Contains(line.Id))
                    {
                        var (_, start, finish) = AnyTurn(line, axis);
                        var held = HeldEnds(line);
                        // The angle between its ends turns an arc about its centre: it keeps no shape of its own.
                        var spanned = _spanArcs.GetValueOrDefault(line.Id);
                        if (!held[0] && !held[1] && spanned == null) _looseArcs.Add((line, axis));
                        else if (held[0] != held[1] && turned) _halfHeldTurned.Add((line, axis));
                        else if (held[0] != held[1] && sweepArcs.Contains(line.Id)) _halfHeldArcs.Add((line, axis));
                        int span = spanned == null ? -1 : SpanNode(spanned.Angle, line.Id);
                        foreach (var (end, angle) in new[] { (0, start), (1, finish) })
                        {
                            _arcEnds.Add((Slot(line, end, (axis + 1) % 3), Slot(line, end, (axis + 2) % 3), Centre(line, (axis + 1) % 3),
                                Centre(line, (axis + 2) % 3), Radius(line), held[end] ? angle : null, line.Id,
                                spanned == null ? null : (span, spanned.Mid, spanned.Way * (end == 0 ? -0.5 : 0.5))));
                            // An end held at its angle is the centre plus the radius along that direction, whichever of the three the
                            // other relations place first: two held ends, or one with the radius, give the circle from the ends.
                            if (!held[end]) continue;
                            foreach (var (component, along) in new[] { ((axis + 1) % 3, Math.Cos(angle)), ((axis + 2) % 3, Math.Sin(angle)) })
                            {
                                List<(int Node, double Coefficient)> terms = [(Slot(line, end, component), 1), (Centre(line, component), -1)];
                                // The share of the radius on the grid of a direction: two ends whose angles are the same up to rounding take
                                // the same number, which exact elimination would take for two relations a bit apart (the radius nothing),
                                // and an end on an axis through the centre has none, not one of rounding.
                                double share = Math.Round(along * DirectionGrid) / DirectionGrid;
                                if (share != 0) terms.Add((Radius(line), -share));
                                _equations.Add(new(terms, null, 1, 0, line.Id, false));
                            }
                        }
                        continue;
                    }
                    int own = _equations.Count;
                    RelateQuarter(line, axis);
                    // An end the sketch of a revolution holds at no angle leaves the arc wherever the solver of Revit puts it once
                    // something moves: it stays as the file draws it, and a type that would move it is refused. The free end of
                    // the half of a circle closed by its diameter is the exception: it is where the diameter ends (OpenEndOfHalfDisc).
                    if (turned && !HeldEnds(line).All(held => held) && !_unheldEnds.Contains((line.Id, HeldEnds(line)[0] ? 1 : 0)))
                    {
                        int[] centre = [Centre(line, (axis + 1) % 3), Centre(line, (axis + 2) % 3)];
                        // Where no angle holds either end, a centre aligned to a plane waits for KeepUnplacedCentres.
                        int[] aligned = HeldEnds(line) is [false, false]
                            ? [.. centre.Where(node => _onPlanes.Contains(Root(node)))] : [];
                        _alignedCentres.AddRange(aligned.Select(node => (node, line.Id)));
                        // An arc one end of which an angle holds, and whose other end a line joins, keeps its centre and radius only where
                        // nothing else places them: the line puts that end where it meets the circle. A centre aligned to planes is
                        // placed by them and not by that end, and nothing says the free end is where the radius puts it.
                        if (line.CircleId == null && !centre.Any(node => _onPlanes.Contains(Root(node))) && HeldEnds(line) is var heldAt
                            && heldAt[0] != heldAt[1] && Joined(line.Id, heldAt[0] ? 1 : 0))
                        {
                            int free = heldAt[0] ? 1 : 0;
                            _unheldArcs.Add(([own + 2 * free, own + 2 * free + 1], [.. centre, Radius(line)]));
                            continue;
                        }
                        // The radius of a circle that the strong relations place (a label on its radius) goes with them, as the shape of an
                        // ellipse does: only where nothing places it does it stay as drawn (KeepUnheldEllipses).
                        if (line.CircleId != null) _unheldEllipses.Add(([], [Radius(line)], [], false));
                        _keptArcs.Add(([.. centre.Except(aligned), .. line.CircleId != null ? [] : new[] { Radius(line) }], IsSized(line) || aligned.Length > 0));
                    }
                }
            }
        }

        /// <summary>An arc of a path tangent to the legs either side of it (see <see cref="FindTangentBends"/>): its radius is the
        /// length that its dimension from the line of the slanted leg gives, and where it touches an axis leg it is a radius from the
        /// centre across that leg, level with the centre. Where it touches the slanted leg is the foot of the perpendicular from the
        /// centre: no relation of the model, the builder of the faces finds it from the legs and the radius.</summary>
        private void RelateTangentBend(FamilySketchLine arc, int normal)
        {
            int radius = Radius(arc);
            ArcPlane(arc, normal);
            if (_turned.TryGetValue(arc.Id, out var turned))
            {
                RelateTurned(arc, turned, normal);
                return;
            }
            if (_fixedBends.TryGetValue(arc.Id, out var fixedBend)) HoldFixedBend(arc, fixedBend, normal);
            else if (_tangentRadius.TryGetValue(arc.Id, out var dimension))
            {
                if (dimension.ParameterIds[0] != -1) _equations.Add(new([(radius, 1)], dimension.ParameterIds[0], 1, 0, dimension.Id, false));
                else if (dimension.SegmentFlags[0] == FamilyRules.LockedSegmentFlag)
                    _equations.Add(new([(radius, 1)], null, 1, Math.Abs(dimension.SegmentValues[0]), dimension.Id, false));
                else if (!dimension.DrivenSegments.Contains(0))
                    _equations.Add(new([(radius, 1)], null, 1, Math.Abs(dimension.SegmentValues[0]), dimension.Id, true));
            }
            else if (!_hooks.Contains(arc.Id) && !(records.RadialDimensions ?? []).Any(radial => radial.Arc.ElementId == arc.Id))
                throw Unsupported($"radius of curve {arc.Id}");
            var centre = arc.Arc!.Center;
            for (int end = 0; end < 2; end++)
            {
                // A join is listed from either of its curves.
                int? joined = records.Joints.Select(j => j.LineId == arc.Id && j.End == end && j.OtherEnd is 0 or 1 ? j.OtherLineId
                    : j.OtherLineId == arc.Id && j.OtherEnd == end && j.End is 0 or 1 ? j.LineId : (int?)null).FirstOrDefault(id => id != null);
                if (joined is not int other || !_lines.TryGetValue(other, out var leg)) throw Unsupported($"curve {arc.Id}");
                if (Direction(leg) is not int along) continue;
                int across = 3 - normal - along;
                double[] at = end == 0 ? arc.Start : arc.End;
                double side = Math.Sign(at[across] - centre[across]);
                if (!(Math.Abs(Math.Abs(at[across] - centre[across]) - arc.Arc.Radius) <= Tolerance && Math.Abs(at[along] - centre[along]) <= Tolerance))
                    throw Unsupported($"curve {arc.Id}");
                _equations.Add(new([(Slot(arc, end, across), 1), (Centre(arc, across), -1), (radius, -side)], null, 1, 0, arc.Id, false));
                _equations.Add(new([(Slot(arc, end, along), 1), (Centre(arc, along), -1)], null, 1, 0, arc.Id, false));
            }
        }

        /// <summary>A bend a label turns (<see cref="ReadTurned"/>): the held end is a radius from the centre across the axis leg,
        /// level with it; the other end is the centre plus the radius turned by the label from there, which is the cosine and the
        /// sine of the label times the radius; and the leg it ends on lies at the tangent of the label to the axis leg, or, where a
        /// length with a label measures the leg, runs that long along the cosine and the sine. The radius is a label's, or what these
        /// and the places of the legs leave.</summary>
        private void RelateTurned(FamilySketchLine arc, TurnedBend turned, int normal)
        {
            int radius = Radius(arc);
            var centre = arc.Arc!.Center;
            var (axisLeg, leg, angle) = (turned.Axis, turned.Leg, turned.Angle);
            int along = Direction(axisLeg)!.Value, across = 3 - normal - along;
            double[] at = turned.Held == 0 ? arc.Start : arc.End;
            int side = Math.Sign(at[across] - centre[across]);
            if (side == 0 || !(Math.Abs(Math.Abs(at[across] - centre[across]) - arc.Arc.Radius) <= Tolerance && Math.Abs(at[along] - centre[along]) <= Tolerance))
                throw Unsupported($"curve {arc.Id}");
            _equations.Add(new([(Slot(arc, turned.Held, across), 1), (Centre(arc, across), -1), (radius, -side)], null, 1, 0, arc.Id, false));
            _equations.Add(new([(Slot(arc, turned.Held, along), 1), (Centre(arc, along), -1)], null, 1, 0, arc.Id, false));
            // The other end: the unit direction of the held end from the centre is (0, side) across; turned by the angle one way, the
            // component along the axis leg is -side*sense*sin and the one across it is side*cos. The pairs (along, across) are
            // (u, v) or (v, u) as the axes go; a pair that is (v, u) turns the other way round.
            int turning = along == (normal + 1) % 3 ? turned.Sense : -turned.Sense;
            int free = 1 - turned.Held;
            double saved = angle.Value;
            // across: side*cos; along: -side*turning*sin (the direction rotated by turning*angle in the (along, across) plane).
            _equations.Add(new([(Slot(arc, free, across), 1), (Centre(arc, across), -1), (radius, -side * Math.Cos(saved))], null, 1, 0, angle.Id, false,
                SlopeParameter: angle.ParameterId, SlopeFunction: FamilySlopeFunction.Cosine));
            _equations.Add(new([(Slot(arc, free, along), 1), (Centre(arc, along), -1), (radius, side * turning * Math.Sin(saved))], null, 1, 0, angle.Id, false,
                SlopeParameter: angle.ParameterId, SlopeFunction: FamilySlopeFunction.Sine));
            if (turned.Line is { } press) RelatePress(arc, turned, press, normal);
            if (!_turnedDone.Add(leg.Id)) return;
            // The leg: its length with a label turned by the angle, or its slope as the tangent of the angle.
            double[] run = [.. Enumerable.Range(0, 3).Select(c => leg.End[c] - leg.Start[c])];
            if (!_turnedLengths.TryGetValue(leg.Id, out var measuring))
            {
                _equations.Add(new([(Slot(leg, 1, across), 1), (Slot(leg, 0, across), -1), (Slot(leg, 1, along), -run[across] / run[along]),
                    (Slot(leg, 0, along), run[across] / run[along])], null, 1, 0, angle.Id, false, IsSlope: true, SlopeParameter: angle.ParameterId));
                return;
            }
            _equations.Add(new([(Slot(leg, 1, along), 1), (Slot(leg, 0, along), -1)], measuring.ParameterIds[0], Math.Sign(run[along]), 0, measuring.Id, false,
                TrigParameter: angle.ParameterId));
            _equations.Add(new([(Slot(leg, 1, across), 1), (Slot(leg, 0, across), -1)], measuring.ParameterIds[0], Math.Sign(run[across]), 0, measuring.Id, false,
                TrigParameter: angle.ParameterId, TrigSine: true));
        }

        private readonly HashSet<int> _turnedDone = [];

        /// <summary>The end of a bend no constraint holds tangent is on the line its leg lies on, ahead of the corner of that line: it
        /// is the corner plus a reach along the line, which the label turns (the cosine and the sine of the label, as for the end of
        /// the arc). The reach is no label: it is what the end of the arc, from the centre, leaves, and the second of the two relations
        /// holds it again, so a type where the end is not on the line (the arc not tangent to the axis leg) is refused.</summary>
        private void RelatePress(FamilySketchLine arc, TurnedBend turned, PressLine press, int normal)
        {
            int along = Direction(turned.Axis)!.Value, across = 3 - normal - along, free = 1 - turned.Held;
            var planes = new Dictionary<int, FamilyReference> { [(normal + 1) % 3] = press.First, [(normal + 2) % 3] = press.Second };
            double[] from = press.Corner == 0 ? press.Reference.Start : press.Reference.End, at = free == 0 ? arc.Start : arc.End;
            int legEnd = MeetsAt(arc, free, turned.Leg)!.Value;
            int reach = Keyed(("pressreach", turned.Leg.Id), Math.Sqrt(Math.Pow(at[along] - from[along], 2) + Math.Pow(at[across] - from[across], 2)), turned.Angle.Id);
            _nodes[reach].Length = true;
            // From the end of the arc the leg runs on to its other end.
            double[] onward = [.. Enumerable.Range(0, 3).Select(c => legEnd == 0 ? turned.Leg.End[c] - turned.Leg.Start[c] : turned.Leg.Start[c] - turned.Leg.End[c])];
            int Corner(int axis) => Resolve(new(planes[axis].ElementId, 0, -1), axis, turned.Angle.Id);
            _equations.Add(new([(Slot(arc, free, along), 1), (Corner(along), -1), (reach, -Math.Sign(onward[along]) * Math.Cos(turned.Angle.Value))], null, 1, 0, turned.Angle.Id, false,
                SlopeParameter: turned.Angle.ParameterId, SlopeFunction: FamilySlopeFunction.Cosine));
            _equations.Add(new([(Slot(arc, free, across), 1), (Corner(across), -1), (reach, -Math.Sign(onward[across]) * Math.Sin(turned.Angle.Value))], null, 1, 0, turned.Angle.Id, false,
                SlopeParameter: turned.Angle.ParameterId, SlopeFunction: FamilySlopeFunction.Sine));
        }

        // The node of the angle between the ends of an arc, in radians: what its label gives in a type, or the saved angle where a
        // lock holds it.
        private int SpanNode(FamilyAngularDimension angle, int arc)
        {
            int node = Keyed(("span", arc), angle.Value, angle.Id);
            _nodes[node].Length = true;
            if (angle.ParameterId == -1) _nodes[node].Anchored = true;
            else _equations.Add(new([(node, 1)], angle.ParameterId, 1, 0, angle.Id, false));
            return node;
        }

        // Each end of a quarter arc is the centre plus the radius along the direction the file draws it in.
        private void RelateQuarter(FamilySketchLine line, int axis)
        {
            var shape = Shape(line, axis);
            foreach (var (end, direction) in new[] { (0, shape.StartDirection), (1, shape.EndDirection) })
                foreach (var (component, along) in new[] { ((axis + 1) % 3, direction.U), ((axis + 2) % 3, direction.V) })
                {
                    List<(int Node, double Coefficient)> terms = [(Slot(line, end, component), 1), (Centre(line, component), -1)];
                    if (along != 0) terms.Add((Radius(line), -along));
                    // Across the direction to an unheld end this only says that the end is at its angle (see CheckUnheldEnds).
                    _equations.Add(new(terms, null, 1, 0, line.Id, false, IsAssumed: along == 0 && _unheldEnds.Contains((line.Id, end))));
                }
        }

        // A quarter arc of no form stays a quarter arc where every angle of it is between its own two ends and holds that span,
        // by a label or a lock, at the one it is drawn with, and an end of it is held at its angle: by the sketch, or by locks.
        // Its ends then follow its centre and its radius. Only an arc that something computed names is followed: one a
        // dimension measures, or one an alignment ties to an arc of a form.
        private IEnumerable<int> HeldArcs(IReadOnlyList<FamilySketchLine> formed)
        {
            var own = formed.Select(line => line.Id).ToHashSet();
            foreach (var line in formed)
                if (line.CircleId is int circle) own.Add(circle);
            // What alignments tie to an arc of a form, at once or through other aligned arcs.
            var tied = own.ToHashSet();
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var alignment in records.ArcAlignments)
                    if (tied.Contains(alignment.First.ElementId) != tied.Contains(alignment.Second.ElementId))
                        grew = tied.Add(alignment.First.ElementId) | tied.Add(alignment.Second.ElementId);
            }
            var named = records.Dimensions.SelectMany(dimension => dimension.References).Select(reference => reference.ElementId)
                .Concat(tied).Where(id => !own.Contains(id) && !_apartLines.Contains(id) && !_inertLines.Contains(id)).Distinct().Order();
            foreach (int id in named)
            {
                if (!_lines.TryGetValue(id, out var line) || line.Arc is not { } arc || AxisOf(Normal(arc)) is not int axis
                    || QuarterShape(line, axis) == null) continue;
                var angles = Angles.Where(angle => angle.References.Any(reference => reference.ElementId == id)).ToList();
                if (angles.Count > 0 && angles.All(angle => IsSpan(angle, line)
                        && (angle.ParameterId != -1 || angle.SegmentFlags == FamilyRules.LockedSegmentFlag))
                    && (HeldEnds(line).Any(held => held) || LockedAtItsAngle(line, axis))
                    // An arc an alignment ties to one of a form is as that one. Any other needs its radius or its centre held:
                    // else a type that moves an end could grow it or carry it along, and which of the two Revit does is not known.
                    && (tied.Contains(id) || SizedOrCentred(line, axis)))
                    yield return id;
            }
        }

        // The arc of a sketch that an arc edge of a blend or a round side of an extrusion is, named through a combination that joins
        // it: the edge made by the side that has the arc of the curve tag for its end (history [13, tag, end]) is the arc itself, at
        // the first sketch for end 1 and at the second for end 0; the round side of an extrusion is the arc it is drawn from, run
        // along its length. Null when the reference is no such edge or face.
        private FamilySketchLine? ArcOfMember(FamilyReference reference)
        {
            if (!_combinations.TryGetValue(reference.ElementId, out var combination) || reference.SubTag != -1) return null;
            FamilyFaceOrigin origin = default;
            bool face = combination.Faces?.TryGetValue(reference.GeometryTag, out origin) == true;
            bool edge = combination.Edges?.TryGetValue(reference.GeometryTag, out var made) == true;
            if (face == edge) return null;
            if (edge) origin = combination.Edges![reference.GeometryTag];
            if (!_extrusions.TryGetValue(origin.Member, out var member)) return null;
            int key;
            if (edge)
            {
                if (member.Blend == null || !member.EdgeHistory.TryGetValue(origin.Tag, out var history)
                    || history is not [13, var tag, (0 or 1) and var end])
                    return null;
                key = end == 1 ? tag : ~tag;
            }
            else
            {
                if (member.Blend != null || !member.FaceHistory.TryGetValue(origin.Tag, out var history) || history is not [3, var curve])
                    return null;
                key = curve;
            }
            return member.ProfileCurves.TryGetValue(key, out var profile)
                && _lines.TryGetValue(profile.LineId, out var line) && line.Arc != null ? line : null;
        }

        // Whether a radial dimension names the arc, directly or as the round side of a joined extrusion.
        private bool IsSized(FamilySketchLine arc) =>
            (records.RadialDimensions ?? []).Any(radial => _lines.TryGetValue(radial.Arc.ElementId, out var named) && named.Arc != null
                ? named.Id == arc.Id : ArcOfMember(radial.Arc)?.Id == arc.Id);

        // Whether a label or a lock holds the radius of an arc, or locks hold its centre along both axes of its plane.
        private bool SizedOrCentred(FamilySketchLine line, int axis) =>
            (records.RadialDimensions ?? []).Any(radial => radial.Arc.ElementId == line.Id
                && (radial.ParameterId != -1 || radial.SegmentFlags == FamilyRules.LockedSegmentFlag))
            || LockedTo(line, (axis + 1) % 3, 1, -1).Count > 0 && LockedTo(line, (axis + 2) % 3, 1, -1).Count > 0;

        // What locks across an axis hold the centre (tag 1) or an end (tag 0) of an arc to.
        private HashSet<FamilyReference> LockedTo(FamilySketchLine line, int across, int geometry, int point) => records.Dimensions
            .Where(dimension => dimension is { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag] }
                && AxisOf(dimension.Axis) == across
                && dimension.References.Any(r => r.ElementId == line.Id && r.GeometryTag == geometry && r.SubTag == point))
            .SelectMany(dimension => dimension.References.Where(r => r.ElementId != line.Id)).ToHashSet();

        // Locks of one plane, line or point to the centre of an arc and to an end of it, across the direction the end has from the
        // centre, hold the end at its angle as the sketch does.
        private bool LockedAtItsAngle(FamilySketchLine line, int axis)
        {
            var shape = Shape(line, axis);
            return new[] { (End: 0, Direction: shape.StartDirection), (End: 1, Direction: shape.EndDirection) }.Any(end =>
            {
                int across = (axis + (end.Direction.U == 0 ? 1 : 2)) % 3;
                return LockedTo(line, across, 0, end.End).Overlaps(LockedTo(line, across, 1, -1));
            });
        }
        // An angle between the two ends of the arc, at the one it is drawn with.
        private static bool IsSpan(FamilyAngularDimension angle, FamilySketchLine line) => IsReadAngle(angle) && !angle.Driven
            && angle.References is [{ GeometryTag: 0, SubTag: 0 or 1 } one, { GeometryTag: 0, SubTag: 0 or 1 } other]
            && one.ElementId == line.Id && other.ElementId == line.Id && one.SubTag != other.SubTag
            && Math.Abs(angle.Value - Math.Abs(line.Arc!.EndAngle - line.Arc.StartAngle)) <= Tolerance;

        // Both ends share the normal coordinate of the sketch, even when only one end is measured.
        private int ArcPlane(FamilySketchLine line, int axis)
        {
            int plane = Keyed(("arc plane", line.SketchId, axis), line.Arc!.Center[axis], line.Id);
            for (int end = 0; end < 2; end++) Merge(plane, Slot(line, end, axis), line.Id);
            return plane;
        }

        private void PlaceArcPlane(int sketch, int axis, int plane, int source)
        {
            if (_keys.TryGetValue(("arc plane", sketch, axis), out int node)) Merge(plane, node, source);
        }

        // Two arcs a locked alignment holds are one circle in every type: their centres and radii are the same. One of which
        // neither arc is followed gives nothing that is computed, and is refused where it matters (CheckReferrers).
        private void RelateAlignedArcs()
        {
            // The alignment joins the planes of the two sketches, which would carry what one stands on along with the other.
            // So both must stand on the same: a form's sketch where its form does, any other where it is read with the sketch.
            var formed = new Dictionary<int, FamilyReference?>();
            foreach (var (sketch, host) in _extrusions.Values.Select(e => (e.SketchId, e.PlaneHost))
                         .Concat(_revolutions.Values.Select(r => (r.SketchId, r.PlaneHost)))
                         .Concat(_sweeps.Values.Select(s => (s.PathSketchId, s.PathHost))))
                formed[sketch] = host;
            FamilyReference? StandsOn(FamilySketchLine line)
            {
                var host = formed.TryGetValue(line.SketchId, out var of) ? of
                    : records.SketchPlanes.TryGetValue(line.SketchId, out var sketch) ? sketch.Host
                    : throw Unsupported($"sketch plane of curve {line.Id}");
                // A datum plane is one place, whatever a reference names of it.
                return host is { } named && _planes.TryGetValue(named.ElementId, out var datum) && datum.Origin.Length > 0
                    ? new(named.ElementId, -1, -1) : host;
            }
            _relatedAlignments.UnionWith(records.UnlockedArcAlignments.Where(OnlyDragsRegion).Select(alignment => alignment.Id));
            foreach (var alignment in records.ArcAlignments)
            {
                // An arc of a form kept as stored has to stay where it is, so what it is aligned to is not passed over.
                if (new[] { alignment.First.ElementId, alignment.Second.ElementId }.All(id =>
                        !IsProfileArc(id) && !_storedLines.Contains(id) && !records.StoredForms.ContainsKey(id))) continue;
                string id = Text(alignment.Id);
                if (!FamilyRules.IsKnownDimensionFlags(true, alignment.Flags))
                    throw Unrecognized($"flags {alignment.Flags} of dimension {id}");
                FamilySketchLine Arc(FamilyReference reference) => reference is { GeometryTag: 0, SubTag: -1 }
                    && _lines.TryGetValue(reference.ElementId, out var line) && line.Arc != null
                        ? line : ArcOfMember(reference) ?? throw Unrecognized($"reference of {id} to element {reference.ElementId}");
                var (first, second) = (Arc(alignment.First), Arc(alignment.Second));
                // An arc of a sketch that follows the path leaves the circle to the path (CheckDrawings sees to what it names).
                if (new[] { first, second }.Any(line => _drawingLines.Contains(line.Id) && Follows(line.SketchId)))
                {
                    _relatedAlignments.Add(alignment.Id);
                    continue;
                }
                // What gives neither arc its centre and radius gives the alignment nothing to follow.
                foreach (var line in new[] { first, second })
                    if (!IsProfileArc(line.Id)) throw Unsupported($"curve {line.Id}");
                // An arc aligned to the arc edge of a member of a combination is aligned to the arc that edge is drawn from, along the
                // axis of its plane: the planes the two lie in are not held together (an edge of a blend lies at the offset of its
                // end, not in the sketch), so only the centre across the axis and the radius are.
                if (alignment.First.GeometryTag != 0 || alignment.Second.GeometryTag != 0)
                {
                    if (AxisOf(Normal(first.Arc!)) is not int along || AxisOf(Normal(second.Arc!)) != along
                        || Enumerable.Range(0, 3).Where(c => c != along).Any(c => Math.Abs(first.Arc!.Center[c] - second.Arc!.Center[c]) > Tolerance)
                        || Math.Abs(first.Arc!.Radius - second.Arc!.Radius) > Tolerance)
                        throw new Refused("inconsistent", id);
                    foreach (int component in new[] { (along + 1) % 3, (along + 2) % 3 })
                        _equations.Add(new([(Centre(first, component), 1), (Centre(second, component), -1)], null, 1, 0, alignment.Id, false));
                    _equations.Add(new([(Radius(first), 1), (Radius(second), -1)], null, 1, 0, alignment.Id, false));
                    _relatedAlignments.Add(alignment.Id);
                    continue;
                }
                if (!SameCircle(first.Arc!, second.Arc!) || AxisOf(Normal(first.Arc!)) is not int axis)
                    throw new Refused("inconsistent", id);
                if (StandsOn(first) != StandsOn(second)) throw Unsupported($"sketch planes of {id}");
                Merge(ArcPlane(first, axis), ArcPlane(second, axis), alignment.Id);
                foreach (int component in new[] { (axis + 1) % 3, (axis + 2) % 3 })
                    _equations.Add(new([(Centre(first, component), 1), (Centre(second, component), -1)], null, 1, 0, alignment.Id, false));
                _equations.Add(new([(Radius(first), 1), (Radius(second), -1)], null, 1, 0, alignment.Id, false));
                _relatedAlignments.Add(alignment.Id);
            }
        }

        // The held end of an arc that is the whole path is the centre plus the radius along the direction it has from it, as for any
        // arc. The other end is placed by the angle: a length of its own, which a label sets (in radians), else it stays as saved.
        private void RelateTurn(FamilySketchLine line, int normal, TurnShape turn)
        {
            if (turn.Span is { } span)
            {
                RelateSpanTurn(line, normal, turn, span);
                return;
            }
            foreach (var (component, along) in new[] { ((normal + 1) % 3, turn.Radial.U), ((normal + 2) % 3, turn.Radial.V) })
            {
                List<(int Node, double Coefficient)> terms = [(Slot(line, turn.Held, component), 1), (Centre(line, component), -1)];
                if (along != 0) terms.Add((Radius(line), -along));
                // Across the direction to an unheld end this only says that the end is at its angle (see CheckUnheldEnds).
                _equations.Add(new(terms, null, 1, 0, line.Id, false, IsAssumed: turn.Assumed && along == 0));
            }
            int angle = Keyed(("turnangle", line.Id), turn.Angle.Value, turn.Angle.Id);
            _nodes[angle].Length = true;
            if (turn.Angle.ParameterId == -1) _nodes[angle].Anchored = true;
            else _equations.Add(new([(angle, 1)], turn.Angle.ParameterId, 1, 0, turn.Angle.Id, false));
        }

        // The middle of an arc that turns about its centre by the angle between its ends is the centre plus the radius in the
        // direction across the plane its ends are equally far from; each end is half the angle from it (as for an arc of a profile).
        private void RelateSpanTurn(FamilySketchLine line, int normal, TurnShape turn, SpanArc span)
        {
            foreach (var (component, along) in new[] { ((normal + 1) % 3, turn.Radial.U), ((normal + 2) % 3, turn.Radial.V) })
            {
                List<(int Node, double Coefficient)> terms = [(MidNode(line, component), 1), (Centre(line, component), -1)];
                if (along != 0) terms.Add((Radius(line), -along));
                _equations.Add(new(terms, null, 1, 0, line.Id, false));
            }
            int angle = SpanNode(span.Angle, line.Id);
            foreach (int end in new[] { 0, 1 })
                _arcEnds.Add((Slot(line, end, (normal + 1) % 3), Slot(line, end, (normal + 2) % 3), Centre(line, (normal + 1) % 3),
                    Centre(line, (normal + 2) % 3), Radius(line), null, line.Id, (angle, span.Mid, span.Way * (end == 0 ? -0.5 : 0.5))));
        }

        // A radius or a diameter holds as a length does, in the unit of its own measure.
        private void RelateRadii()
        {
            foreach (var radial in records.RadialDimensions ?? [])
            {
                string id = Text(radial.Id);
                if (_radialArrays.TryGetValue(radial.Arc.ElementId, out var ring))
                {
                    RelateArrayRadius(radial, ring);
                    continue;
                }
                // The round side of an extrusion that a combination joins is measured as the arc it is drawn from.
                bool named = _lines.TryGetValue(radial.Arc.ElementId, out var arc) && arc.Arc != null;
                if (!named && (arc = ArcOfMember(radial.Arc)) == null)
                    throw Unrecognized($"reference of {id} to element {radial.Arc.ElementId}");
                // A form kept as stored is drawn with the radius it has, so a type that gives the arc another one has to show it.
                if (!IsProfileArc(arc!.Id) && !_storedLines.Contains(arc.Id)) continue;
                if (named && (radial.Arc.GeometryTag != 0 || radial.Arc.SubTag != -1))
                    throw Unrecognized($"reference of {id} to tag {radial.Arc.GeometryTag} of element {arc.Id}");
                HoldRadial(radial, Radius(arc));
            }
        }

        // A radial dimension of a known kind holds the radius at <radiusNode> as a length does, in the unit of its own measure.
        // The kinds of dimension style that measure a radius (0, 2) and a diameter (9) were read from the files.
        private int HoldRadial(FamilyRadialDimension radial, int radiusNode)
        {
            string id = Text(radial.Id);
            int times = FamilyRules.RadialStyleFactor(radial.StyleType)
                ?? throw Unrecognized($"style {radial.StyleType} of dimension {id}");
            if (!FamilyRules.IsKnownDimensionFlags(false, radial.Flags))
                throw Unrecognized($"flags {radial.Flags} of dimension {id}");
            if (radial.SegmentFlags is not (FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag))
                throw Unrecognized($"segments of dimension {id}");
            (int, int)[] length = [(radiusNode, times)];
            if (radial.ParameterId != -1) _equations.Add(new([.. length], radial.ParameterId, 1, 0, radial.Id, false));
            else if (radial.SegmentFlags == FamilyRules.LockedSegmentFlag)
                _equations.Add(new([.. length], null, 1, radial.Value, radial.Id, false));
            else if (!radial.Driven) _equations.Add(new([.. length], null, 1, radial.Value, radial.Id, true));
            return times;
        }

        /// <summary>The radius of a radial array (<see cref="CheckRadialArrays"/>) holds as the radius of an arc does. Every member
        /// stands that far from the centre along the direction the array turns the original to, which the saved state gives, so
        /// each coordinate of a member in the plane of the turn is that direction's component times the radius, from the centre.</summary>
        private void RelateArrayRadius(FamilyRadialDimension radial, FamilyRadialArrayRecord array)
        {
            string id = Text(radial.Id);
            // Tag 6 is the circle of the array, the one the dimension of every radial array seen refers to.
            if (radial.Arc.GeometryTag != 6 || radial.Arc.SubTag != -1)
                throw Unrecognized($"reference of {id} to tag {radial.Arc.GeometryTag} of element {array.Id}");
            int radius = Keyed(("radius of array", array.Id), array.Circle.Radius, array.Id);
            // The dimension has to say the radius the file draws, and something has to place it.
            int times = HoldRadial(radial, radius);
            if (!(Math.Abs(radial.Value - times * array.Circle.Radius) <= Tolerance) || radial.Driven && radial.ParameterId == -1)
                throw Unrecognized($"value of dimension {id}");
            _radiusLabels.Add(array.Id, radial.ParameterId == -1 ? null : radial.ParameterId);
            var circle = array.Circle;
            double[] normal = [circle.XAxis[1] * circle.YAxis[2] - circle.XAxis[2] * circle.YAxis[1],
                circle.XAxis[2] * circle.YAxis[0] - circle.XAxis[0] * circle.YAxis[2],
                circle.XAxis[0] * circle.YAxis[1] - circle.XAxis[1] * circle.YAxis[0]];
            int about = AxisOf(normal)!.Value;
            foreach (var member in _radialGroups.Values.Where(member => member.Array == array))
            {
                var instance = member.Instance;
                for (int axis = 0; axis < 3; axis++)
                    if (axis != about)
                        _equations.Add(new([(OriginNode(instance, axis), 1), (radius, -(instance.Origin[axis] - circle.Center[axis]) / circle.Radius)],
                            null, 1, circle.Center[axis], instance.Id, false));
            }
        }

        /// <summary>An angle between a slanted line of the profile of an extrusion or a revolution and a plane across
        /// an axis of the line's sketch, or a line along one: the line keeps the angle, so its run across that axis is its run
        /// along the other axis of the sketch times the slope it is drawn at. The angle must be the one the file draws, measured
        /// from either side. A label of such a line turns it by the value of a type: its slope is then the tangent of the label in
        /// each type, leaning the way the file draws it (see <see cref="FamilyEquation.SlopeParameterId"/>). That line has no one
        /// direction to hold other lines at, and no dimension across its direction measures it. A label of a leaning reference
        /// line holds it to the angle the file has (HoldAngle). An unlocked angle holds only what the others leave free. All such
        /// angles of a line hold the one slope it is drawn at, so the line keeps one relation for them, strong when one of them is
        /// locked: two slopes of it, which the rounding of their tangents leaves a last bit apart, would be eliminated exactly as
        /// two, and lay the line flat.</summary>
        private void RelateSlopes()
        {
            var slanted = _extrusions.Values.SelectMany(Curves).Concat(_revolutions.Values.SelectMany(Curves))
                .Where(line => _slanted.Contains(line.Id)).Select(line => line.Id).Concat(_leaning).Concat(_hookLegs).ToHashSet();
            var slopes = new Dictionary<int, Equation>();
            // A leaning axis keeps the slope the file draws it at: the frame the revolution is built in is turned by that angle, in
            // every type, so a type that moves one end of the axis off it is refused (weak, yet it must hold).
            foreach (var revolution in _revolutions.Values.Where(form => _axisLean.ContainsKey(form.Id)))
            {
                var axis = _lines[revolution.AxisLineId];
                int normal = AxisOf(revolution.PlaneNormal)!.Value, run = (normal + 1) % 3, across = (normal + 2) % 3;
                if (Math.Abs(axis.End[run] - axis.Start[run]) < Math.Abs(axis.End[across] - axis.Start[across])) (run, across) = (across, run);
                double slope = (axis.End[across] - axis.Start[across]) / (axis.End[run] - axis.Start[run]);
                _equations.Add(new([(Slot(axis, 1, across), 1), (Slot(axis, 0, across), -1), (Slot(axis, 1, run), -slope), (Slot(axis, 0, run), slope)],
                    null, 1, 0, revolution.Id, true, IsSlope: true, MustHold: true));
                _axisNodes.Add([Slot(axis, 1, across), Slot(axis, 1, run), Slot(axis, 0, across), Slot(axis, 0, run)]);
            }
            // The direction each line with a slope keeps, a unit vector in the plane of its sketch, the way the line is drawn.
            var directions = new Dictionary<int, double[]>();
            // The label of an angle of a slanted line of a profile sets the slope of that line in each type (SlopeParameter). A
            // leaning reference line may keep its slope by a label too: the label must have the angle the file has in every type
            // (HoldAngle), which is then the angle a line keeps that no type turns.
            foreach (var angle in Angles.Where(angle => !angle.Driven && IsReadAngle(angle)
                         && (angle.ParameterId == -1 || angle.References.Any(reference => slanted.Contains(reference.ElementId)))))
            {
                if (angle.References is not [var first, var second]) continue;
                var (reference, other) = slanted.Contains(first.ElementId) ? (first, second) : (second, first);
                if (reference is not { GeometryTag: 0, SubTag: -1 } || other is not { GeometryTag: 0, SubTag: -1 }
                    || !slanted.Contains(reference.ElementId))
                    continue;
                var line = _lines[reference.ElementId];
                if (LineSketchNormal(line.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal) continue;
                int? across = _planes.TryGetValue(other.ElementId, out var plane) ? AxisOf(plane.Normal)
                    : _lines.TryGetValue(other.ElementId, out var straight) && Direction(straight) is int along && along != normal
                        ? 3 - normal - along : null;
                if (across is not int v || v == normal) continue;
                int u = 3 - normal - v;
                double runU = line.End[u] - line.Start[u], runV = line.End[v] - line.Start[v];
                double measured = Math.Acos(Math.Min(1, Math.Abs(Math.Cos(angle.Value))));
                if (!(Math.Abs(Math.Atan(Math.Abs(runV / runU)) - measured) <= Tolerance)) continue;
                double slope = Math.Sign(runU) * Math.Sign(runV) * Math.Tan(measured);
                // A label of a line of a profile gives the line the tangent of its angle in each type, with the sign the file leans it
                // with. Where the angle is 45 degrees to the plane it is 45 to the plane across the other axis as well, so what
                // the file saves does not tell which of them the label measures: no relation reads it. A line that holds a slope
                // another way is left to it, and so is the angle.
                if (angle.ParameterId != -1 && !_leaning.Contains(reference.ElementId))
                {
                    if (Math.Abs(Math.Atan(Math.Abs(runV / runU)) - Math.PI / 4) <= Tolerance) continue;
                    List<(int Node, double Coefficient)> terms =
                        [(Slot(line, 1, v), 1), (Slot(line, 0, v), -1), (Slot(line, 1, u), -slope), (Slot(line, 0, u), slope)];
                    bool obtuse = angle.Value > Math.PI / 2;
                    if (!slopes.TryGetValue(line.Id, out var kept))
                        slopes[line.Id] = new(terms, null, 1, 0, angle.Id, false, IsSlope: true, SlopeParameter: angle.ParameterId,
                            SlopeObtuse: obtuse);
                    // Another angle of the line holds it only as the same relation: the same label, saved on the same side of a right
                    // angle, to a plane across the same axis.
                    else if (kept.SlopeParameter != angle.ParameterId || kept.SlopeObtuse != obtuse
                        || !kept.Terms.Select(term => term.Node).SequenceEqual(terms.Select(term => term.Node)))
                        continue;
                    _slopeAngles.Add(angle);
                    _turningSlopes.Add(line.Id);
                    continue;
                }
                if (slopes.TryGetValue(line.Id, out var turning) && turning.SlopeParameter != null) continue;
                // The angle is stored with the rounding of its own computation, and two lines at one angle (the sides of a
                // symmetric guide sketch) would get two tangents a few bits apart, which exact elimination takes for two
                // relations: snapped as the directions of dimensions are (DirectionGrid). Only the lines of guide sketches are.
                // The direction another line is turned from stays the exact one: the rounding would double in the turn.
                double drawn = slope;
                if (readGuides && _leaning.Contains(line.Id)) slope = Math.Round(slope * DirectionGrid) / DirectionGrid;
                bool weak = angle.ParameterId == -1 && angle.SegmentFlags == FamilyRules.UnlockedSegmentFlag;
                if (!slopes.TryGetValue(line.Id, out var held) || held.IsWeak && !weak)
                    slopes[line.Id] = new([(Slot(line, 1, v), 1), (Slot(line, 0, v), -1), (Slot(line, 1, u), -slope), (Slot(line, 0, u), slope)],
                        null, 1, 0, angle.Id, weak, IsSlope: true);
                if (!directions.ContainsKey(line.Id))
                {
                    var heading = new double[3];
                    (heading[u], heading[v]) = (1, drawn);
                    directions.Add(line.Id, Oriented(heading, line));
                }
                if (_slopeAngles.Add(angle)) HoldAngle(angle);
            }
            // A line measured to a plane across no axis is held parallel to it, at the direction the plane has in the sketch.
            foreach (var (id, (dimension, across)) in _parallelToPlane)
            {
                var line = _lines[id];
                if (slopes.ContainsKey(id) || LineSketchNormal(line.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal)
                    throw Unsupported($"slanted dimension {Text(dimension)} measured to line {id}");
                int a = (normal + 1) % 3, b = (normal + 2) % 3;
                double[] heading = new double[3];
                (heading[a], heading[b]) = (-across[b], across[a]);
                // The run of the line across the direction is nothing, with the very numbers the dimension measures it by, so that the
                // two relations are as dependent as they are, and elimination leaves no pivot of rounding.
                slopes[id] = new([(Slot(line, 1, a), across[a]), (Slot(line, 0, a), -across[a]), (Slot(line, 1, b), across[b]), (Slot(line, 0, b), -across[b])],
                    null, 1, 0, dimension, false, IsSlope: true);
                directions.Add(id, Oriented(heading, line));
            }
            PropagateSlopes(slopes, directions);
            JoinStraightSides(slopes);
            // The end of a hook arc is a radius from its centre, along the line it and the centre are on or across the leg it is
            // tangent to; which side of the centre it is on is where the file draws it.
            foreach (var (arcId, end, legId, onLine) in _hookEnds)
            {
                var arc = _lines[arcId];
                // The guide lines of a hook are read on the second pass, like any family that has an angle only they hold.
                if (!readGuides) throw Unrecognized($"AngularDim {Text(Angles.First(angle => angle.References.Any(r => r.ElementId == legId)).Id)}");
                if (!slopes.ContainsKey(legId) || !directions.TryGetValue(onLine >= 0 ? onLine : legId, out var heading)
                    || LineSketchNormal(arc.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal)
                    throw Unsupported($"curve {arcId} is not tangent to a leg");
                int a = (normal + 1) % 3, b = (normal + 2) % 3;
                double[] way = onLine >= 0 ? heading : new double[3];
                if (onLine < 0) (way[a], way[b]) = (-heading[b], heading[a]);
                double[] at = end == 0 ? arc.Start : arc.End, centre = arc.Arc!.Center;
                double off = way[a] * (at[a] - centre[a]) + way[b] * (at[b] - centre[b]);
                double across = way[a] * (at[b] - centre[b]) - way[b] * (at[a] - centre[a]);
                if (Math.Abs(Math.Abs(off) - arc.Arc.Radius) > Tolerance || Math.Abs(across) > Tolerance)
                    throw Unsupported($"curve {arcId} is not tangent to curve {legId}");
                List<(int Node, double Coefficient)> terms = [(Radius(arc), -Math.Sign(off))];
                foreach (int axis in new[] { a, b }.Where(axis => way[axis] != 0))
                    terms.AddRange([(Slot(arc, end, axis), way[axis]), (Centre(arc, axis), -way[axis])]);
                _equations.Add(new(terms, null, 1, 0, arcId, false));
            }
            HoldRightAngles(slopes);
            // Only locked angles of guide sketches are read, at the slope drawn: a label may only keep the angle it was saved with.
            // Two lines whose sides are aligned stay on one line only while both keep their slopes (KeepCollinear).
            var aligned = records.Referrers.Where(r => r.Field == "CurveElemDriver.std::pair< ElementId, SideAlignment >.first")
                .SelectMany(r => new[] { r.RecordId, r.TargetId }).ToHashSet();
            if (readGuides)
                foreach (int line in slopes.Keys.Where(_leaning.Contains).ToList())
                    // The family a loaded one is placed in may ask where the plane under a guide goes, which no form here tells: only
                    // a guide on a plane that follows nothing is read there, or one that follows what the path of a hook follows, which
                    // carries both along.
                    slopes[line] = slopes[line] is { IsWeak: false, SlopeParameter: null } firm
                        && !(loaded && records.SketchPlanes.TryGetValue(_lines[line].SketchId, out var plane) && plane.Host != null
                            && !(_hookLegs.Count > 0 && _hookLegs.All(leg => records.SketchPlanes.TryGetValue(_lines[leg].SketchId, out var legPlane)
                                && legPlane.Host == plane.Host)))
                        ? firm with { IsWeak = true, IsGuide = true, MustHold = aligned.Contains(line) }
                        : throw Unrecognized($"AngularDim {Text(slopes[line].Source)}");
            // A side a dimension measures to across its direction is measured as drawn: a weak slope that yields to the places of
            // its ends may do so only where it still holds, or the type is refused.
            foreach (int line in _measuredAcross.Select(measured => measured.Line)
                         .Concat(Angles.Select(angle => InstanceAngle(angle)?.Line.Id ?? 0)).Where(slopes.ContainsKey))
                slopes[line] = slopes[line] with { MustHold = true };
            // An end on a line with a slope is on that line: as far across it as its first end is, in the proportion of its slope.
            foreach (var (line, end, on) in _onSlanted)
            {
                if (!slopes.TryGetValue(on.Id, out var held) || held.Terms.Count != 4) throw Unsupported($"join of curve {line.Id}");
                // The terms of a slope are the run along one axis and across the other, at the ends of the line it is of.
                int across = Enumerable.Range(0, 3).First(axis => Slot(on, 1, axis) == held.Terms[0].Node);
                int run = Enumerable.Range(0, 3).First(axis => Slot(on, 1, axis) == held.Terms[2].Node);
                _equations.Add(new([(Slot(line, end, across), 1), (Slot(on, 0, across), -1),
                    (Slot(line, end, run), held.Terms[2].Coefficient), (Slot(on, 0, run), held.Terms[3].Coefficient)],
                    null, 1, 0, line.Id, held.IsWeak));
            }
            _heldSlopes.UnionWith(slopes.Keys);
            _firmSlopes.UnionWith(slopes.Where(slope => !slope.Value.IsWeak || slope.Value.MustHold).Select(slope => slope.Key));
            _equations.AddRange(slopes.Values);
        }

        /// <summary>Two straight sides that a tangent join holds, drawn on one line, run on along it: where one keeps a slope, the
        /// other takes the same, and neither may give it up.</summary>
        private void JoinStraightSides(Dictionary<int, Equation> slopes)
        {
            foreach (var join in records.Constraints)
            {
                if (join.Tangent is not { } t || t.FirstEnd is not (0 or 1) || t.SecondEnd is not (0 or 1)
                    || !_lines.TryGetValue(t.FirstLineId, out var one) || !_lines.TryGetValue(t.SecondLineId, out var two)
                    || !one.IsStraight || !two.IsStraight || one.SketchId != join.SketchId || two.SketchId != join.SketchId
                    || !_slanted.Contains(one.Id) || !_slanted.Contains(two.Id) || !RunsOn(one, t.FirstEnd, two, t.SecondEnd))
                    continue;
                if (!slopes.ContainsKey(one.Id)) (one, two) = (two, one);
                // A side that has a slope of its own keeps it: nothing shows that the two agree in every type.
                if (!slopes.TryGetValue(one.Id, out var held) || slopes.ContainsKey(two.Id)) continue;
                slopes[one.Id] = held with { MustHold = true };
                slopes[two.Id] = held with { MustHold = true, Terms = [.. held.Terms.Select(term => (Moved(term.Node), term.Coefficient))] };
                if (held.SlopeParameter != null) _turningSlopes.Add(two.Id);
                _straightJoins.UnionWith([(one.Id, two.Id), (two.Id, one.Id)]);

                int Moved(int node)
                {
                    for (int end = 0; end < 2; end++)
                        for (int axis = 0; axis < 3; axis++)
                            if (Slot(one, end, axis) == node) return Slot(two, end, axis);
                    throw new InvalidOperationException();
                }
            }
        }

        // Whether the two ends are one point and the lines lie on one line, each to its own side of it.
        private static bool RunsOn(FamilySketchLine one, int oneEnd, FamilySketchLine two, int twoEnd)
        {
            var (at, far) = oneEnd == 0 ? (one.Start, one.End) : (one.End, one.Start);
            var (meet, other) = twoEnd == 0 ? (two.Start, two.End) : (two.End, two.Start);
            double[] a = [.. Enumerable.Range(0, 3).Select(i => far[i] - at[i])];
            double[] b = [.. Enumerable.Range(0, 3).Select(i => other[i] - meet[i])];
            double[] cross = [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
            return Enumerable.Range(0, 3).All(i => Math.Abs(at[i] - meet[i]) <= Tolerance) && a.Zip(b, (x, y) => x * y).Sum() < 0
                && Math.Sqrt(cross.Sum(c => c * c)) <= Tolerance * Math.Sqrt(a.Sum(c => c * c) * b.Sum(c => c * c));
        }

        /// <summary>The unit vector along <paramref name="along"/>, turned to run the way <paramref name="line"/> is drawn.</summary>
        private static double[] Oriented(double[] along, FamilySketchLine line)
        {
            double size = Math.Sqrt(along.Sum(component => component * component));
            double way = Enumerable.Range(0, 3).Sum(axis => along[axis] * (line.End[axis] - line.Start[axis])) < 0 ? -1 : 1;
            return [.. along.Select(component => way * component / size)];
        }

        /// <summary>An unlabelled angle between two lines of a sketch that stands across an axis, one slanted, turns one from the
        /// other by the angle, the way the file draws them turned. Where one slanted line holds its direction and the other is slanted
        /// too, the other is held at the angle to it, with one relation to a line, as weak as the weaker of the angle and the line it
        /// comes from. Where both hold theirs (a slanted line held, and a line along an axis or a plane across one, count as held) the
        /// angle only agrees with them, or it is no angle read. Where the angle is locked, a type that turns either line is
        /// refused. An angle between two lines of which none holds its direction stays unread: it turns one from the other and
        /// places neither. An angle of flags not checked against Revit may only agree.</summary>
        private void PropagateSlopes(Dictionary<int, Equation> slopes, Dictionary<int, double[]> directions)
        {
            var pending = Angles.Where(angle => angle.ParameterId == -1 && !angle.Driven && !_slopeAngles.Contains(angle)
                && (IsReadAngle(angle) || FamilyRules.IsCheckedAngleFlags(angle.Flags)
                    && angle.SegmentFlags is FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag)
                && angle.References is [{ GeometryTag: 0, SubTag: -1 } first, { GeometryTag: 0, SubTag: -1 } second]
                && first.ElementId != second.ElementId && (_slanted.Contains(first.ElementId) || _slanted.Contains(second.ElementId))).ToList();
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var angle in pending.ToList())
                {
                    var (first, second) = (angle.References[0], angle.References[1]);
                    var slant = _lines[_slanted.Contains(first.ElementId) ? first.ElementId : second.ElementId];
                    if (LineSketchNormal(slant.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal) continue;
                    var (held, other) = (Heading(first, slant.SketchId, normal, directions), Heading(second, slant.SketchId, normal, directions));
                    if (held == null && other == null) continue;
                    if (held != null && other != null)
                    {
                        if (!(Math.Abs(Math.Abs(Turn(held, other, normal)) - Math.Min(angle.Value, Math.PI - angle.Value)) <= Tolerance)) continue;
                    }
                    else
                    {
                        // A flag that was not checked against Revit holds nothing, and a line held only by a plane or a line along an
                        // axis is what the first pass reads.
                        var (from, to) = held != null ? (first, second) : (second, first);
                        if (!IsReadAngle(angle) || !_slanted.Contains(from.ElementId) || !_slanted.Contains(to.ElementId)
                            || _lines[to.ElementId].SketchId != slant.SketchId && !_hookLegs.Contains(to.ElementId)) continue;
                        var (heldLine, line) = (_lines[from.ElementId], _lines[to.ElementId]);
                        // A line whose slope a label gives turns with the label, so an angle to another line cannot hold it at the
                        // direction the file draws; the angle stays unread.
                        if (_turningSlopes.Contains(line.Id)) continue;
                        if (Turned(held ?? other!, heldLine, line, angle.Value, normal) is not { } turned) continue;
                        bool weak = slopes[heldLine.Id].IsWeak || angle.SegmentFlags == FamilyRules.UnlockedSegmentFlag;
                        int a = (normal + 1) % 3, b = (normal + 2) % 3;
                        int across = Math.Abs(turned[a]) >= Math.Abs(turned[b]) ? a : b, run = a + b - across;
                        bool guide = readGuides && _leaning.Contains(line.Id);
                        // Two sides of a guide sketch at one angle get the same slope to the last bit only as the same ratio of the
                        // same two axes, on the grid the first is on.
                        if (guide) (across, run) = slopes[heldLine.Id].Terms[2].Node == Slot(heldLine, 1, a) ? (a, b) : (b, a);
                        double ratio = turned[run] / turned[across];
                        if (guide) ratio = Math.Round(ratio * DirectionGrid) / DirectionGrid;
                        slopes[line.Id] = new([(Slot(line, 1, run), 1), (Slot(line, 0, run), -1), (Slot(line, 1, across), -ratio),
                            (Slot(line, 0, across), ratio)], null, 1, 0, angle.Id, weak, IsSlope: true);
                        directions.Add(line.Id, turned);
                    }
                    // No relation turns one line with another, so a locked angle stays only where each of its lines keeps its
                    // slope: a slope of a line it joins may yield only where it still holds.
                    if (angle.SegmentFlags == FamilyRules.LockedSegmentFlag)
                        foreach (var reference in angle.References)
                            if (slopes.TryGetValue(reference.ElementId, out var kept))
                                slopes[reference.ElementId] = kept with { MustHold = true };
                    _slopeAngles.Add(angle);
                    pending.Remove(angle);
                    changed = true;
                }
            }
        }

        /// <summary>The direction a reference keeps in a sketch square to axis <paramref name="normal"/>: that of a slanted line that
        /// holds one, the axis of a line along one, or the axis a plane across another axis of the sketch cuts it along; else null.</summary>
        private double[]? Heading(FamilyReference reference, int sketch, int normal, Dictionary<int, double[]> directions)
        {
            if (directions.TryGetValue(reference.ElementId, out var held)) return _lines[reference.ElementId].SketchId == sketch ? held : null;
            int? along = _planes.TryGetValue(reference.ElementId, out var plane)
                ? AxisOf(plane.Normal) is int across && across != normal ? 3 - normal - across : null
                : _lines.TryGetValue(reference.ElementId, out var line) && line.SketchId == sketch
                    && Direction(line) is int axis && axis != normal ? axis : null;
            if (along is not int unit) return null;
            double[] heading = new double[3];
            heading[unit] = 1;
            return heading;
        }

        /// <summary>The turn from the line along <paramref name="from"/> to the line along <paramref name="to"/> in a sketch square to
        /// axis <paramref name="normal"/>, in (-pi/2, pi/2]: of two lines, not two rays, a half turn is none.</summary>
        private static double Turn(double[] from, double[] to, int normal)
        {
            int a = (normal + 1) % 3, b = (normal + 2) % 3;
            double turn = Math.Atan2(from[a] * to[b] - from[b] * to[a], from[a] * to[a] + from[b] * to[b]);
            return turn > Math.PI / 2 ? turn - Math.PI : turn <= -Math.PI / 2 ? turn + Math.PI : turn;
        }

        /// <summary>A right angle the sketch holds between two slanted lines of a profile holds each of them at the direction the
        /// file draws it in, as one slope: a type turns neither (it moves them as they are), and one that cannot keep that is refused
        /// as inconsistent. A line whose slope a label gives turns with it, so such a right angle is not read. Where nothing else holds
        /// the direction of either line, both may turn together: the types compared with Revit only move such lines as they are, so
        /// a type that gives one another length is refused.</summary>
        private void HoldRightAngles(Dictionary<int, Equation> slopes)
        {
            var given = slopes.Where(slope => !slope.Value.IsWeak).Select(slope => slope.Key).ToHashSet();
            foreach (var constraint in records.Constraints.Where(c => c.ClassName == PerpendicularJoin && c.CurveId != null && c.OtherCurveId != null))
            {
                var pair = new[] { constraint.CurveId!.Value, constraint.OtherCurveId!.Value };
                if (!pair.All(id => _lines.TryGetValue(id, out var line) && line.SketchId == constraint.SketchId && _slanted.Contains(id)
                        && !_turningSlopes.Contains(id) && LineSketchNormal(line.SketchId) is { } sketchNormal && AxisOf(sketchNormal) != null))
                    continue;
                bool turnable = !pair.Any(given.Contains);
                foreach (int id in pair)
                {
                    var line = _lines[id];
                    int normal = AxisOf(LineSketchNormal(line.SketchId)!)!.Value, a = (normal + 1) % 3, b = (normal + 2) % 3;
                    // The run along the axis it runs more along is the one the other is held against.
                    var (run, across) = Math.Abs(line.End[a] - line.Start[a]) >= Math.Abs(line.End[b] - line.Start[b]) ? (a, b) : (b, a);
                    if (turnable && !_keys.ContainsKey(("rightrun", id)))
                    {
                        int length = Keyed(("rightrun", id), line.End[run] - line.Start[run], constraint.SketchId);
                        _equations.Add(new([(length, 1), (Slot(line, 1, run), -1), (Slot(line, 0, run), 1)], null, 1, 0, constraint.SketchId, false));
                        _stays.Add(([length], constraint.SketchId, false));
                    }
                    if (slopes.ContainsKey(id)) continue;
                    double slope = Math.Round((line.End[across] - line.Start[across]) / (line.End[run] - line.Start[run]) * DirectionGrid) / DirectionGrid;
                    slopes[id] = new([(Slot(line, 1, across), 1), (Slot(line, 0, across), -1), (Slot(line, 1, run), -slope), (Slot(line, 0, run), slope)],
                        null, 1, 0, constraint.SketchId, false, IsSlope: true);
                }
            }
        }

        /// <summary>The direction the angle <paramref name="angle"/> (between the lines) gives <paramref name="to"/>, turned from the
        /// direction <paramref name="held"/> of <paramref name="from"/>, the way the file draws it turned and by the angle, which
        /// is the one the file draws, measured from either side; null when it is not.</summary>
        private static double[]? Turned(double[] held, FamilySketchLine from, FamilySketchLine to, double angle, int normal)
        {
            int a = (normal + 1) % 3, b = (normal + 2) % 3;
            double drawn = Turn(Oriented([.. Enumerable.Range(0, 3).Select(axis => from.End[axis] - from.Start[axis])], from),
                Oriented([.. Enumerable.Range(0, 3).Select(axis => to.End[axis] - to.Start[axis])], to), normal);
            double measured = Math.Min(angle, Math.PI - angle);
            if (!(Math.Abs(Math.Abs(drawn) - measured) <= Tolerance)) return null;
            double turn = Math.Sign(drawn) * measured, cos = Math.Cos(turn), sin = Math.Sin(turn);
            double[] result = new double[3];
            (result[a], result[b]) = (cos * held[a] - sin * held[b], sin * held[a] + cos * held[b]);
            return Oriented(result, to);
        }
        // The corners that a join the reader made leaves to the sketch to close: the slots of the two ends across the profile.
        private readonly List<(int First0, int First1, int Second0, int Second1)> _meetings = [];

        // Joins of curves that are not straight lines along an axis add nothing: what such a curve would hold stays free,
        // unless the curve is an arc of a profile, which holds its ends where they join.
        private void Join()
        {
            foreach (var joint in records.Joints)
            {
                if (!_lines.TryGetValue(joint.LineId, out var line) || !_lines.TryGetValue(joint.OtherLineId, out var other)
                    || _apartLines.Contains(line.Id) || _inertLines.Contains(line.Id))
                    continue;
                // A join the reader made holds nothing: the ends are where the relations of the sketch place them, and meet or not.
                if (records.MadeJoints.Contains(joint) && joint.End is 0 or 1 && joint.OtherEnd is 0 or 1)
                {
                    _meetings.Add((Slot(line, joint.End, 0), Slot(line, joint.End, 1), Slot(other, joint.OtherEnd, 0), Slot(other, joint.OtherEnd, 1)));
                    continue;
                }
                if (_profileArcs.Contains(line.Id) || _profileArcs.Contains(other.Id))
                {
                    // An end on a curve or a join that is not between ends leaves the arc's end somewhere this does not know.
                    if (joint.End is not (0 or 1) || joint.OtherEnd is not (0 or 1))
                        throw Unsupported($"join of curve {line.Id}");
                    for (int axis = 0; axis < 3; axis++)
                        Merge(Slot(line, joint.End, axis), Slot(other, joint.OtherEnd, axis), line.Id);
                    continue;
                }
                if (_ownLegs.Contains(line.Id) || _ownLegs.Contains(other.Id) || _pointed.ContainsKey(line.Id) || _pointed.ContainsKey(other.Id))
                {
                    // The ends of a leg along no axis that no arc rounds are where the legs it joins end.
                    if (joint.End is not (0 or 1) || joint.OtherEnd is not (0 or 1)) throw Unsupported($"join of curve {line.Id}");
                    for (int axis = 0; axis < 3; axis++)
                        Merge(Slot(line, joint.End, axis), Slot(other, joint.OtherEnd, axis), line.Id);
                    continue;
                }
                if (_collinear.ContainsValue(line.Id) || _collinear.ContainsValue(other.Id))
                {
                    // The ends of the line a slanted leg lies on are where the lines it joins end.
                    if (joint.End is not (0 or 1) || joint.OtherEnd is not (0 or 1)) throw Unsupported($"join of curve {line.Id}");
                    for (int axis = 0; axis < 3; axis++)
                        Merge(Slot(line, joint.End, axis), Slot(other, joint.OtherEnd, axis), line.Id);
                    continue;
                }
                if (_slanted.Contains(line.Id) || _slanted.Contains(other.Id))
                {
                    // An end of a leaning reference line that lies on a line along an axis has the coordinates of that line across it.
                    if (_leaning.Contains(line.Id) && joint.End is 0 or 1 && joint.OtherEnd == -1 && !_slanted.Contains(other.Id)
                        && Direction(other) is int onAxis)
                    {
                        for (int axis = 0; axis < 3; axis++)
                            if (axis != onAxis) Merge(Slot(line, joint.End, axis), Slot(other, -1, axis), line.Id);
                        continue;
                    }
                    // An end of a leaning reference line on another one is on the line it keeps the slope of (see RelateSlopes).
                    if (_leaning.Contains(line.Id) && _leaning.Contains(other.Id) && joint.End is 0 or 1 && joint.OtherEnd == -1)
                    {
                        _onSlanted.Add((line, joint.End, other));
                        continue;
                    }
                    // The ends of a slanted line are the places its neighbours put them.
                    if (joint.End is not (0 or 1) || joint.OtherEnd is not (0 or 1)) throw Unsupported($"join of curve {line.Id}");
                    for (int axis = 0; axis < 3; axis++)
                        Merge(Slot(line, joint.End, axis), Slot(other, joint.OtherEnd, axis), line.Id);
                    continue;
                }
                if (Direction(line) == null || Direction(other) is not int along) continue;
                if (joint.End is not (0 or 1) || joint.OtherEnd is not (-1 or 0 or 1))
                    throw Unrecognized($"join of curve {line.Id}");
                for (int axis = 0; axis < 3; axis++)
                    if (joint.OtherEnd >= 0 || axis != along)
                        Merge(Slot(line, joint.End, axis), Slot(other, joint.OtherEnd, axis), line.Id);
            }
        }

        /// <summary>The sketches of reference lines that stay where they are in every type: no parameter drives them, and the
        /// dimensions of their lines are none with a label and reach only planes that stay where they are (a level, a pinned
        /// plane, a centre plane) and lines of such sketches. Such a line is where the file has it, and a form or an instance
        /// that stands on a plane through it stands as far from it as it stood; what the sketch holds of it moves nothing.</summary>
        private void FindApart()
        {
            var profiles = FormSketches();
            var held = records.Associations.Select(a => a.ElementId).ToHashSet();
            // The label of an angle holds it at the angle the file has (HoldAngles), so only the label of a length moves a line.
            var measured = records.Dimensions.Select(d => (d.References, Moves: d.ParameterIds.Any(parameter => parameter != -1)))
                .Concat(Angles.Select(angle => (angle.References, Moves: false))).ToList();
            var sketches = measured.SelectMany(m => m.References).Select(r => r.ElementId)
                .Where(id => _lines.TryGetValue(id, out var line) && line.SketchId > 0 && !profiles.Contains(line.SketchId))
                .Select(id => _lines[id].SketchId).ToHashSet();
            // An alignment connects measured sketches but does not itself measure an otherwise unused arc.
            foreach (var alignment in records.ArcAlignments)
                measured.Add(([alignment.First, alignment.Second], false));
            sketches.ExceptWith(held);
            // A parameter that shows or hides a line of a sketch that only follows the path changes no form (as in CheckAssociations).
            bool OnlyShown(int id) => !records.LinesAreShape && records.Associations.Where(a => a.ElementId == id)
                .All(a => (BuiltInParameter)a.ElementPropertyId == BuiltInParameter.IS_VISIBLE_PARAM);
            sketches.ExceptWith(_lines.Values.Where(line => held.Contains(line.Id) && !(OnlyShown(line.Id) && Drawing(line.SketchId)))
                .Select(line => line.SketchId));
            bool Apart(FamilyReference reference) => _lines.TryGetValue(reference.ElementId, out var line) && sketches.Contains(line.SketchId);
            var drawings = sketches.Where(Drawing).ToHashSet();
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var (references, _) in measured.Where(m => m.References.Any(Apart)
                    && (m.Moves || !m.References.All(reference => Apart(reference) || Stays(reference.ElementId)))))
                    foreach (var reference in references.Where(Apart).Where(reference => !drawings.Contains(_lines[reference.ElementId].SketchId)))
                        changed |= sketches.Remove(_lines[reference.ElementId].SketchId);
            }
            _apartSketches = sketches;
            _drawingSketches = drawings;
            _drawingLines = _lines.Values.Where(line => drawings.Contains(line.SketchId)).Select(line => line.Id).ToHashSet();
            _apartLines = _lines.Values.Where(line => sketches.Contains(line.SketchId)).Select(line => line.Id).ToHashSet();
        }

        // An unlabelled dimension between the members of arrays no type shows places nothing that is drawn.
        private bool OnlySpacesUnseen(FamilyDimensionRecord dimension) =>
            dimension.References.Count > 0 && dimension.ParameterIds.All(parameter => parameter == -1)
            && dimension.References.All(reference => _unseenGroups.Contains(reference.ElementId));

        /// <summary>A locked alignment of a reference line to a face of a form no type draws places only that line: the line is
        /// younger than the form, which therefore stays (<see cref="FamilyStay"/>), no other relation places the line along the
        /// axis of the alignment or joins it to another, and nothing but dimensions refers to it.</summary>
        private bool OnlyFollowsHidden(FamilyDimensionRecord dimension)
        {
            if (!dimension.IsAlignment || dimension.References is not [var one, var other] || AxisOf(dimension.Axis) is not int axis) return false;
            var (line, face) = _lines.ContainsKey(one.ElementId) ? (one, other) : (other, one);
            if (line is not { GeometryTag: 0, SubTag: -1 } || face.SubTag != -1 || IsDrawn(face.ElementId)
                || !_lines.TryGetValue(line.ElementId, out var drawn) || FormSketches().Contains(drawn.SketchId)
                || !IsYounger(line.ElementId, face.ElementId)) return false;
            int id = line.ElementId;
            bool Names(IEnumerable<FamilyReference> references) => references.Any(reference => reference.ElementId == id);
            return records.Dimensions.All(d => d.Id == dimension.Id || !Names(d.References) || AxisOf(d.Axis) is int along && along != axis)
                && !Angles.Any(angle => Names(angle.References))
                && !records.ArcAlignments.Any(alignment => Names([alignment.First, alignment.Second]))
                && !records.Joints.Any(joint => joint.LineId == id || joint.OtherLineId == id)
                && !records.Associations.Any(association => association.ElementId == id || association.ElementId == drawn.SketchId)
                && records.Referrers.Where(r => r.TargetId == id && r.RecordId != id)
                    .All(r => r.ClassName is "LinearDimString" or "Alignment" or "PostedWarningElem" or "VarSketch");
        }

        /// <summary>Whether the sketch is a drawing that follows the model: every line of it is younger than everything its
        /// dimensions name outside it, so the older element stays (<see cref="FamilyStay"/>) and the drawing gives way to a label,
        /// and nothing but its own curves, such dimensions and the plane it is drawn on refers to it. A label there only moves
        /// the drawing, which holds nothing of the shape.</summary>
        private bool Drawing(int sketch)
        {
            // Only a sketch of arcs held tangent or with a point on an arc is taken, which no rule read before: the guide sketches of
            // straight lines are solved and checked as they were. So is one that follows the arc of a path (Follows).
            if (!records.Constraints.Any(c => c.SketchId == sketch && c.ClassName is TangentJoin or PointOnArc) && !Follows(sketch)) return false;
            var lines = _lines.Values.Where(line => line.SketchId == sketch).Select(line => line.Id).ToHashSet();
            int first = lines.Min();
            bool Own(int id) => lines.Contains(id);
            var forms = FormSketches();
            // What a form is drawn from is placed by relations, not the other way round: only planes and reference lines are older.
            // That the relations place them without the drawing is checked when all of them are read (CheckDrawings).
            return Naming(sketch).All(references => references.Where(r => !Own(r.ElementId)).All(r => IsYounger(first, r.ElementId)
                    && !(_lines.TryGetValue(r.ElementId, out var outside) && forms.Contains(outside.SketchId)
                        // but the arc a sketch follows is the form's own, which holds its circle and its angle.
                        && !(Follows(sketch) && _radialTurns.Any(turn => turn.Arc.Id == r.ElementId)))))
                && records.Referrers.Where(r => (Own(r.TargetId) || r.TargetId == sketch) && !Own(r.RecordId) && r.RecordId != sketch)
                    .All(r => r.ClassName is "LinearDimString" or "Alignment" or "AngularDim" or "RadialDim" or "PostedWarningElem"
                        || r.ClassName == "ArcAlignment" && Follows(sketch) || r.Field == "SketchPlane.m_userId"
                        || r.Field == "SketchMembership.GroupMembership.m_groupId");
        }

        /// <summary>A sketch of plain arcs, one of which is aligned to the arc that is the whole path of a turn about two radius
        /// lines (<see cref="RadialTurn"/>): the path holds its angle and its circle, and the sketch only follows it.</summary>
        private bool Follows(int sketch)
        {
            var lines = _lines.Values.Where(line => line.SketchId == sketch).Select(line => line.Id).ToHashSet();
            return lines.Count > 0 && lines.All(id => _lines[id] is { Arc: not null, CircleId: null })
                && records.ArcAlignments.Any(alignment => alignment is { First: { GeometryTag: 0, SubTag: -1 }, Second: { GeometryTag: 0, SubTag: -1 } }
                    && (lines.Contains(alignment.First.ElementId) && _radialTurns.Any(turn => turn.Arc.Id == alignment.Second.ElementId)
                        || lines.Contains(alignment.Second.ElementId) && _radialTurns.Any(turn => turn.Arc.Id == alignment.First.ElementId)));
        }

        // The references of each dimension, angle and alignment of arcs that names a line of the sketch.
        private IEnumerable<IReadOnlyList<FamilyReference>> Naming(int sketch) => records.Dimensions.Select(d => d.References)
            .Concat(Angles.Select(a => a.References))
            .Concat(records.ArcAlignments.Select(a => (IReadOnlyList<FamilyReference>)[a.First, a.Second]))
            .Where(references => references.Any(r => _lines.TryGetValue(r.ElementId, out var line) && line.SketchId == sketch));

        // A line has no place of its own along the normal of its sketch: it is where the sketch plane is, and a plane that follows
        // something no label may move is the only one that keeps it where the file has it.
        private bool StandsOnMovingSketchPlane(FamilyReference host, int axis) =>
            host.GeometryTag == 0 && _lines.TryGetValue(host.ElementId, out var line) && LineSketchNormal(line.SketchId) is { } normal
            && AxisOf(normal) == axis && records.SketchPlanes.TryGetValue(line.SketchId, out var plane)
            && plane.Host is { } followed && !Stays(followed.ElementId);

        private bool Stays(int id) => _planes.TryGetValue(id, out var plane) && plane.Stays;

        // What refers to a line apart, or to its sketch: the lines and sketches of the same kind, the plane drawn through the
        // line, the dimensions skipped for it, and an angle that measures only such lines and planes that stay.
        private bool IsApartReferrer(FamilyReferrer referrer) =>
            _apartLines.Contains(referrer.RecordId) || _apartSketches.Contains(referrer.RecordId)
            || referrer.ClassName is "SketchPlane" or "Alignment" or "LinearDimString"
            // A warning that two lines overlap is a note of the file, which moves nothing.
            || referrer.ClassName == "PostedWarningElem" && _drawingLines.Contains(referrer.TargetId)
            || referrer.ClassName == "ArcAlignment" && _relatedAlignments.Contains(referrer.RecordId)
                && (_drawingLines.Contains(referrer.TargetId) ? Follows(_lines[referrer.TargetId].SketchId)
                    : _drawingSketches.Contains(referrer.TargetId) && Follows(referrer.TargetId))
            || referrer.ClassName == "AngularDim" && EverySegment(referrer.RecordId, AngleApart)
            || referrer.ClassName == "RadialDim" && (_drawingLines.Contains(referrer.TargetId) || _drawingSketches.Contains(referrer.TargetId) || Alone(referrer.TargetId));

        // What may refer to a line no relation reads: its own sketch and lines, the plane it is drawn on or one that nothing stands on,
        // and what was checked to hold nothing the model keeps.
        private bool IsInertReferrer(FamilyReferrer referrer) => _inertLines.Contains(referrer.RecordId) || _inertSketches.Contains(referrer.RecordId)
            || _inertRecords.Contains(referrer.RecordId) || referrer.ClassName == "SketchPlane" && !IsStoodOn(referrer.TargetId)
            // A connector on a line of a sketch that places nothing carries a radius and an angle that move no form.
            || referrer.ClassName == "ConnectorElem" && _lines.TryGetValue(referrer.TargetId, out var connected) && _pressSketches.Contains(connected.SketchId)
            || referrer.ClassName == "PostedWarningElem" || IsIdleConnector(referrer);

        // A connector on a line only follows it, as long as no relation or form names it (two connectors are linked to each other).
        private bool IsIdleConnector(FamilyReferrer referrer) => referrer.ClassName == "ConnectorElem"
            && records.Referrers.All(other => other.TargetId != referrer.RecordId || other.ClassName == "ConnectorElem");

        // A radius changes the size of what it measures, and what stands on that or is held to it would change with it: only
        // a sketch that nothing touches but its own curves, the dimensions among them and the planes that stay, and the sketch
        // plane it is drawn on may be resized.
        private bool Alone(int target)
        {
            int sketch = _apartSketches.Contains(target) ? target : _lines[target].SketchId;
            var lines = _lines.Values.Where(line => line.SketchId == sketch).Select(line => line.Id).ToHashSet();
            var own = records.Dimensions.Where(d => d.References.All(r => lines.Contains(r.ElementId) || Stays(r.ElementId)))
                .Select(d => d.Id)
                .Concat((records.RadialDimensions ?? []).Where(r => lines.Contains(r.Arc.ElementId)).Select(r => r.Id))
                .Concat(lines).Append(sketch).ToHashSet();
            return records.Referrers.Where(r => r.TargetId == sketch || lines.Contains(r.TargetId))
                .All(r => own.Contains(r.RecordId) || r.Field == "SketchPlane.m_userId");
        }

        // An angle that measures a line apart to what stays (the fixed point of FindApart has dropped the sketches of the others).
        private bool AngleApart(FamilyAngularDimension angle) =>
            angle.References.Any(reference => _apartLines.Contains(reference.ElementId))
            && (angle.References.Any(reference => _drawingLines.Contains(reference.ElementId))
                || angle.References.All(reference => _apartLines.Contains(reference.ElementId) || Stays(reference.ElementId)));

        /// <summary>Reference planes across no axis whose direction no type turns: each is held by a locked, unlabelled angle to a
        /// plane that stays or to another such plane, at the angle the file draws, and no other angle names it. The angles are no
        /// relations of the model: nothing moves a plane they hold.</summary>
        private void FindFixedPlanes()
        {
            bool Fixed(int id) => Stays(id) || _fixedPlanes.Contains(id);
            var held = Angles.Where(angle => angle.ParameterId == -1 && !angle.Driven && IsReadAngle(angle)
                && angle.SegmentFlags == FamilyRules.LockedSegmentFlag
                && angle.References is [{ GeometryTag: 0, SubTag: -1 } first, { GeometryTag: 0, SubTag: -1 } second]
                && _planes.TryGetValue(first.ElementId, out var one) && _planes.TryGetValue(second.ElementId, out var other)
                && one.Normal.Length == 3 && other.Normal.Length == 3 && one.Origin.Length == 3 && other.Origin.Length == 3
                && Math.Abs(Math.Acos(Math.Min(1, Math.Abs(Enumerable.Range(0, 3).Sum(axis => one.Normal[axis] * other.Normal[axis])
                    / Math.Sqrt(one.Normal.Sum(c => c * c) * other.Normal.Sum(c => c * c)))))
                    - Math.Min(angle.Value, Math.PI - angle.Value)) <= Tolerance).ToList();
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var angle in held)
                {
                    int a = angle.References[0].ElementId, b = angle.References[1].ElementId;
                    if (Fixed(a) != Fixed(b)) grew |= _fixedPlanes.Add(Fixed(a) ? b : a);
                }
            }
            // A plane that another angle (a label, a lock to something else) names may be turned by it.
            _fixedPlanes.RemoveWhere(id => Angles.Any(angle => angle.References.Any(reference => reference.ElementId == id) && !held.Contains(angle)));
            _planeAngles.UnionWith(held.Where(angle => angle.References.All(reference => Fixed(reference.ElementId))));
        }

        // The instances that stand along a leg a label turns, and how they turn (FindElbowLegs).
        private readonly Dictionary<int, FamilyLegTurn> _legs = [];

        /// <summary>A leg of a bend: a reference line of a sketch of its own, with a marker line square to it at its far end, that
        /// starts where two planes that stay cross, is as long as a label says and leans from a plane by another label, and an
        /// instance that stands on it, flush with the line and with the marker. The instance stands at the length of the leg less
        /// the saved distance to the marker, along the leg, and turns with it. The leg and the marker place nothing else: the
        /// alignments, the labelled length and the two angles are the relations of the instance, which the model reads here
        /// (<see cref="FamilyEquation.TrigParameterId"/>, <see cref="FamilyLegTurn"/>). The side the leg leans to is the one the
        /// angle was drawn on, which the stored rays of the angle show. Anything else that names the lines or the instance leaves
        /// the sketch to the other rules.</summary>
        private void FindElbowLegs()
        {
            var profiles = FormSketches();
            foreach (var sketch in _lines.Values.Where(line => line.SketchId > 0 && !profiles.Contains(line.SketchId)
                    && !_apartSketches.Contains(line.SketchId)).GroupBy(line => line.SketchId).Where(group => group.Count() == 2).ToList())
                ElbowLeg(sketch.Key, [.. sketch]);
        }

        private void ElbowLeg(int sketch, List<FamilySketchLine> lines)
        {
            bool Joined(FamilySketchLine from, FamilySketchLine to) => records.Joints.Any(j =>
                j.LineId == from.Id && j.End == 1 && j.OtherLineId == to.Id && j.OtherEnd == 0
                || j.LineId == to.Id && j.End == 0 && j.OtherLineId == from.Id && j.OtherEnd == 1);
            var (a, b) = Joined(lines[0], lines[1]) ? (lines[0], lines[1]) : (lines[1], lines[0]);
            if (!Joined(a, b) || lines.Any(line => !line.IsStraight || line.IsRevolutionAxis || line.Arc != null || line.Ellipse != null)) return;
            double[] Along(FamilySketchLine line) => [.. Enumerable.Range(0, 3).Select(axis => line.End[axis] - line.Start[axis])];
            double Norm(double[] v) => Math.Sqrt(v.Sum(c => c * c));
            double Dot(double[] v, double[] w) => Enumerable.Range(0, 3).Sum(i => v[i] * w[i]);
            double length = Norm(Along(a));
            if (!(length > Tolerance) || a.End.Zip(b.Start).Any(pair => Math.Abs(pair.First - pair.Second) > Tolerance)) return;
            double[] d = [.. Along(a).Select(c => c / length)];
            // The marker is square to the leg, and both lie in one plane across an axis.
            if (Math.Abs(Dot(d, Along(b))) > Tolerance * Norm(Along(b)) || !(Norm(Along(b)) > Tolerance)) return;
            int? flat = Enumerable.Range(0, 3).Where(axis => new[] { a.Start, a.End, b.End }.All(point => Math.Abs(point[axis] - a.Start[axis]) <= Tolerance))
                .Select(axis => (int?)axis).FirstOrDefault();
            if (flat is not int k) return;
            var constraints = records.Constraints.Where(c => c.SketchId == sketch).ToList();
            if (constraints.Any(c => c.ClassName is not ("VarSketchPPConstrObj" or "VarSketchDistConstrObj"))
                || constraints.Any(c => c.ClassName == "VarSketchDistConstrObj" && !(c.CurveId == b.Id && c.Distance is double held && Math.Abs(held - Norm(Along(b))) <= Tolerance)))
                return;

            var ids = new HashSet<int> { a.Id, b.Id };
            var named = records.Dimensions.Where(dimension => dimension.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
            var namedAngles = Angles.Where(angle => angle.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
            bool Locked(FamilyDimensionRecord dimension) => dimension is { IsAlignment: true, SegmentFlags: [FamilyRules.LockedSegmentFlag], ParameterIds: [-1] }
                && dimension.SegmentValues is [var gap] && Math.Abs(gap) <= Tolerance && dimension.DrivenSegments.Count == 0;
            // The two planes the start of the leg is aligned to, locked: across the other two axes, so the start is where they cross.
            // The default reference, of a relation that names the leg twice, is no whole plane.
            var starts = named.Where(dimension => Locked(dimension) && dimension.References.Count == 2
                && dimension.References.Contains(new(a.Id, 0, 0))).ToList();
            var planes = starts.Select(dimension => dimension.References.SingleOrDefault(reference => reference.ElementId != a.Id)).ToList();
            if (starts.Count != 2 || planes.Any(plane => plane is not { GeometryTag: 0, SubTag: -1 } || !_planes.TryGetValue(plane.ElementId, out var held)
                    || !held.Stays || AxisOf(held.Normal) is not int axis || axis == k
                    || !(Math.Abs(held.Origin[axis] - a.Start[axis]) <= Tolerance))
                || planes.Select(plane => AxisOf(_planes[plane.ElementId].Normal)).Distinct().Count() != 2)
                return;
            // The length of the leg, by a label, and nothing else measures it.
            var lengthDimensions = named.Where(dimension => !dimension.IsAlignment && dimension.References.Count == 2
                && dimension.References.All(reference => reference.ElementId == a.Id) && dimension.References.Contains(new(a.Id, 0, 0))
                && dimension.References.Contains(new(a.Id, 0, 1))).ToList();
            if (lengthDimensions is not [{ ParameterIds: [var lengthLabel], SegmentValues: [var drawn], DrivenSegments.Count: 0 } measuring]
                || lengthLabel == -1 || Math.Abs(drawn - length) > Tolerance || !FamilyRules.IsKnownDimensionFlags(false, measuring.Flags)) return;
            // The two alignments of one instance: its plane to the leg, its other plane to the marker.
            var flush = named.Where(dimension => Locked(dimension) && !starts.Contains(dimension) && dimension.References.Count == 2).ToList();
            if (flush.Count != 2 || named.Count != 5) return;
            (FamilyInstanceRecord Instance, int Tag)? Standing(FamilyDimensionRecord dimension, int line)
            {
                var on = dimension.References.FirstOrDefault(reference => reference.ElementId == line);
                var other = dimension.References.FirstOrDefault(reference => reference.ElementId != line);
                return other is { SubTag: -1 } && on is { GeometryTag: 0, SubTag: -1 } && _instances.TryGetValue(other.ElementId, out var found)
                    ? (found, other.GeometryTag) : null;
            }
            var onLeg = flush.Select(dimension => Standing(dimension, a.Id)).FirstOrDefault(found => found != null);
            var onMarker = flush.Select(dimension => Standing(dimension, b.Id)).FirstOrDefault(found => found != null);
            if (onLeg is not { } legPlane || onMarker is not { } markerPlane || legPlane.Instance != markerPlane.Instance) return;
            var instance = legPlane.Instance;
            if (!instance.Shown || instance.HostId > 0 || instance.DrawsNothing || instance.Pinned || _stands.ContainsKey(instance.Id)
                || !_symbols.TryGetValue(instance.SymbolId, out var symbol)
                || !symbol.Planes.TryGetValue(legPlane.Tag, out var legLocal) || !symbol.Planes.TryGetValue(markerPlane.Tag, out var markerLocal)
                || records.Arrays?.Any(array => array.Groups.Contains(instance.Id)) == true
                || records.CutForms.Values.Any(cutters => cutters.Contains(instance.Id))
                // Another instance that stands on the instance or the lines would stay where it is when they turn.
                || _instances.Values.Any(other => other.Id != instance.Id && (ids.Contains(other.HostId) || ids.Contains(other.Host?.ElementId ?? 0)
                    || other.HostId == instance.Id || other.Host?.ElementId == instance.Id))) return;
            // Where the planes of the instance lie in the file, and that they hold the leg and the marker as the alignments say.
            double[] Turned(double[] vector) => [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(column => vector[column] * instance.Basis[column][row]))];
            double Position(FamilyLocalPlane plane) => Dot(Turned(plane.Normal), instance.Origin) + Dot(plane.Normal, plane.Origin);
            double[] legNormal = Turned(legLocal.Normal), markerNormal = Turned(markerLocal.Normal);
            if (!(Math.Abs(Norm(legNormal) - 1) <= Tolerance) || !(Math.Abs(Norm(markerNormal) - 1) <= Tolerance)
                || Math.Abs(Dot(legNormal, a.Start) - Position(legLocal)) > Tolerance || Math.Abs(Dot(legNormal, a.End) - Position(legLocal)) > Tolerance
                || Math.Abs(Math.Abs(Dot(markerNormal, d)) - 1) > Tolerance || Math.Abs(Dot(markerNormal, b.Start) - Position(markerLocal)) > Tolerance)
                return;
            // The instance stands on the leg: its origin is on the line, so it moves along it.
            double[] fromStart = [.. Enumerable.Range(0, 3).Select(axis => instance.Origin[axis] - a.Start[axis])];
            double run = Dot(fromStart, d);
            if (Norm([.. fromStart.Select((c, axis) => c - run * d[axis])]) > Tolerance) return;
            double back = length - run;

            // The angles: from a plane that stays to the leg, and from that plane to the plane of the instance; one label, both as drawn.
            var angles = namedAngles.Where(angle => angle.ParameterId != -1 && !angle.Driven && IsReadAngle(angle)).ToList();
            var toLeg = angles.Where(angle => angle.References.Count == 2 && angle.References.Contains(new(a.Id, 0, -1))).ToList();
            // The marker is square to the leg by a locked angle of its own, which the marker needs and nothing else does.
            var square = namedAngles.Where(angle => angle.ParameterId == -1 && !angle.Driven && IsReadAngle(angle) && angle.References.Count == 2
                && angle.References.Contains(new(a.Id, 0, -1)) && angle.References.Contains(new(b.Id, 0, -1))
                && Math.Abs(angle.Value - Math.PI / 2) <= Tolerance).ToList();
            if (namedAngles.Count != 2 || toLeg.Count != 1 || square.Count != 1) return;
            var drawnAngle = toLeg[0];
            var planeOf = drawnAngle.References.SingleOrDefault(reference => reference.ElementId != a.Id);
            if (planeOf is not { GeometryTag: 0, SubTag: -1 } || !_planes.TryGetValue(planeOf.ElementId, out var angled) || !angled.Stays
                || AxisOf(angled.Normal) is not int angledAxis || angledAxis == k || drawnAngle.Rays is not { Count: 2 } rays) return;
            var turning = Angles.Where(angle => angle != drawnAngle && angle.References.Any(reference => reference.ElementId == instance.Id)).ToList();
            if (turning is not [{ Driven: false, ParameterId: var same } followed] || same != drawnAngle.ParameterId
                || Math.Abs(followed.Value - drawnAngle.Value) > Tolerance || !IsReadAngle(followed)
                || !followed.References.Contains(new(planeOf.ElementId, 0, -1)) || !followed.References.Contains(new(instance.Id, legPlane.Tag, -1))
                || records.Dimensions.Any(dimension => !named.Contains(dimension) && dimension.References.Any(reference => reference.ElementId == instance.Id)
                    && !flush.Contains(dimension))) return;
            // The sector the angle is drawn in: the stored points are on the two sides of it, from the corner at the start of the leg.
            double[][] sides = [.. rays.Select(point => point.Zip(a.Start, (at, from) => at - from).ToArray())];
            if (sides.Any(side => side.Length != 3 || !(Norm(side) > Tolerance)) || Math.Abs(Norm(sides[0]) - Norm(sides[1])) > Tolerance * Norm(sides[0])) return;
            double[] first = [.. sides[0].Select(c => c / Norm(sides[0]))], second = [.. sides[1].Select(c => c / Norm(sides[1]))];
            // The side on the leg is the one along it; the other lies in the plane.
            bool swapped = Norm([.. second.Zip(d, (x, y) => x - y)]) > Tolerance;
            double[] planeSide = swapped ? second : first, legSide = swapped ? first : second;
            double[] planeNormal = _planes[planeOf.ElementId].Normal;
            double cosine = Dot(planeSide, legSide);
            if (Norm([.. legSide.Zip(d, (x, y) => x - y)]) > Tolerance || Math.Abs(Dot(planeSide, planeNormal)) > Tolerance * Norm(planeNormal)
                || Math.Abs(cosine - Math.Cos(drawnAngle.Value)) > Tolerance || !(Math.Abs(Math.Sin(drawnAngle.Value)) > 1e-3)) return;
            // The angle of the instance is drawn between the same two sides, or their opposites (the vertical angle turns alike); on
            // the leg's other side it would turn the instance the other way from the leg when the label changes.
            double[] Side(double[] point) { double[] v = [.. point.Zip(a.Start, (at, from) => at - from)]; return v.Length == 3 && Norm(v) > Tolerance ? [.. v.Select(c => c / Norm(v))] : []; }
            bool Near(double[] x, double[] y, int sign) => x.Length == 3 && Norm([.. x.Zip(y, (p, q) => p - sign * q)]) <= Tolerance;
            if (followed.Rays is not { Count: 2 } followRays || Side(followRays[0]) is var s0 && Side(followRays[1]) is var s1
                && !new[] { 1, -1 }.Any(sign => Near(s0, planeSide, sign) && Near(s1, d, sign) || Near(s1, planeSide, sign) && Near(s0, d, sign))) return;
            double sine = Math.Sin(drawnAngle.Value);
            double[] across = [.. legSide.Zip(planeSide, (x, y) => (x - cosine * y) / sine)];
            if (AxisOf(planeSide) is not int u || AxisOf(across) is not int v || u == v || u == k || v == k) return;
            int su = Math.Sign(planeSide[u]), sv = Math.Sign(across[v]);
            // The start of the leg is where the two planes cross, whatever a type gives their places.
            int Start(int axis) => Resolve(planes.Single(plane => AxisOf(_planes[plane.ElementId].Normal) == axis), axis, starts[0].Id);
            if (!planes.Any(plane => AxisOf(_planes[plane.ElementId].Normal) == u) || !planes.Any(plane => AxisOf(_planes[plane.ElementId].Normal) == v)) return;

            // The plane on the leg has its normal in the plane of the sketch, as the angle that turns it with the leg needs; nothing is
            // taken from the sketch before the instance is known to be held.
            if (AxisOf(legNormal) is not int legAxis || legAxis == k || AxisOf(markerNormal) is not int markerAxis) return;
            _apartSketches.Add(sketch);
            _apartLines.UnionWith(ids);
            _freeAngles.Add(drawnAngle);
            _freeAngles.Add(square[0]);
            _freeAngles.Add(followed);
            // What the loaded family gives the two planes is held as saved, and calculated for each type where it can be
            // (FamilyHeldPlaces): the plane on the leg must stay on it, and the far plane gives the length of the instance along it.
            double MarkerDistance(FamilyLocalPlane plane) => Dot(plane.Normal, plane.Origin);
            HeldNode(instance, legPlane.Tag, legAxis, legNormal[legAxis] * MarkerDistance(legLocal), $"leg plane of instance {instance.Id}");
            int onLegEquation = _equations.Count - 1;
            HeldNode(instance, markerPlane.Tag, markerAxis, markerNormal[markerAxis] * MarkerDistance(markerLocal), $"leg end of instance {instance.Id}");
            int onMarkerEquation = _equations.Count - 1;
            int alongU = _equations.Count;
            _equations.Add(new([(OriginNode(instance, u), su), (Start(u), -su)], lengthLabel, 1, -back, instance.Id, false,
                TrigParameter: drawnAngle.ParameterId));
            _equations.Add(new([(OriginNode(instance, v), sv), (Start(v), -sv)], lengthLabel, 1, -back, instance.Id, false,
                TrigParameter: drawnAngle.ParameterId, TrigSine: true));
            _legs.Add(instance.Id, new(drawnAngle.ParameterId, drawnAngle.Value, u, v, su * sv, lengthLabel, back,
                onLegEquation, onMarkerEquation, Math.Sign(d[markerAxis]), [alongU, alongU + 1]));
        }

        // The legs a label turns about their start by its angle to a stub (FindOutletLegs), each with its stub, and the dimensions
        // of such a sketch, which the model reads there.
        private readonly Dictionary<int, int> _outletLegs = [];
        private readonly List<(long Angle, long Length)> _outletLabels = [];
        private readonly HashSet<int> _outletRead = [];
        // The instances that stand on the start cap of such a leg, with the leg, the end of it the cap is at, and the normal axis
        // of its plane; whether the legs have been read (until then the work plane of an instance is looked at no further).
        private readonly Dictionary<int, (FamilySketchLine Leg, int End, int Normal, FamilySweepRecord Sweep)> _outletCuffs = [];
        private bool _outletLegsFound;

        /// <summary>A sketch of two straight lines: a leg and a short stub that starts where the leg does. The start is where two
        /// planes across the two axes of the sketch cross (locked alignments), the stub is held at one slope to a plane by a locked,
        /// unlabelled angle and at a length by a constraint, so it keeps the direction the file draws it in, and the leg is as long as a
        /// label says and turns about its start by a label that is its angle to the stub: it runs from the start along the stub turned
        /// by that angle, the way the file draws it, and a type gives the label any value between nothing and a half turn. The stored
        /// sides of the angle must be the two rays from the start, and the saved leg must be what these relations give. If the leg is
        /// the one leg of the path of a sweep, the model reads these relations: the leg ends in the two places the angle and the length
        /// give (<see cref="FamilyEquation.TrigParameterId"/>). If no form stands on them, they place nothing the model keeps and are
        /// read as no relations. Anything else that names the leg or the stub leaves the sketch to the other rules.</summary>
        private void FindOutletLegs()
        {
            var forms = FormSketches();
            foreach (var sketch in _lines.Values.Where(line => line.SketchId > 0 && !_apartSketches.Contains(line.SketchId) && !_inertSketches.Contains(line.SketchId))
                         .GroupBy(line => line.SketchId).Where(group => group.Count() == 2).ToList())
                OutletSketch(sketch.Key, [.. sketch], forms);
        }

        private void OutletSketch(int sketch, List<FamilySketchLine> lines, HashSet<int> forms)
        {
            var sweep = _sweeps.Values.FirstOrDefault(form => form.PathSketchId == sketch);
            // A sketch of a form that is no sweep path is the outline of that form.
            if (lines.Any(line => !line.IsStraight || line.Arc != null || line.Ellipse != null || line.IsRevolutionAxis)
                || forms.Contains(sketch) && sweep == null || LineSketchNormal(sketch) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal) return;
            var constraints = records.Constraints.Where(c => c.SketchId == sketch).ToList();
            if (constraints.Count != 2 || constraints.Count(c => c.ClassName == "VarSketchPPConstrObj") != 1
                || constraints.Single(c => c.ClassName != "VarSketchPPConstrObj") is not { ClassName: "VarSketchDistConstrObj", CurveId: int stubId, Distance: double stubHeld }
                || lines.SingleOrDefault(line => line.Id == stubId) is not { } stub) return;
            var leg = lines.Single(line => line.Id != stub.Id);
            if (sweep != null && (sweep.Path.Count != 1 || sweep.Path[0].LineId != leg.Id)) return;
            int u = (normal + 1) % 3, v = (normal + 2) % 3;
            // The two lines start at one point, and no other join holds them. Either endpoint may record the join.
            var ids = new HashSet<int> { leg.Id, stub.Id };
            var joins = records.Joints.Where(j => ids.Contains(j.LineId) || ids.Contains(j.OtherLineId))
                .Select(j => (j.LineId, j.End).CompareTo((j.OtherLineId, j.OtherEnd)) <= 0
                    ? j : new FamilySketchJoint(j.OtherLineId, j.OtherEnd, j.LineId, j.End))
                .Distinct().ToList();
            if (joins is not [{ End: 0 or 1, OtherEnd: 0 or 1 } join]
                || join.LineId != Math.Min(leg.Id, stub.Id) || join.OtherLineId != Math.Max(leg.Id, stub.Id)) return;
            var (p, q) = join.LineId == leg.Id ? (join.End, join.OtherEnd) : (join.OtherEnd, join.End);
            double[] pivot = p == 0 ? leg.Start : leg.End, far = p == 0 ? leg.End : leg.Start;
            double[] tip = q == 0 ? stub.End : stub.Start;
            if ((q == 0 ? stub.Start : stub.End).Zip(pivot).Any(pair => Math.Abs(pair.First - pair.Second) > Tolerance)) return;
            double[] Run(double[] from, double[] to) => [.. Enumerable.Range(0, 3).Select(axis => to[axis] - from[axis])];
            double Norm(double[] vector) => Math.Sqrt(vector.Sum(c => c * c));
            var (legRun, stubRun) = (Run(pivot, far), Run(pivot, tip));
            double legLength = Norm(legRun), stubLength = Norm(stubRun);
            if (!(legLength > Tolerance && stubLength > Tolerance) || Math.Abs(legRun[normal]) > Tolerance || Math.Abs(stubRun[normal]) > Tolerance
                || !(Math.Abs(stubHeld - stubLength) <= Tolerance)) return;
            double[] legDirection = [.. legRun.Select(c => c / legLength)], stubDirection = [.. stubRun.Select(c => c / stubLength)];

            var named = records.Dimensions.Where(dimension => dimension.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
            // The start: two locked alignments of it to planes across the two axes of the sketch.
            var starts = new List<(FamilyDimensionRecord Dimension, FamilyReference Plane, int Axis)>();
            foreach (var dimension in named.Where(dimension => dimension.IsAlignment))
            {
                if (!dimension.HasKnownFlags || dimension is not { SegmentFlags: [FamilyRules.LockedSegmentFlag], ParameterIds: [-1], References.Count: 2, DrivenSegments.Count: 0 }
                    || !(dimension.SegmentValues is [var gap] && Math.Abs(gap) <= Tolerance))
                    return;
                var at = dimension.References[0];
                var plane = dimension.References[1];
                if (ids.Contains(plane.ElementId)) (at, plane) = (plane, at);
                if (!ids.Contains(at.ElementId) || ids.Contains(plane.ElementId)
                    || at.GeometryTag != 0 || at.SubTag != (at.ElementId == leg.Id ? p : q) || plane is not { GeometryTag: 0, SubTag: -1 }
                    || !_planes.TryGetValue(plane.ElementId, out var datum) || datum.Origin.Length != 3 || AxisOf(datum.Normal) is not int axis || axis == normal
                    || !(Math.Abs(datum.Origin[axis] - pivot[axis]) <= Tolerance))
                    return;
                starts.Add((dimension, plane, axis));
            }
            if (starts.Count != 2 || starts[0].Axis == starts[1].Axis) return;
            // The length of the leg, by a label, from one end to the other.
            var lengths = named.Where(dimension => !dimension.IsAlignment).ToList();
            if (lengths is not [{ ParameterIds: [var lengthLabel], SegmentValues: [var drawn], DrivenSegments.Count: 0, References.Count: 2 } measuring]
                || lengthLabel == -1 || Math.Abs(drawn - legLength) > Tolerance || !FamilyRules.IsKnownDimensionFlags(false, measuring.Flags)
                || !KnownSegments(measuring)
                || !measuring.References.Contains(new(leg.Id, 0, 0)) || !measuring.References.Contains(new(leg.Id, 0, 1))) return;
            // The two angles: the stub to a plane, locked and unlabelled, and the leg to the stub, by a label.
            var namedAngles = Angles.Where(angle => angle.References.Any(reference => ids.Contains(reference.ElementId))).ToList();
            var turning = namedAngles.Where(angle => angle.References.Contains(new(leg.Id, 0, -1))).ToList();
            var holding = namedAngles.Where(angle => !turning.Contains(angle)).ToList();
            if (turning is not [{ ParameterId: not -1, Driven: false } labelled] || holding is not [var locked]
                || !IsReadAngle(labelled) || !labelled.References.Contains(new(stub.Id, 0, -1)) || labelled.References.Count != 2
                || locked.ParameterId != -1 || locked.Driven || !IsReadAngle(locked) || locked.SegmentFlags != FamilyRules.LockedSegmentFlag
                || locked.References.Count != 2) return;
            var witness = locked.References[0];
            var held = locked.References[1];
            if (held.ElementId == stub.Id) (witness, held) = (held, witness);
            if (witness != new FamilyReference(stub.Id, 0, -1) || held.ElementId == stub.Id
                || held is not { GeometryTag: 0, SubTag: -1 } || !_planes.TryGetValue(held.ElementId, out var across) || AxisOf(across.Normal) is not int heldAxis
                || heldAxis == normal || Angles.Count(angle => angle.References.Any(reference => reference.ElementId == held.ElementId)) != 1) return;

            if (sweep == null)
            {
                // What names the lines, the sketch or their dimensions besides themselves: the sketch plane no form stands on, and a
                // connector nothing but connectors name. Nothing else follows them: they only follow the planes.
                var own = named.Select(dimension => dimension.Id).Concat(namedAngles.Select(angle => angle.Id)).Concat(ids).Append(sketch).ToHashSet();
                if (records.Referrers.Any(r => (ids.Contains(r.TargetId) || r.TargetId == sketch) && !own.Contains(r.RecordId) && r.RecordId != r.TargetId
                        && !(r.ClassName == "SketchPlane" && !IsStoodOn(r.TargetId) && !IsStoodOn(sketch) || IsIdleConnector(r))))
                    return;
                _inertLines.UnionWith(ids);
                _inertSketches.Add(sketch);
                _inertRecords.UnionWith(own);
                return;
            }
            // The leg is the stub turned by the label, from the stub towards the leg as the file draws it, and the rays of the angle
            // are the two sides from the start. The label is no reflex angle: it is the angle between the two sides.
            if (!(labelled.Value > Tolerance && labelled.Value < Math.PI - Tolerance) || labelled.Rays is not { Count: 2 } rays
                || !(Math.Abs(Math.Asin(Math.Min(1, Math.Abs(stubDirection[heldAxis]))) - Math.Min(locked.Value, Math.PI - locked.Value)) <= Tolerance)) return;
            double cross = stubDirection[u] * legDirection[v] - stubDirection[v] * legDirection[u], cosine = stubDirection[u] * legDirection[u] + stubDirection[v] * legDirection[v];
            int side = Math.Sign(cross);
            if (side == 0 || !(Math.Abs(cross - side * Math.Sin(labelled.Value)) <= Tolerance) || !(Math.Abs(cosine - Math.Cos(labelled.Value)) <= Tolerance)) return;
            double[][] sides = [.. rays.Select(point => Run(pivot, point))];
            if (sides.Any(ray => !(Norm(ray) > Tolerance))) return;
            double[][] units = [.. sides.Select(ray => ray.Select(c => c / Norm(ray)).ToArray())];
            bool Same(double[] x, double[] y) => Norm([.. x.Zip(y, (a, b) => a - b)]) <= Tolerance;
            if (!(Same(units[0], stubDirection) && Same(units[1], legDirection) || Same(units[1], stubDirection) && Same(units[0], legDirection))) return;

            // The sweep stands on the path, and nothing else names the leg, the stub or the edges of the sweep.
            var shape = _shapes[sweep.Id];
            var standing = records.Instances?.Where(instance => instance.Host?.ElementId == sweep.Id).ToList() ?? [];
            if (sweep.Closed || sweep.Loaded != null || sweep.MaxSegment > 0 || LeanOf(sweep.Id) != 0 || shape.Turn != null || shape.Steps.Count != 1
                || !shape.Slants[0] || !shape.Own.Contains(0) || records.EdgeCopies.Values.Any(copy => ids.Contains(copy.SourceLine))
                || records.SweepEdges.Values.Any(edge => edge.Sweep == sweep.Id)
                || _instances.Values.Any(instance => ids.Contains(instance.Host?.ElementId ?? 0))) return;
            // What stands on the sweep is the cuff on its start cap, which turns with the leg, and nothing else.
            var path = sweep.Path[0];
            if (path.Reversed != (p == 1) || !standing.All(instance => OutletCuff(instance, sweep, pivot, legDirection, normal))
                || HostReferences().Any(host => host.Reference.ElementId == sweep.Id && !standing.Any(instance => instance.Id == host.Source))
                || records.SketchPlanes.Where(plane => plane.Value.Host?.ElementId == sweep.Id).Any(plane => !standing.Any(instance => instance.HostId == plane.Key))
                || records.Texts.Any(text => text.Host?.ElementId == sweep.Id)
                || records.Connectors?.Values.Any(connector => connector.Host == sweep.Id) == true) return;

            // The model: the start is where the planes cross, and the far end is the start plus the length along the stub turned by the
            // label: the cosine and the sine of it times the length are two numbers of their own, which the file does not keep.
            _outletLegs.Add(leg.Id, stub.Id);
            _outletRead.UnionWith(named.Select(dimension => dimension.Id));
            _outletLabels.Add((labelled.ParameterId, lengthLabel));
            _freeAngles.UnionWith(namedAngles);
            foreach (var (dimension, plane, axis) in starts)
                _equations.Add(new([(Slot(leg, p, axis), 1), (Resolve(plane, axis, dimension.Id), -1)], null, 1, 0, dimension.Id, false));
            int along = Keyed(("outlet run", leg.Id), legLength * cosine, labelled.Id);
            int beside = Keyed(("outlet side", leg.Id), legLength * Math.Sin(labelled.Value), labelled.Id);
            // They are lengths: what ties them ties the places along one axis of the sketch to none along the other.
            _nodes[along].Length = _nodes[beside].Length = true;
            _equations.Add(new([(along, 1)], lengthLabel, 1, 0, measuring.Id, false, TrigParameter: labelled.ParameterId));
            _equations.Add(new([(beside, 1)], lengthLabel, 1, 0, measuring.Id, false, TrigParameter: labelled.ParameterId, TrigSine: true));
            // The far end is the start plus (the stub times the cosine, and the stub turned a quarter, to the side the file draws the
            // angle on, times the sine) times the length.
            _equations.Add(new([(Slot(leg, 1 - p, u), 1), (Slot(leg, p, u), -1), (along, -stubDirection[u]), (beside, side * stubDirection[v])], null, 1, 0, labelled.Id, false));
            _equations.Add(new([(Slot(leg, 1 - p, v), 1), (Slot(leg, p, v), -1), (along, -stubDirection[v]), (beside, -side * stubDirection[u])], null, 1, 0, labelled.Id, false));
            // The cuff turns about the normal of the plane of the leg by the change of the label, the way the leg turns.
            foreach (var instance in standing)
            {
                _outletCuffs.Add(instance.Id, (leg, p, normal, sweep));
                _spins.Add(instance.Id, new FamilyAngleTurn(labelled.ParameterId, labelled.Value, u, v, side) { Directed = true });
            }
        }

        // Whether the instance stands on the start cap of the sweep, square to the leg, at the start of it, with the leg for its third
        // axis and the normal of the plane of the leg for its second: the stand that turns with the leg about that normal.
        private bool OutletCuff(FamilyInstanceRecord instance, FamilySweepRecord sweep, double[] start, double[] direction, int normal)
        {
            double Dot(double[] a, double[] b) => a.Zip(b, (x, y) => x * y).Sum();
            if (!instance.Shown || instance.HostId <= 0 || instance.Host is not { SubTag: -1 } host || sweep.EndFaces?.TryGetValue(host.GeometryTag, out bool atEnd) != true || atEnd
                || instance.HostNormal is not { Length: 3 } hostNormal || !(Math.Abs(Math.Abs(Dot(hostNormal, direction)) / Math.Sqrt(Dot(hostNormal, hostNormal)) - 1) <= Tolerance)
                || instance.Origin.Length != 3 || instance.Origin.Zip(start).Any(pair => Math.Abs(pair.First - pair.Second) > Tolerance)
                || instance.Basis.Length != 3 || instance.Basis.Any(column => column.Length != 3)
                || !(Math.Abs(Dot(instance.Basis[2], direction) - 1) <= Tolerance) || !(Math.Abs(Math.Abs(instance.Basis[1][normal]) - 1) <= Tolerance))
                return false;
            // Nothing else holds it: no dimension or angle measures to it.
            return !records.Dimensions.Any(dimension => dimension.References.Any(reference => reference.ElementId == instance.Id))
                && !Angles.Any(angle => angle.References.Any(reference => reference.ElementId == instance.Id))
                && !_arrayGroups.Values.Any(member => member.Instance.Id == instance.Id) && !_radialGroups.Values.Any(member => member.Instance.Id == instance.Id);
        }

        /// <summary>The line apart stays as the file has it, and so does its angle.</summary>
        private void HoldAngles()
        {
            // A label an angle of a following sketch shares with the angle of the path it follows is held by that angle already.
            bool Shared(FamilyAngularDimension angle) => angle.ParameterId != -1 && !angle.Driven
                && angle.References.All(reference => _drawingLines.Contains(reference.ElementId) && Follows(_lines[reference.ElementId].SketchId))
                && _turnAngles.Any(turn => turn.ParameterId == angle.ParameterId && Math.Abs(turn.Value - angle.Value) <= Tolerance);
            foreach (var angle in Angles.Where(angle => AngleApart(angle) && !_freeAngles.Contains(angle) && !Shared(angle)))
                HoldAngle(angle);
        }

        // A segment of an angle whose flags are known: nothing else of an angle may be dropped.
        private static bool IsReadAngle(FamilyAngularDimension angle) => FamilyRules.IsKnownDimensionFlags(false, angle.Flags)
            && angle.SegmentFlags is FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag;

        /// <summary>A reference line of a sketch of its own with an end that nothing holds but a length from its other end,
        /// turned by a labelled angle to a plane across an axis, and that nothing stands on or is measured to as a whole. The
        /// length and the angle place that end and nothing else, whatever a type gives them: they are no relations of the
        /// model.</summary>
        private void FindFreeEnds()
        {
            // A reference line may lie in the sketch of a path, beside the curves of the path that it is no part of.
            var paths = _sweeps.Values.Select(sweep => sweep.PathSketchId).ToHashSet();
            var profiles = FormSketches().Where(sketch => !paths.Contains(sketch)).Concat(_extrusions.Values.Select(e => e.SketchId))
                .Concat(_revolutions.Values.Select(r => r.SketchId)).Concat(_sweeps.Values.Select(s => s.ProfileSketchId))
                .Concat(_rings.Values.Select(ring => ring.Sweep.PathSketchId)).ToHashSet();
            var pathLines = _sweeps.Values.SelectMany(PathCurves).Select(curve => curve.Id).ToHashSet();
            foreach (var line in _lines.Values)
            {
                int id = line.Id;
                if (pathLines.Contains(id)) continue;
                var angles = Angles.Where(angle => angle.References.Any(r => r.ElementId == id)).ToList();
                // The end of the line may be joined to another line of its sketch, which places that end; the constraints of the
                // sketch are then those that join curves and keep other lines horizontal or vertical (a join of an end to the middle
                // of a line places that line's end, not this one's, but is refused: the line is then no reference line alone).
                var joins = records.Joints.Where(j => j.LineId == id || j.OtherLineId == id).ToList();
                var joined = joins.Select(j => j.LineId == id ? j.End : j.OtherEnd).ToHashSet();
                var joinedTo = joins.Select(j => j.LineId == id ? j.OtherLineId : j.LineId).ToHashSet();
                if (!angles.Any(angle => angle.ParameterId != -1 && !angle.Driven) || !line.IsStraight || line.IsRevolutionAxis
                    || line.SketchId <= 0 || profiles.Contains(line.SketchId)
                    || records.Constraints.Any(c => c.SketchId == line.SketchId && c.ClassName != "VarSketchDistConstrObj"
                        && !(c.ClassName == "VarSketchPPConstrObj" || c.ClassName == "VarSketchHorVerConstrObj" && c.CurveId != id))
                    || joins.Any(j => !(j.End is 0 or 1 && j.OtherEnd is 0 or 1) || !_lines.TryGetValue(j.LineId == id ? j.OtherLineId : j.LineId, out var neighbour)
                        || neighbour.SketchId != line.SketchId || !neighbour.IsStraight)
                    || records.Associations.Any(a => a.ElementId == id || a.ElementId == line.SketchId)
                    || !angles.All(angle => IsReadAngle(angle) && angle.References.Count == 2 && angle.References.All(r =>
                        r.ElementId == id ? r is { GeometryTag: 0, SubTag: -1 }
                        : _planes.TryGetValue(r.ElementId, out var plane) && AxisOf(plane.Normal) != null))
                    || records.Referrers.Any(r => r.TargetId == id && r.RecordId != id && r.RecordId != line.SketchId
                        && !(r.ClassName == "CurveElem" && joinedTo.Contains(r.RecordId))
                        && r.ClassName is not ("AngularDim" or "LinearDimString" or "Alignment" or "ConnectorElem")))
                    continue;
                var measured = records.Dimensions.Where(d => d.References.Any(r => r.ElementId == id)).ToList();
                if (measured.Any(d => d.References.Any(r => r.ElementId == id && r is not { GeometryTag: 0, SubTag: 0 or 1 })))
                    continue;
                var free = new[] { 0, 1 }.Where(end => !joined.Contains(end) && measured.Where(d => d.References.Contains(new(id, 0, end)))
                    .All(d => !d.IsAlignment && d.References.All(r => r.ElementId == id))).ToList();
                if (free.Count == 0) continue;
                _freeEnds.UnionWith(free.Select(end => (id, end)));
                _freeAngles.UnionWith(angles);
            }
        }

        /// <summary>Angles of slanted reference lines to planes that stay, that restrict nothing: one after another, each is met
        /// by a coordinate of its line that no dimension holds and no angle still left needs. Nothing but dimensions refers to
        /// such lines, so whatever a type gives the rest, they can be drawn at their angles, and move nothing.</summary>
        private void FindLooseAngles()
        {
            var profiles = FormSketches();
            var lines = _lines.Values.GroupBy(line => line.SketchId)
                .Where(sketch => sketch.Key > 0 && !profiles.Contains(sketch.Key) && StandsAlone(sketch.Key, [.. sketch]))
                .SelectMany(sketch => sketch).ToDictionary(line => line.Id);

            // The coordinates of ends that are one: where two lines join, and across a line along an axis.
            var parents = new Dictionary<(int Line, int End, int Axis), (int, int, int)>();
            (int, int, int) One((int Line, int End, int Axis) key)
            {
                while (parents.TryGetValue(key, out var parent)) key = parent;
                return key;
            }
            void Unite((int, int, int) first, (int, int, int) second)
            {
                if (One(first) != One(second)) parents[One(first)] = One(second);
            }
            foreach (var joint in records.Joints.Where(j => lines.ContainsKey(j.LineId)))
                for (int axis = 0; axis < 3; axis++)
                    Unite((joint.LineId, joint.End, axis), (joint.OtherLineId, joint.OtherEnd, axis));
            foreach (var line in lines.Values)
                if (Direction(line) is int along)
                    for (int axis = 0; axis < 3; axis++)
                        if (axis != along) Unite((line.Id, 0, axis), (line.Id, 1, axis));

            // The angle of a slanted line to a plane that stays, as the file draws the two.
            bool Measures(FamilyAngularDimension angle, [NotNullWhen(true)] out FamilySketchLine? slanted)
            {
                slanted = null;
                if (!IsReadAngle(angle) || angle.References is not [var first, var second]) return false;
                var (reference, other) = lines.ContainsKey(first.ElementId) ? (first, second) : (second, first);
                if (reference is not { GeometryTag: 0, SubTag: -1 } || !lines.TryGetValue(reference.ElementId, out var line)
                    || Direction(line) != null || !Stays(other.ElementId)
                    || !_planes.TryGetValue(other.ElementId, out var plane) || AxisOf(plane.Normal) is not int normal) return false;
                double[] run = [.. Enumerable.Range(0, 3).Select(axis => line.End[axis] - line.Start[axis])];
                double drawn = Math.Asin(Math.Min(1, Math.Abs(run[normal]) / Math.Sqrt(run.Sum(v => v * v))));
                if (!(Math.Abs(Math.Acos(Math.Min(1, Math.Abs(Math.Cos(angle.Value)))) - drawn) <= Tolerance)) return false;
                slanted = line;
                return true;
            }

            var held = new HashSet<(int, int, int)>();
            void Hold(int line, IEnumerable<int> ends, IEnumerable<int> axes)
            {
                foreach (int end in ends)
                    foreach (int axis in axes)
                        held.Add(One((line, end, axis)));
            }
            foreach (var dimension in records.Dimensions)
                foreach (var reference in dimension.References.Where(r => lines.ContainsKey(r.ElementId)))
                    Hold(reference.ElementId, reference is { GeometryTag: 0, SubTag: 0 or 1 } ? [reference.SubTag] : [0, 1],
                        reference.GeometryTag == 0 && AxisOf(dimension.Axis) is int along ? [along] : [0, 1, 2]);

            var left = new List<(FamilyAngularDimension Angle, List<(int, int, int)> Coordinates)>();
            foreach (var angle in Angles)
                if (Measures(angle, out var line))
                    left.Add((angle, [.. Enumerable.Range(0, 3)
                        .Where(axis => Math.Abs(line.End[axis] - line.Start[axis]) > Tolerance)
                        .SelectMany(axis => new[] { One((line.Id, 0, axis)), One((line.Id, 1, axis)) })]));
                // Any other angle of such a line holds it wherever it is.
                else
                    foreach (var reference in angle.References.Where(r => lines.ContainsKey(r.ElementId)))
                        Hold(reference.ElementId, [0, 1], [0, 1, 2]);

            while (left.FindIndex(segment => segment.Coordinates.Any(coordinate => !held.Contains(coordinate)
                && left.All(other => other.Angle == segment.Angle || !other.Coordinates.Contains(coordinate)))) is >= 0 and int met)
            {
                _freeAngles.Add(left[met].Angle);
                left.RemoveAt(met);
            }
        }

        // Whether the lines of a sketch are straight reference lines joined end to end that only dimensions refer to: no
        // constraint ties them otherwise, nothing is bound to them and nothing stands on them.
        private bool StandsAlone(int sketch, List<FamilySketchLine> lines)
        {
            var ids = lines.Select(line => line.Id).ToHashSet();
            return lines.All(line => line.IsStraight && !line.IsRevolutionAxis)
                && records.Constraints.All(c => c.SketchId != sketch
                    || c.ClassName is "VarSketchPPConstrObj" or "VarSketchHorVerConstrObj")
                && !records.Associations.Any(a => a.ElementId == sketch || ids.Contains(a.ElementId))
                && records.Joints.All(j => ids.Contains(j.LineId) == ids.Contains(j.OtherLineId)
                    && (!ids.Contains(j.LineId) || j.End is 0 or 1 && j.OtherEnd is 0 or 1))
                && records.Referrers.All(r => !ids.Contains(r.TargetId) || r.RecordId == sketch || ids.Contains(r.RecordId)
                    || r.ClassName is "AngularDim" or "LinearDimString" or "Alignment" or "ConnectorElem");
        }

        private bool OnFreeEnd(FamilyDimensionRecord dimension) =>
            dimension.References.Any(reference => _freeEnds.Contains((reference.ElementId, reference.SubTag)));

        /// <summary>The sketch of a reference line that no form uses stands across an axis (a sketch plane the file keeps), and a
        /// form's own sketch is read through <see cref="SketchNormal"/> alone.</summary>
        private double[]? ReferenceSketchNormal(int sketch) =>
            records.SketchPlanes.TryGetValue(sketch, out var plane) && !FormSketches().Contains(sketch) ? plane.Normal : null;

        private double[]? LineSketchNormal(int sketch) => SketchNormal(sketch) ?? ReferenceSketchNormal(sketch);

        /// <summary>Where a length along no axis measures a line of a sketch that no form uses and something moves, the lines that
        /// lean in the sketches of that kind are places their neighbours put, as a leaning side of a profile is: the sketches are
        /// solved with the rest (their lines keep the slopes the angles give them, their ends meet where the file joins them), so
        /// that a type that they do not hold is refused. Such a length is what makes a family read them at all, and on the second
        /// pass (<c>readGuides</c>) a locked angle of such a line: a family without either is read as it was, and so is every
        /// one of them that builds.</summary>
        private void FindLeaningReferenceLines(List<FamilyDimensionRecord> read)
        {
            var forms = FormSketches();
            bool Reads(int sketch) => sketch > 0 && !forms.Contains(sketch) && ReferenceSketchNormal(sketch) is { } normal && AxisOf(normal) != null;
            // A read angle that no other rule has taken (a free end, a loose angle, a line apart) between a plane and a line of such
            // a sketch needs the line in the model as well: it is the angle that stops the family otherwise (CheckReferrers).
            bool Turns(FamilyAngularDimension angle) => IsReadAngle(angle) && angle.SegmentFlags == FamilyRules.LockedSegmentFlag && !angle.Driven && !_freeAngles.Contains(angle) && !AngleApart(angle)
                && angle.References.Any(reference => _lines.TryGetValue(reference.ElementId, out var line) && !_apartLines.Contains(line.Id) && !_inertLines.Contains(line.Id)
                    && line.IsStraight && !line.IsRevolutionAxis && Reads(line.SketchId));
            if (!(readGuides && Angles.Any(Turns)) && !read.Any(dimension => !dimension.IsAlignment && AxisOf(dimension.Axis) == null && dimension.References.Any(reference =>
                    _lines.TryGetValue(reference.ElementId, out var line) && !_apartLines.Contains(line.Id) && !_inertLines.Contains(line.Id) && Reads(line.SketchId))))
                return;
            var freeLines = _freeEnds.Select(end => end.Line).ToHashSet();
            // A sketch that nothing outside it refers to but its sketch plane and a group of drawings that copies it (an array of
            // model lines) places no form and holds no relation: its lines are no part of the model.
            var sketchIds = _lines.Values.Where(line => line.SketchId > 0).Select(line => line.SketchId).ToHashSet();
            int SketchOf(int id) => _lines.TryGetValue(id, out var of) ? of.SketchId : sketchIds.Contains(id) ? id : 0;
            var touched = records.Referrers.Where(r => r.ClassName is not ("SketchPlane" or "ElementGroup")
                    && SketchOf(r.TargetId) is > 0 and var inside && SketchOf(r.RecordId) != inside)
                .Select(r => SketchOf(r.TargetId)).ToHashSet();
            foreach (var line in _lines.Values.Where(line => Reads(line.SketchId) && touched.Contains(line.SketchId) && !_apartLines.Contains(line.Id)
                         && !_inertLines.Contains(line.Id)
                         && !freeLines.Contains(line.Id) && !line.IsRevolutionAxis && line.Arc == null && line.Ellipse == null
                         && Slants(line, AxisOf(ReferenceSketchNormal(line.SketchId)!)!.Value)))
                if (_slanted.Add(line.Id)) _leaning.Add(line.Id);
        }

        /// <summary>A label of an angle (a parameter) can only have the angle of the file in a type, any other value turns a
        /// line, which the model does not follow. The solver holds the label to the stored angle, and refuses the type that
        /// has another.</summary>
        private void HoldAngle(FamilyAngularDimension angle)
        {
            if (!FamilyRules.IsKnownDimensionFlags(false, angle.Flags))
                throw Unrecognized($"flags {angle.Flags} of dimension {Text(angle.Id)}");
            if (angle.SegmentFlags is not (FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag))
                throw Unrecognized($"segments of dimension {Text(angle.Id)}");
            if (angle.ParameterId != -1 && !angle.Driven)
                _equations.Add(new([(Add(angle.Value, anchored: true), 1)], angle.ParameterId, 1, 0, angle.Id, false, true));
        }

        // A line that keeps its axis and a plane across an axis are only moved, never turned.
        private bool NeverTurns(int id) => _lines.TryGetValue(id, out var line) ? Direction(line) != null || _heldArcs.Contains(id)
            : _planes.TryGetValue(id, out var plane) && AxisOf(plane.Normal) != null;

        // An angle of the model between such things is the one of the file wherever they are moved: only its label is held.
        // Each of them must stay or be of the model, whose referrers are all checked: another angle could turn it otherwise.
        private bool HoldUnturned(FamilyAngularDimension angle, HashSet<int> model, HashSet<FamilyAngularDimension> held)
        {
            if (HoldsInstanceAngle(angle))
            {
                if (held.Add(angle)) HoldAngle(angle);
                return true;
            }
            if (!angle.References.All(reference =>
                    NeverTurns(reference.ElementId) && (Stays(reference.ElementId) || model.Contains(reference.ElementId))))
                return false;
            if (held.Add(angle)) HoldAngle(angle);
            return true;
        }

        /// <summary>An unlocked-or-locked angle between a plane of a shown instance and a straight line of a reference sketch, with
        /// the angle between the two the file draws (measured from either side); null for any other angle.</summary>
        private (FamilyInstanceRecord Instance, int Tag, FamilySketchLine Line)? InstanceAngle(FamilyAngularDimension angle)
        {
            if (!IsReadAngle(angle) || angle.Driven || angle.References is not [var first, var second]) return null;
            var (plane, other) = _instances.ContainsKey(first.ElementId) ? (first, second) : (second, first);
            if (plane.SubTag != -1 || other is not { GeometryTag: 0, SubTag: -1 } || !_instances.TryGetValue(plane.ElementId, out var instance)
                || !instance.Shown || !_lines.TryGetValue(other.ElementId, out var line) || !line.IsStraight || line.Arc != null
                || line.Ellipse != null || !_leaning.Contains(line.Id) || !_symbols.TryGetValue(instance.SymbolId, out var symbol)
                || !symbol.Planes.TryGetValue(plane.GeometryTag, out var local))
                return null;
            double[] normal = [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(column => local.Normal[column] * instance.Basis[column][row]))];
            double[] run = [.. Enumerable.Range(0, 3).Select(axis => line.End[axis] - line.Start[axis])];
            double size = Math.Sqrt(run.Sum(v => v * v)) * Math.Sqrt(normal.Sum(v => v * v));
            if (!(size > Tolerance)) return null;
            double drawn = Math.Asin(Math.Min(1, Math.Abs(Enumerable.Range(0, 3).Sum(i => normal[i] * run[i])) / size));
            return Math.Abs(Math.Acos(Math.Min(1, Math.Abs(Math.Cos(angle.Value)))) - drawn) <= Tolerance ? (instance, plane.GeometryTag, line) : null;
        }

        /// <summary>An angle between a plane of an instance and a leaning line is the one of the file wherever either is moved: the
        /// instance is never turned by any relation of the model and the line holds its slope in every type (it must hold, see
        /// RelateSlopes), and the plane stands as the saved type has it in the types that give the instance what the saved type does.</summary>
        private bool HoldsInstanceAngle(FamilyAngularDimension angle)
        {
            if (InstanceAngle(angle) is not var (instance, tag, line) || !_firmSlopes.Contains(line.Id) || _turningSlopes.Contains(line.Id))
                return false;
            HoldSymbol(instance, $"plane {tag} of instance {instance.Id} measured by {angle.Id}");
            return true;
        }

        /// <summary>The length a sketch holds of a line is the one the file draws, whatever moves its start: a line along an axis
        /// runs the same way by the same amount, and so does a leaning reference line that keeps its slope (RelateSlopes). Where
        /// a type then moves the other end by another amount, the equations disagree and that type is refused. Refused too where
        /// the slope may turn or yield.</summary>
        private bool HoldLineLength(FamilySketchConstraint constraint)
        {
            if (constraint.CurveId is not int id || !_lines.TryGetValue(id, out var line) || !line.IsStraight || line.SketchId != constraint.SketchId
                || constraint.Distance is not double held || LineSketchNormal(line.SketchId) is not { } sketchNormal || AxisOf(sketchNormal) is not int normal)
                return false;
            int a = (normal + 1) % 3, b = (normal + 2) % 3;
            if (Direction(line) is not int run)
            {
                if (!_leaning.Contains(id) || !_firmSlopes.Contains(id) || _turningSlopes.Contains(id)) return false;
                run = Math.Abs(line.End[a] - line.Start[a]) >= Math.Abs(line.End[b] - line.Start[b]) ? a : b;
            }
            else if (run == normal) return false;
            double length = Math.Sqrt(Enumerable.Range(0, 3).Sum(axis => Math.Pow(line.End[axis] - line.Start[axis], 2)));
            if (!(Math.Abs(held - length) <= Tolerance)) return false;
            _equations.Add(new([(Slot(line, 1, run), 1), (Slot(line, 0, run), -1)], null, 1, line.End[run] - line.Start[run], id, false));
            return true;
        }

        private void CheckConstraints(HashSet<int> modelLines)
        {
            var profiles = FormSketches();
            var sketches = profiles.Concat(modelLines.Select(id => _lines[id].SketchId)).ToHashSet();
            // The profiles of extrusions and sweeps that have a slanted line, and the paths with a leg of their own that no arc
            // rounds. A path whose slanted leg an arc rounds is not meant: its constraints are known as they were before.
            var slanted = _extrusions.Values.SelectMany(Curves).Concat(_sweeps.Values.SelectMany(Curves))
                .Where(line => _slanted.Contains(line.Id)).Select(line => line.SketchId)
                .Concat(_ownLegs.Select(id => _lines[id].SketchId))
                .Concat(_leaning.Select(id => _lines[id].SketchId)).ToHashSet();
            // The sketches with a side whose slope a label gives (RelateSlopes): a right angle there would turn another side with
            // the label, which the model does not follow.
            var turning = _turningSlopes.Select(id => _lines[id].SketchId).ToHashSet();
            // A right angle of a revolution may be of two slanted sides (it names none), which the model does not keep. A side
            // square to a slanted one is slanted too, so beside a single slanted side it is of sides along the axes.
            var slantedTurns = _revolutions.Values.SelectMany(Curves).Where(line => _slanted.Contains(line.Id))
                .GroupBy(line => line.SketchId).Where(sides => sides.Select(line => line.Id).Distinct().Count() > 1)
                .Select(sides => sides.Key).ToHashSet();
            foreach (var group in records.Constraints.Where(c => sketches.Contains(c.SketchId))
                .GroupBy(c => (c.SketchId, c.ClassName)))
            {
                var (sketch, name) = group.Key;
                // Why each may stay: point-point is the join of two curves (read in Join), horizontal/vertical is the axis a
                // line keeps (Direction), perpendicular lines is the corner of two axis lines; an arc end angle holds the end
                // of an arc where it is, and each arc of a profile is checked for it in CheckProfile: an end of any arc it leaves
                // unheld is taken at the angle the file draws it, which may only agree with what the other relations put
                // (CheckUnheldEnds), and a type that disagrees is refused. Beside a slanted line
                // that corner may be of slanted lines, which the model does not keep, and a horizontal/vertical one must name
                // a line along an axis.
                bool known = name is "VarSketchPPConstrObj" or "VarSketchArcEndAngleConstrObj"
                    // Each holds a parameter of an ellipse of a profile, which CheckRevolution has looked at, or of one of a form kept as
                    // the file stores it: it holds that ellipse where it is, whatever the places of its centre and semi-axes.
                    || name == "VarSketchAngleConstrObj" && group.Count() == records.EllipseAngles.Count(held => held.SketchId == sketch
                        && (_ellipses.Contains(held.LineId) || _storedLines.Contains(held.LineId)))
                    || name == PerpendicularJoin && (!slanted.Contains(sketch) && !turning.Contains(sketch) && !slantedTurns.Contains(sketch)
                        // Between slanted lines of a profile, each of which keeps its direction (HoldRightAngles).
                        // One with a side that turns with a label is not held, so it is not known.
                        || group.All(c => c.CurveId is int one && c.OtherCurveId is int other && _firmSlopes.Contains(one) && _firmSlopes.Contains(other)
                            && !_turningSlopes.Contains(one) && !_turningSlopes.Contains(other)))
                    // Each holds the length of the slanted leg of a bend of FixedBend, which HoldFixedBend relates.
                    || name == "VarSketchDistConstrObj" && group.All(c => c.CurveId is int held && _fixedLegs.Contains(held))
                    // Each holds the length of the stub of a leg a label turns, which FindOutletLegs has checked.
                    || name == "VarSketchDistConstrObj" && group.All(c => c.CurveId is int stub && _outletLegs.ContainsValue(stub))
                    // The length of a line along an axis or of a leaning reference line that keeps its slope: its end follows its start.
                    || name == "VarSketchDistConstrObj" && group.Select(c => c.CurveId).Distinct().Count() == group.Count()
                        && group.All(HoldLineLength)
                    // The length of a reference line of a path sketch with one free end: its other end is held (joined, aligned or
                    // measured), so the length and its angle place the free end and nothing else. With both ends free the length
                    // may be what places the line, which stays refused.
                    || name == "VarSketchDistConstrObj" && group.All(c => c.CurveId is int other && _lines.TryGetValue(other, out var line)
                        && line.SketchId == c.SketchId && _sweeps.Values.Any(sweep => sweep.PathSketchId == line.SketchId)
                        && _freeEnds.Count(end => end.Line == other) == 1)
                    || name == "VarSketchHorVerConstrObj" && (!slanted.Contains(sketch)
                        || group.All(c => c.CurveId is int id && _lines.TryGetValue(id, out var held) && Direction(held) != null))
                    // Each holds the end of an arc of a path tangent to a line, which CheckPathArc has looked at. A constraint names
                    // no line, so they are known to hold those ends only where every join of an arc to a line has one of its own.
                    || name == TangentJoin && _tangentSketches.Contains(sketch) && group.Count() == TangentJoins(sketch)
                    // Each holds an end of an arc of an extrusion or a revolution at its angle (FindTangentHeldEnds), or two sides
                    // with a slope on one line (JoinStraightSides). An arc tangent to a side stays so only where that side keeps it.
                    || name == TangentJoin && group.All(join => join.Tangent is { } t
                        && (_straightJoins.Contains((t.FirstLineId, t.SecondLineId))
                            || HoldsTangent((t.FirstLineId, t.FirstEnd), t.SecondLineId) || HoldsTangent((t.SecondLineId, t.SecondEnd), t.FirstLineId)))
                    // The point and the line of this one are read from the joins of the curves. In the sketch of a form that join
                    // merges the coordinates across the line only where both lines keep an axis, which each of them must.
                    || name == "VarSketchPtOnLSegConstrObj" && group.Count() <= records.Joints
                        .Count(j => j.OtherEnd == -1 && _lines.TryGetValue(j.LineId, out var l) && l.SketchId == sketch)
                    && (!profiles.Contains(sketch) || records.Joints.Where(j => j.OtherEnd == -1 && _lines.TryGetValue(j.LineId, out var l)
                        && l.SketchId == sketch).All(j => Direction(_lines[j.LineId]) != null
                        && _lines.TryGetValue(j.OtherLineId, out var other) && Direction(other) != null));
                if (!known) throw Unrecognized($"{name} of sketch {sketch}");
            }
        }

        // The painted pieces are read where straight lines along an axis bound them, so a mark never names a splitter of rings.
        private void ReadSplitPaint()
        {
            if (!records.PaintIsSplit) throw Unsupported(FamilySplitPaint.Unknown.Detail);
            foreach (int splitter in _combinations.Values.SelectMany(combination => combination.SplitMarks ?? []).SelectMany(mark => mark.Splitters))
                if (!_splitters.TryGetValue(splitter, out int id) || Direction(_lines[id]) is not int along
                    || LineSketchNormal(_lines[id].SketchId) is not { } normal || AxisOf(normal) is not int axis || axis == along)
                    throw Unsupported(FamilySplitPaint.Unknown.Detail);
        }

        /// <summary>Where the lines are that part the painted faces of the combinations. A line lies in the plane of the face it parts,
        /// wherever a type puts that: the splitter is drawn on the face. Across its own axis the relations place it. Along it an end that
        /// only sticks to a face stands there, as the length without a label that the sketch keeps from the end to the face says; that one
        /// is dropped where it reaches the profile of a sweep (see <see cref="Carry"/>), so it is read here.</summary>
        private void PlaceSplitPaint()
        {
            foreach (var combination in _combinations.Values)
                foreach (var mark in combination.SplitMarks is { } marks && records.HasPaint && !records.PaintIsDead ? marks : [])
                    foreach (int splitter in mark.Splitters)
                    {
                        var line = _lines[_splitters[splitter]];
                        int axis = AxisOf(LineSketchNormal(line.SketchId)!)!.Value, along = Direction(line)!.Value;
                        int[] End(int end)
                        {
                            int[] nodes = [.. Enumerable.Range(0, 3).Select(at => Slot(line, end, at))];
                            nodes[axis] = Resolve(new(combination.Id, mark.Face, -1), axis, splitter);
                            FamilyReference own = new(line.Id, 0, end);
                            if (!_equations.Any(equation => !equation.IsWeak && equation.Terms.Any(term => Root(term.Node) == Root(nodes[along])))
                                && records.Dimensions.Where(dimension => dimension.OnlyShows && dimension.References.Count == 2 && dimension.References.Contains(own)
                                    && AxisOf(dimension.Axis) == along).ToList() is [var stuck])
                                nodes[along] = Resolve(stuck.References.Single(reference => reference != own), along, stuck.Id);
                            var drawn = end == 0 ? line.Start : line.End;
                            return Enumerable.Range(0, 3).All(at => Math.Abs(_nodes[Root(nodes[at])].Stored - drawn[at]) <= Tolerance)
                                ? nodes : throw Unsupported(FamilySplitPaint.Unknown.Detail);
                        }
                        // The pieces of a face share its lines.
                        if (_paintLines.TryAdd(splitter, (axis, along, End(0), End(1)))) continue;
                        if (Root(_paintLines[splitter].Start[axis]) != Root(End(0)[axis])) throw Unsupported(FamilySplitPaint.Unknown.Detail);
                    }
        }

        private IReadOnlyList<FamilySplitPaint> SplitPaint(FamilyCombinationRecord combination, Func<int, int> variable)
        {
            if (_paintLines.Count == 0 || combination.SplitMarks is not { } marks) return [];
            FamilyVertex End(int[] nodes) => new(variable(nodes[0]), variable(nodes[1]), variable(nodes[2]));
            return [.. marks.GroupBy(mark => _paintLines[mark.Splitters[0]] is var line ? (line.Axis, Root(line.Start[line.Axis])) : default).Select(plane =>
            {
                var splitters = plane.SelectMany(mark => mark.Splitters).Distinct().ToList();
                return new FamilySplitPaint(plane.Key.Axis, [.. splitters.Select(splitter => _paintLines[splitter]).Select(line => new FamilySplitLine(
                        End(line.Start), End(line.End), line.Along, Math.Sign(_nodes[Root(line.End[line.Along])].Stored - _nodes[Root(line.Start[line.Along])].Stored)))],
                    [.. plane.Select(mark => (mark.Material, (IReadOnlyList<int>)[.. mark.Splitters.Select(splitter => splitters.IndexOf(splitter))]))])
                    { Tags = [.. plane.Select(mark => mark.Tag)] };
            })];
        }

        /// <summary>A combination joins forms of the model that no other combination holds, but for the voids: one void can cut
        /// the solid of several. They are shown and hidden only with it: a parameter that shows one of them shows the
        /// combination too.</summary>
        private void CheckCombinations()
        {
            HashSet<int> solids = [], voids = [];
            foreach (var combination in _combinations.Values)
            {
                if (combination.Members.Count == 0) throw Unsupported($"combination {combination.Id}");
                foreach (int member in combination.Members)
                {
                    if (!_extrusions.ContainsKey(member) && !_revolutions.ContainsKey(member) && !_sweeps.ContainsKey(member)
                        && !_frozen.ContainsKey(member) && !_storedForms.ContainsKey(member))
                        throw Unrecognized($"member {member} of {combination.Id}");
                    // A form cuts in every combination that holds it or in none.
                    bool cuts = combination.Voids?.Contains(member) == true;
                    if (cuts ? solids.Contains(member) : voids.Contains(member) || !solids.Add(member))
                        throw Unsupported($"member {member} of {combination.Id}");
                    if (cuts) voids.Add(member);
                    // What Revit shows of the joined shape while a member alone is hidden is not recorded.
                    if (records.Associations.Any(a => a.ElementId == member
                            && a.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM
                            && !records.Associations.Contains(a with { ElementId = combination.Id })))
                        throw Unsupported($"visibility of member {member}");
                }
            }
        }

        // The fields of the record of a form that name its own sketches; any other field of it names something this does not read.
        private static bool IsSketchField(string field) => field is "BlendElem.m_sketchIds" or "RevolutionElem.m_sketchId"
            || field.EndsWith("ExtrusionHelper.m_sketchId", StringComparison.Ordinal);

        /// <summary>The members of combinations that the reader could not read (<see cref="FamilyRecords.UnreadMembers"/>) and that no
        /// type can move, so that the shape the file stores for them is theirs in every type. That is proven, not assumed: the form is
        /// drawn in sketches of its own, those sketches lie on planes that stay or follow nothing, and everything that names the form,
        /// its sketches, their curves or their planes is the combination that joins it, the records of those sketches, a dimension that
        /// is unlocked and unlabelled (it holds nothing), or the "Cuts Geometry" label of a void. A label of any other property, an
        /// alignment, an angle, a radius, an array, an instance, a path or a profile plane that names it leaves it read-only: refused.</summary>
        private Dictionary<int, string> FindFrozen()
        {
            var frozen = new Dictionary<int, string>();
            foreach (var (form, message) in records.UnreadMembers)
                if (IsUnmoved(form, out var own))
                {
                    frozen.Add(form, message);
                    // Its sketch stands as drawn: the lines and dimensions of it are no relation of the model.
                    var named = records.Dimensions.Where(dimension => dimension.References.Any(reference => own.Contains(reference.ElementId))).Select(dimension => dimension.Id);
                    _inertLines.UnionWith(own.Where(id => _lines.ContainsKey(id)));
                    _inertSketches.UnionWith(records.Referrers.Where(r => own.Contains(r.TargetId) && IsSketchField(r.Field)).Select(r => r.TargetId));
                    _inertRecords.UnionWith(named);
                    _inertRecords.UnionWith(own);
                }
            return frozen;
        }

        private bool IsUnmoved(int form, out HashSet<int> found)
        {
            found = [];
            var sketches = records.Referrers.Where(r => r.RecordId == form && IsSketchField(r.Field)).Select(r => r.TargetId).ToHashSet();
            // Every other field of the form is its id, its family or its combination.
            if (sketches.Count == 0 || sketches.Contains(int.MinValue) || records.Referrers.Any(r => r.RecordId == form && !IsSketchField(r.Field)
                    && r.Field is not ("Element.m_id" or "Element.m_famId" or "FamilyGeomCombinationMembership.GroupMembership.m_groupId")))
                return false;
            // A sketch that names the form as its user is one of the form's own.
            if (records.Referrers.Any(r => r.Field == "SketchBase.m_userId" && r.TargetId == form && !sketches.Contains(r.RecordId))) return false;
            var own = records.Lines.Where(line => sketches.Contains(line.SketchId)).Select(line => line.Id).Concat(sketches).Append(form).ToHashSet();
            // So are the curves that belong to them, read or not, and the planes they are drawn on.
            own.UnionWith(records.Referrers.Where(r => sketches.Contains(r.TargetId) && (r.ClassName == "SketchPlane" && r.Field == "SketchPlane.m_userId"
                || r.ClassName == "CurveElem" && r.Field == "SketchMembership.GroupMembership.m_groupId")).Select(r => r.RecordId));
            found = own;
            foreach (int sketch in sketches)
            {
                if (!records.SketchPlanes.TryGetValue(sketch, out var plane)) return false;
                // The sketch plane follows nothing, or a plane no label may move.
                if (plane.Host is { } host && !(host is { GeometryTag: -1, SubTag: -1 }
                        && records.Planes.Any(candidate => candidate.ElementId == host.ElementId && candidate.Stays)))
                    return false;
            }
            // What the sketches and curves name themselves is their family, the plane checked above and dimensions, which are looked at below:
            // a curve picked from an edge of another form, or joined to a curve of another sketch, goes with that.
            if (records.Referrers.Any(r => r.RecordId != form && own.Contains(r.RecordId) && !own.Contains(r.TargetId)
                    && r.Field is not ("Element.m_famId" or "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId" or "Sketch.m_dimIds")
                    && !(r.Field == "std::pair< ElementId, int >.first" && records.Dimensions.Any(dimension => dimension.Id == r.TargetId))))
                return false;
            var combination = records.Combinations?.FirstOrDefault(joined => joined.Members.Contains(form));
            foreach (var referrer in records.Referrers.Where(r => own.Contains(r.TargetId) && !own.Contains(r.RecordId)))
                if (!(referrer.ClassName == "FamilyGeomCombination" && combination?.Id == referrer.RecordId
                        || referrer.ClassName == "LinearDimString" && records.Dimensions.FirstOrDefault(d => d.Id == referrer.RecordId) is { OnlyShows: true }))
                    return false;
            // The one thing a parameter may give it is whether it cuts, which a type that gives it zero takes it out of its
            // combination for (FamilyModel.VoidCutParameters).
            return !records.Associations.Any(a => own.Contains(a.ElementId) && !(a.ElementId == form
                && a.ElementPropertyId == (long)BuiltInParameter.VOID_CUTS_GEOMETRY && combination?.Voids?.Contains(form) == true));
        }

        // An imported drawing stands where the file has it: nothing may tie it to a place, and a parameter may only show or hide
        // it. A dimension to it is refused as a reference to an element that takes no part. So does a free form, whose faces
        // a dimension or an alignment could drag: nothing may refer to it at all.
        private void CheckImports()
        {
            foreach (int id in records.Imports ?? new HashSet<int>())
            {
                if (records.Referrers.FirstOrDefault(r => r.RecordId == id && !FamilyRules.TiesNoImport(r.Field)) is { } tie)
                    throw Unrecognized($"{tie.Field} of import {id}");
                if (records.FreeForms.Contains(id)
                    && records.Referrers.FirstOrDefault(r => r.TargetId == id && r.RecordId != id) is { } use)
                    throw Unrecognized($"{use.Field} of element {use.RecordId} to free form {id}");
                if (records.Associations.FirstOrDefault(a => a.ElementId == id
                        && a.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM) is { } driven)
                    throw Unrecognized($"association {driven.ElementPropertyId} of element {id}");
            }
        }

        private void CheckAssociations(HashSet<int> modelLines)
        {
            foreach (var association in records.Associations)
            {
                // A parameter that gives faces of a form (one face tag each) their material: it changes no shape, and the types that
                // give it a material are refused (FaceMaterialParameters).
                if (association.ElementPropertyId == -1 && (_combinations.ContainsKey(association.ElementId)
                        || _sweeps.ContainsKey(association.ElementId) || _extrusions.ContainsKey(association.ElementId)))
                {
                    _faceMaterials.Add(association.FamilyParameterId);
                    // Whether a face that gets none takes the material another parameter gives the whole form is not known.
                    _faceMaterials.UnionWith(records.Associations.Where(own => own.ElementId == association.ElementId
                        && own.ElementPropertyId == (long)BuiltInParameter.MATERIAL_ID_PARAM).Select(own => own.FamilyParameterId));
                    continue;
                }
                // A void of a combination cuts in the types that give the parameter a value other than zero, and cuts nothing in the
                // others. Its parameter is one: two parameters on one void, or a void no combination holds, are not read.
                if (association.ElementPropertyId == (long)BuiltInParameter.VOID_CUTS_GEOMETRY
                    && (records.Combinations ?? []).Any(combination => combination.Voids?.Contains(association.ElementId) == true))
                {
                    if (!_voidCuts.TryAdd(association.ElementId, association.FamilyParameterId)
                            && _voidCuts[association.ElementId] != association.FamilyParameterId)
                        throw Unsupported($"cuts of void {association.ElementId}");
                    continue;
                }
                // The shape of a combination is that of its members: nothing else of it is read, but a material or a visibility
                // that every solid member takes too, which is the same whichever of the two it is taken from. A void shows
                // nothing: the faces it cuts are of the solid they cut.
                if (_combinations.TryGetValue(association.ElementId, out var combination)
                    && !((BuiltInParameter)association.ElementPropertyId
                            is BuiltInParameter.MATERIAL_ID_PARAM or BuiltInParameter.IS_VISIBLE_PARAM
                        && combination.Members.Except(combination.Voids ?? []).All(member =>
                            records.Associations.Contains(association with { ElementId = member }))))
                    throw Unrecognized($"association {association.ElementPropertyId} of element {association.ElementId}");
                // The cut of a path into segments is what the file has in every type: a type that gives either parameter another
                // value is refused (the angle of the sweep is held at its stored value, the flag at one).
                if (_sweeps.TryGetValue(association.ElementId, out var segmented) && segmented.MaxSegment > 0
                    && (BuiltInParameter)association.ElementPropertyId is BuiltInParameter.SWEEP_MAX_SEG_ANGLE or BuiltInParameter.SWEEP_TRAJ_SEGMENTED)
                {
                    double held = (BuiltInParameter)association.ElementPropertyId == BuiltInParameter.SWEEP_MAX_SEG_ANGLE ? segmented.MaxSegment : 1;
                    _equations.Add(new([(Add(held, anchored: true), 1)], association.FamilyParameterId, 1, 0, association.ElementId, false, true));
                    continue;
                }
                bool onExtrusion = _extrusions.ContainsKey(association.ElementId);
                bool onOther = _revolutions.ContainsKey(association.ElementId) || _sweeps.ContainsKey(association.ElementId);
                if (!onExtrusion && !onOther && !modelLines.Contains(association.ElementId)
                    && !_planes.ContainsKey(association.ElementId) && !_profilePlanes.ContainsKey(association.ElementId)) continue;
                var property = (BuiltInParameter)association.ElementPropertyId;
                // A line is never part of the shape (but in a profile family): showing or hiding it changes nothing of the forms.
                if (property == BuiltInParameter.IS_VISIBLE_PARAM && !records.LinesAreShape && modelLines.Contains(association.ElementId))
                    continue;
                // The profile of a sweep is placed as the file stores it for the saved type: a type that gives what places it
                // something else is refused (see FamilyHeldPlane).
                if (_sweeps.ContainsKey(association.ElementId) && property is BuiltInParameter.PROFILE_OFFSET_X
                        or BuiltInParameter.PROFILE_OFFSET_Y or BuiltInParameter.PROFILE_ANGLE or BuiltInParameter.PROFILE_FLIPPED_HOR)
                {
                    // The offset of a loaded profile that one parameter gives is laid as that parameter (see Lay).
                    if (property is BuiltInParameter.PROFILE_OFFSET_X or BuiltInParameter.PROFILE_OFFSET_Y && _laid.ContainsKey(association.ElementId)
                        && _laid[association.ElementId].Driven.Any(d => d.Parameter == association.FamilyParameterId))
                        continue;
                    var held = _heldPlanes.GetValueOrDefault(association.ElementId);
                    _heldPlanes[association.ElementId] = new(association.ElementId,
                        [.. (held?.Inputs ?? []).Append(association.FamilyParameterId).Distinct().Order()], $"profile of sweep {association.ElementId}");
                    if (!_offsetInputs.TryGetValue(association.ElementId, out var inputs)) _offsetInputs[association.ElementId] = inputs = [];
                    inputs.Add(association.FamilyParameterId);
                    continue;
                }
                bool blend = onExtrusion && _extrusions[association.ElementId].Blend != null;
                bool known = onExtrusion && (property is BuiltInParameter.MATERIAL_ID_PARAM or BuiltInParameter.IS_VISIBLE_PARAM
                        || (blend ? property is BuiltInParameter.BLEND_START_PARAM or BuiltInParameter.BLEND_END_PARAM
                            : property is BuiltInParameter.EXTRUSION_START_PARAM or BuiltInParameter.EXTRUSION_END_PARAM))
                    || onOther && property is BuiltInParameter.MATERIAL_ID_PARAM or BuiltInParameter.IS_VISIBLE_PARAM
                    // A type turns a revolution to the angles its parameters give (FamilyRevolution.TurnedBy).
                    || _revolutions.ContainsKey(association.ElementId)
                        && property is BuiltInParameter.REVOLUTION_START_ANGLE or BuiltInParameter.REVOLUTION_END_ANGLE;
                if (!known)
                    throw Unrecognized($"association {association.ElementPropertyId} of element {association.ElementId}");
            }
        }

        // Every record that refers to what takes part is either a relation read here or one that moves nothing.
        private void CheckReferrers(HashSet<int> modelLines)
        {
            var model = _extrusions.Keys.Concat(_revolutions.Keys).Concat(_combinations.Keys).Concat(_storedForms.Keys)
                .Concat(_extrusions.Values.Select(e => e.SketchId)).Concat(modelLines)
                .Concat(modelLines.Select(id => _lines[id].SketchId))
                .Concat(records.Dimensions.Where(d => !OnlySpacesUnseen(d)).SelectMany(d => d.References).Select(r => r.ElementId).Where(id => !_apartLines.Contains(id) && !_inertLines.Contains(id)))
                .Concat(_extrusions.Values.Where(e => e.PlaneHost != null).Select(e => e.PlaneHost!.Value.ElementId))
                .Concat(_revolutions.Values.Where(r => r.PlaneHost != null).Select(r => r.PlaneHost!.Value.ElementId))
                .Concat(_radialArrays.Keys).Concat(_radialGroups.Keys).Concat(_radialGroups.Values.Select(member => member.Instance.Id))
                .Concat(_sweeps.Keys).Concat(FormSketches()).Concat(_profilePlanes.Keys)
                .Concat(_sweeps.Values.Where(s => s.PathHost != null).Select(s => s.PathHost!.Value.ElementId))
                .Where(id => id > 0).ToHashSet();
            var unturned = new HashSet<FamilyAngularDimension>();
            foreach (var referrer in records.Referrers)
            {
                bool inert = _inertLines.Contains(referrer.TargetId) || _inertSketches.Contains(referrer.TargetId);
                bool apart = inert || _apartLines.Contains(referrer.TargetId) || _apartSketches.Contains(referrer.TargetId);
                if (!apart && !model.Contains(referrer.TargetId) || referrer.RecordId == referrer.TargetId
                    || referrer.Field == "Element.m_assocLevelId") continue;
                // Why each class may stay: dimensions and alignments are the relations read in Dimensions; a sketch, an
                // extrusion and a sketch plane are the forms themselves; a curve is checked below; views and their companions
                // (extents, sun settings) only look at the form; a filled region is a drawing of the views that stands on its
                // own sketch; a host, its openings and the connectors, warnings and imports on it have their own level or cut
                // the host, and move none of the family's forms.
                // A combination refers to the forms it joins, and to nothing else that takes part.
                bool known = inert ? IsInertReferrer(referrer) : apart ? IsApartReferrer(referrer)
                    // A combination refers to the forms it joins, and to the face splitters that cut faces of it.
                    : _combinations.TryGetValue(referrer.RecordId, out var joined) ? joined.Members.Contains(referrer.TargetId)
                        || _splitters.ContainsKey(referrer.TargetId) && referrer.Field.EndsWith(".m_faceSplitterId", StringComparison.Ordinal)
                    // A face splitter refers to its sketch and to the combination or sweep whose faces it picks. It cuts a face into
                    // regions and moves no form; a paint mark, which is all that could tell the regions apart, is refused above.
                    : _splitters.ContainsKey(referrer.RecordId) || _ringSplitters.Contains(referrer.RecordId)
                        ? referrer.Field.EndsWith("FaceSplitter.m_sketchId", StringComparison.Ordinal)
                            || referrer.Field.EndsWith("ElemPick.m_elemId", StringComparison.Ordinal)
                                && (_combinations.ContainsKey(referrer.TargetId) || _sweeps.ContainsKey(referrer.TargetId)
                                    || _ringSplitters.Contains(referrer.RecordId) && _revolutions.ContainsKey(referrer.TargetId))
                    // An instance refers to its family, its symbols, the level it is listed at and the plane it stands on: the
                    // plane is read in OriginNode and the rest moves nothing.
                    // A model text refers to its family and the plane it stands on, which is read in OriginNode.
                    : records.Texts.Any(text => text.Id == referrer.RecordId) ? referrer.Field is "Element.m_famId" or "Text3dElem.m_hostId"
                    : _instances.TryGetValue(referrer.RecordId, out var referring) ? referrer.Field is "Element.m_famId" or "FamilyInstance.m_scheduleOnlyLevelId"
                        or "FamilyInstance.m_masterSymbolId" or "InstanceInfo.InstInfoBase.m_symbolId" or "InsertableInst.m_hostId"
                        // A shared part no type shows goes with its instance and takes nothing along.
                        || !referring.Shown && referrer.Field == FamilyRules.SuperInstanceField
                        // The member of an array names its group, which the array places (CheckArrays).
                        || referrer.Field == "ElementGroupMembership.GroupMembership.m_groupId"
                            && (_arrayGroups.TryGetValue(referrer.TargetId, out var group) && group.Instance.Id == referring.Id
                                || _radialGroups.TryGetValue(referrer.TargetId, out var radialGroup) && radialGroup.Instance.Id == referring.Id)
                    : referrer.ClassName switch
                    {
                        // A combination that no type draws is not read, and only refers to the forms it joins.
                        "FamilyGeomCombination" => !IsDrawn(referrer.RecordId),
                        // A form no type draws that no relation names is not read (FormsToRead): what its sketch holds moves nothing.
                        // shortcut: a plane the profile of an unread sweep is aligned to is not dragged when its path moves; upgrade
                        // with a check against Revit of a family where that happens.
                        "LinearDimString" or "Alignment" or "RadialDim" or "VarSketch" or "ExtrusionElem" or "RevolutionElem" or "SweepElem"
                            or "BlendElem" or "SweptBlendElem" or "SketchPlane" => true,
                        // The record of the 3D path of a sweep names that sweep as the one it is the path of, and holds the plane the
                        // profile stands on among its members, as a sketch holds its lines.
                        "Path3d" => referrer.Field == "SketchBase.m_userId" ? _sweeps.ContainsKey(referrer.TargetId) || _rings.ContainsKey(referrer.TargetId) || _storedForms.ContainsKey(referrer.TargetId)
                                || _extrusions.TryGetValue(referrer.TargetId, out var blended) && blended.Blend?.Swept != null
                            : referrer.Field == "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId"
                                && (_profilePlanes.ContainsKey(referrer.TargetId) || _storedProfilePlanes.ContainsKey(referrer.TargetId) || _blendPlanes.ContainsKey(referrer.TargetId)
                                    || OnDrawnPath(referrer.TargetId, referrer.RecordId)),
                        // A plane of a profile stands on the path, follows the first of them and belongs to a sketch. One of a sweep that is
                        // not read goes with it. One of a sweep whose path is picked from the edges of a cap belongs to the record of that
                        // path, which is all the sketch of those lines is.
                        "ProfileRefPlane" => (_profilePlanes.ContainsKey(referrer.RecordId) || _storedProfilePlanes.ContainsKey(referrer.RecordId) || _blendPlanes.ContainsKey(referrer.RecordId)
                                || _blendStands.Contains(referrer.RecordId)
                                || OfUnreadSweep(referrer.RecordId))
                            && referrer.Field is "ProfileRefPlane.m_curveElemId" or "ProfileRefPlane.m_masterPlaneId"
                                or "SketchMembership.GroupMembership.m_groupId"
                            // The same for a sweep kept as the file stores it, whose path is not read.
                            || referrer.Field == "Path3dMembership.GroupMembership.m_groupId"
                                && _storedProfilePlanes.TryGetValue(referrer.RecordId, out var storedOnPath) && storedOnPath.Sweep.PathSketchId == referrer.TargetId
                            || referrer.Field == "Path3dMembership.GroupMembership.m_groupId"
                                && _profilePlanes.TryGetValue(referrer.RecordId, out var onPath) && onPath.Sweep.PathSketchId == referrer.TargetId
                                && onPath.Sweep.Path.Count > 0
                                && (records.EdgeCopies.ContainsKey(onPath.Sweep.Path[0].LineId) || records.SweepEdges.ContainsKey(onPath.Sweep.Path[0].LineId)
                                    || records.SideEdges.ContainsKey(onPath.Sweep.Path[0].LineId)
                                    || onPath.Sweep.Path.All(curve => OnDrawnPath(curve.LineId, onPath.Sweep.PathSketchId))),
                        "CurveElem" => !modelLines.Contains(referrer.RecordId) || referrer.Field is
                            "CurveElemDriver.EndInfo.m_elemId" or "CurveElem.m_sketchPlaneId"
                            or "SketchMembership.GroupMembership.m_groupId"
                            // A line of the path of a sweep drawn in a sketch of its own names that sketch, and the lines it meets.
                            || referrer.Field == "Path3dMembership.GroupMembership.m_groupId" && OnDrawnPath(referrer.RecordId, referrer.TargetId)
                            || referrer.Field == "EdgeRefCurveData.GeomRef.m_elemId" && _lines.TryGetValue(referrer.RecordId, out var drawnFrom)
                                && OnDrawnPath(referrer.RecordId, drawnFrom.SketchId) && OnDrawnPath(referrer.TargetId, drawnFrom.SketchId)
                                // Only the line it is joined to: a line picked from one further along would be placed by it.
                                && records.Joints.Any(j => j.LineId == referrer.RecordId && j.OtherLineId == referrer.TargetId
                                    || j.OtherLineId == referrer.RecordId && j.LineId == referrer.TargetId)
                            // The ends of the line of a face splitter stick to the faces of the combination or sweep it cuts: the
                            // dimensions to those faces hold them, which is read there.
                            || referrer.Field == "SketchStickToEndRefCurveData.GeomRef.m_elemId" && _splitters.ContainsValue(referrer.RecordId)
                                && (_combinations.ContainsKey(referrer.TargetId) || _sweeps.ContainsKey(referrer.TargetId))
                            // The side of a line records the ends that lie on it; each must be the join of that end.
                            || referrer.Field == "CDJoinInfo.EndInfo.m_elemId" && records.Joints.Any(j =>
                                j.LineId == referrer.TargetId && j.OtherLineId == referrer.RecordId && j.OtherEnd == -1)
                            // Two lines that keep one axis (or the one slope) and meet at an end are collinear: aligning their sides
                            // moves nothing.
                            || referrer.Field == "CurveElemDriver.std::pair< ElementId, SideAlignment >.first"
                                && records.Joints.Any(j => j.LineId == referrer.RecordId && j.OtherLineId == referrer.TargetId && j.OtherEnd >= 0)
                                && _lines.TryGetValue(referrer.RecordId, out var side) && _lines.TryGetValue(referrer.TargetId, out var next)
                                && KeepCollinear(side, next),
                        // A reference plane drawn in the sketch of a form that stands across the plane of the sketch stays where it is
                        // when that plane moves along its normal: the dimensions to it place it as any other. The frame of the sketch
                        // of the profile of a sweep also slides along the path, so a plane drawn there is not read. The same holds for one drawn
                        // in a sketch no form is drawn from.
                        "RefPlane" => referrer.Field == "SketchMembership.GroupMembership.m_groupId"
                            && records.Planes.FirstOrDefault(plane => plane.ElementId == referrer.RecordId) is { Normal.Length: 3 } member
                            && (LineSketchNormal(referrer.TargetId) is { } across
                                && Math.Abs(Enumerable.Range(0, 3).Sum(i => member.Normal[i] * across[i])) <= Tolerance
                                || StandsAcrossProfile(referrer.TargetId, member)),
                        // The group of a form and its sketch, which HoldGroups moves as one piece, names its members.
                        "ElementGroup" when _rigidGroups.Contains(referrer.RecordId) => referrer.Field == FamilyEmptyContent.GroupMemberField,
                        // A group of an array that is read names its one instance, and the type of the group the group that defines it;
                        // the array names its groups and its dimensions (CheckArrays).
                        "ElementGroup" => _unseenGroups.Contains(referrer.RecordId) && referrer.Field == FamilyEmptyContent.GroupMemberField
                                && _instances.GetValueOrDefault(referrer.TargetId) is { Shown: false }
                            || _arrayGroups.TryGetValue(referrer.RecordId, out var grouped)
                            && referrer.Field == FamilyEmptyContent.GroupMemberField && referrer.TargetId == grouped.Instance.Id
                            || _radialGroups.TryGetValue(referrer.RecordId, out var radialGrouped)
                            && (referrer.Field == FamilyEmptyContent.GroupMemberField && referrer.TargetId == radialGrouped.Instance.Id
                                || referrer.Field == "BaseArrayMembership.GroupMembership.m_groupId" && referrer.TargetId == radialGrouped.Array.Id),
                        // A radial array names its groups, which place its members (CheckRadialArrays), and the parameter of its count.
                        "RadialArray" => _radialArrays.ContainsKey(referrer.RecordId) && referrer.Field is "RadialArray.m_origIds" or "RadialArray.m_copyIdArrs"
                            && _radialGroups.ContainsKey(referrer.TargetId),
                        "ElementGroupType" => referrer.Field == "ElementGroupType.m_definingGroupInstId" && (_arrayGroups.ContainsKey(referrer.TargetId) || _radialGroups.ContainsKey(referrer.TargetId)),
                        "Pattern" => records.Arrays.Any(array => array.Id == referrer.RecordId && _arrayGroups.ContainsKey(array.Groups[0])),
                        "ArcAlignment" => _relatedAlignments.Contains(referrer.RecordId),
                        "AngularDim" => EverySegment(referrer.RecordId, angle => _freeAngles.Contains(angle) || AngleApart(angle)
                            || records.Turned?.Holding.Contains(angle.Id) == true || _planeAngles.Contains(angle)
                            || _turnAngles.Contains(angle) || _spanAngles.Contains(angle) || _slopeAngles.Contains(angle) || _spinAngles.Contains(angle) || _inertRecords.Contains(angle.Id)
                            || RepeatsSlope(angle) || SwingOf(angle) || HoldUnturned(angle, model, unturned)),
                        "ExtentElem" or "DBViewPlan" or "DBViewSection" or "DBView3d" or "SunAndShadowSettings" or "Opening"
                            or "ComplexOpening" or "ConnectorElem" or "PostedWarningElem" or "ImportInstance" or "FilledRegion" => true,
                        var name => TfClassNames.IsSubclassOf(name, "HostObj"),
                    };
                if (!known) throw Unrecognized($"{referrer.ClassName} {referrer.RecordId}");
            }
        }

        // A model group of straight-profile extrusions or blends moves as one piece. On each axis, tie the lines that run in
        // the sketch plane to one translation; along each sketch's normal, use the form's sketch plane and caps instead. Where
        // one group of its type is placed and it holds one form, Revit moved the cap whose distance a parameter gives (PlaceCaps).
        private readonly HashSet<int> _rigidGroups = [];
        private readonly Dictionary<int, (int Group, int[] Translation, bool Alone)> _groupedForms = [];

        private void HoldGroups()
        {
            var classes = records.Referrers.DistinctBy(r => r.RecordId).ToDictionary(r => r.RecordId, r => r.ClassName);
            var named = records.Referrers.Where(r => r is { ClassName: "ElementGroup", Field: "GroupAssocMembership.GroupMembership.m_groupId" })
                .ToLookup(r => r.RecordId, r => r.TargetId);
            // The type of each group of the family; null where it names none that is resolved: such a group could be of any type.
            var groupTypes = records.Referrers.Where(r => r.ClassName == "ElementGroup").Select(r => r.RecordId).Distinct()
                .ToDictionary(id => id, id => named[id].Distinct().ToList() is [var type] && records.GroupTypeIds.Contains(type)
                    ? type : (int?)null);
            bool typed = !groupTypes.ContainsValue(null);
            var placed = groupTypes.Values.ToLookup(type => type);
            foreach (var group in records.Referrers.Where(r => r is { ClassName: "ElementGroup", Field: FamilyEmptyContent.GroupMemberField }
                         && !_arrayGroups.ContainsKey(r.RecordId) && !_radialGroups.ContainsKey(r.RecordId)).ToLookup(r => r.RecordId, r => r.TargetId))
            {
                var own = group.ToHashSet();
                var forms = own.Where(_extrusions.ContainsKey).Select(id => _extrusions[id]).ToList();
                var lines = own.Where(_lines.ContainsKey).Select(id => _lines[id]).ToList();
                var normals = lines.Select(line => line.SketchId).Distinct().ToDictionary(sketch => sketch,
                    sketch => SketchNormal(sketch) is { } normal ? AxisOf(normal) : null);
                if (forms.Count == 0 || forms.Any(form => form.Blend?.Swept != null || LeanOf(form.Id) != 0 || _groupedForms.ContainsKey(form.Id)
                        || !own.Contains(form.SketchId) || form.Blend is { } blend && !own.Contains(blend.TopSketchId)
                        || form.ProfileCurves.Values.Any(curve => !own.Contains(curve.LineId)))
                    || lines.Count == 0 || lines.Any(line => !line.IsStraight) || normals.Values.Any(normal => normal == null)
                    || !own.All(id => FamilyEmptyContent.Drawings.Contains(classes.GetValueOrDefault(id, "")) || _extrusions.ContainsKey(id))
                    || records.Referrers.Any(r => r.TargetId == group.Key && r.RecordId != group.Key && !own.Contains(r.RecordId)
                        && r.Field != "ElementGroupType.m_definingGroupInstId")
                    || records.Dimensions.Any(d => own.Contains(d.Id) && (d.ParameterIds.Any(id => id != -1) || d.DrivenSegments.Count > 0)))
                    continue;
                // A sketch of a form outside the group cannot be translated here along its normal.
                var sketches = forms.SelectMany(form => form.Blend is { } blend ? new[] { form.SketchId, blend.TopSketchId } : [form.SketchId]).ToHashSet();
                if (normals.Keys.Any(sketch => !sketches.Contains(sketch))) continue;
                _rigidGroups.Add(group.Key);
                int[] translation = [Add(0), Add(0), Add(0)];
                bool alone = forms.Count == 1 && typed && placed[groupTypes[group.Key]].Count() == 1;
                foreach (var form in forms) _groupedForms.Add(form.Id, (group.Key, translation, alone));
                for (int axis = 0; axis < 3; axis++)
                    foreach (int node in lines.Where(line => normals[line.SketchId] != axis)
                                 .SelectMany(line => new[] { Slot(line, 0, axis), Slot(line, 1, axis) }).Select(Root).Distinct().Order())
                        HoldGroupCoordinate(group.Key, node, translation[axis]);
            }
        }

        private void HoldGroupCoordinate(int group, int node, int translation) =>
            _equations.Add(new([(node, 1), (translation, -1)], null, 1, _nodes[Root(node)].Stored, group, IsWeak: false));

        // Whether a line is one of the path of a sweep that is drawn in the sketch <paramref name="sketch"/> of its own.
        private bool OnDrawnPath(int line, int sketch) => _lines.TryGetValue(line, out var drawn) && drawn.SketchId == sketch
            && _sweeps.Values.Any(sweep => sweep.PathSketchId == sketch && sweep.Path.Any(curve => curve.LineId == line));

        // The swings read: per sweep, the node of the label of the angle, the angle as saved, the axis the leg turns about and the way.
        private readonly Dictionary<int, (int Node, double Stored, int Axis, double Factor)> _swings = [];

        /// <summary>A labelled angle of 0 as saved between a plane across an axis and the one straight leg of the path of a sweep,
        /// which runs along the trace of that plane, swings the leg about its start: the sweep is built as saved, with the length
        /// its own label gives, and its faces are turned about the start by the angle (<see cref="FamilySwing"/>). The file draws the
        /// angle in the sector it opens to, and the point of its arc (<c>AngularDim.m_origin</c>) lies in that sector: the leg turns
        /// from its way along the trace towards the side of the plane the point is on. That is read where the leg starts the way the
        /// point is along the trace, and the point is clear of both. Only the start of the leg may be held by anything else (a
        /// relation that names its far end or the sweep would hold the leg unturned) and nothing else may measure the leg or name
        /// the sweep.</summary>
        private bool SwingOf(FamilyAngularDimension angle)
        {
            if (angle.ParameterId == -1 || angle.Driven || !IsReadAngle(angle) || !(Math.Abs(angle.Value) <= Tolerance)
                || angle.Sector is not { } sector || angle.References is not [var first, var second])
                return false;
            var (plane, other) = _planes.ContainsKey(first.ElementId) ? (first, second) : (second, first);
            if (plane.SubTag != -1 || other is not { GeometryTag: 0, SubTag: -1 } || !_planes.TryGetValue(plane.ElementId, out var held)
                || !_lines.TryGetValue(other.ElementId, out var line) || !line.IsStraight || line.Arc != null || line.Ellipse != null
                || _sweeps.Values.FirstOrDefault(form => form.Path.Any(curve => curve.LineId == line.Id)) is not { } sweep)
                return false;
            var shape = _shapes[sweep.Id];
            if (sweep.Path.Count != 1 || sweep.Closed || sweep.Loaded != null || sweep.MaxSegment > 0 || LeanOf(sweep.Id) != 0
                || shape.Turn != null || shape.Steps.Count != 1 || shape.Slants.Any(slanted => slanted) || Direction(line) is not int along
                || AxisOf(held.Normal) is not int across || AxisOf(sector.Normal) is not int normal || normal != shape.Normal
                || AxisOf(sweep.PathNormal) != normal || shape.Steps[0].Axis != along || new[] { along, across, normal }.Distinct().Count() != 3)
                return false;
            // The start of the leg, which stays; the leg runs from it the way the point is along the trace.
            bool reversed = sweep.Path[0].Reversed;
            double run = (reversed ? line.Start[along] - line.End[along] : line.End[along] - line.Start[along]);
            if (held.Origin.Length != 3 || SectorSides(sector, along, across, normal, held.Origin[across], line.Start[normal]) is not { } sides
                || !(Math.Abs(run) > Tolerance) || Math.Sign(run) != sides.Along
                || !(Math.Abs(line.Start[across] - held.Origin[across]) <= Tolerance && Math.Abs(line.End[across] - held.Origin[across]) <= Tolerance))
                return false;
            int start = reversed ? 1 : 0;
            foreach (var dimension in records.Dimensions.Where(d => d.References.Any(r => r.ElementId == line.Id || r.ElementId == sweep.Id)))
            {
                bool length = !dimension.IsAlignment && dimension.References.Count == 2 && dimension.References.All(r => r.ElementId == line.Id)
                    && dimension.References[0].SubTag != dimension.References[1].SubTag && dimension.DrivenSegments.Count == 0
                    && AxisOf(dimension.Axis) == along;
                bool atStart = dimension.IsAlignment && dimension.References.Count == 2
                    && dimension.References.All(r => r.ElementId != sweep.Id && (r.ElementId != line.Id || r.SubTag == start));
                if (!length && !atStart) return false;
            }
            // The profile turns with the leg, so nothing outside it may place a line or a plane of it, and nothing may keep the leg
            // along its axis (a sketch that does so cannot swing).
            var profile = _lines.Values.Where(item => item.SketchId == sweep.ProfileSketchId).Select(item => item.Id)
                .Concat(sweep.ProfilePlanes.Select(plane => plane.ElementId)).ToHashSet();
            if (records.Dimensions.Any(d => d.References.Any(r => profile.Contains(r.ElementId)) && d.References.Any(r => !profile.Contains(r.ElementId)))
                || Angles.Any(twin => twin.Id != angle.Id && twin.References.Any(r => profile.Contains(r.ElementId)))
                || records.Constraints.Any(c => c.SketchId == line.SketchId && c.ClassName == "VarSketchHorVerConstrObj" && c.CurveId == line.Id))
                return false;
            if (Angles.Any(twin => twin.Id != angle.Id && twin.References.Any(r => r.ElementId == line.Id || r.ElementId == sweep.Id))
                || records.ArcAlignments.Any(alignment => alignment.First.ElementId == line.Id || alignment.Second.ElementId == line.Id
                    || alignment.First.ElementId == sweep.Id || alignment.Second.ElementId == sweep.Id
                    || profile.Contains(alignment.First.ElementId) || profile.Contains(alignment.Second.ElementId))
                || records.EdgeCopies.Values.Any(copy => copy.SourceLine == line.Id) || records.SweepEdges.Values.Any(edge => edge.Sweep == sweep.Id)
                || _combinations.Values.Any(combination => combination.Members.Contains(sweep.Id))
                || _sweeps.Values.Any(form => form.PathHost?.ElementId == sweep.Id))
                return false;
            if (!_swings.ContainsKey(sweep.Id))
            {
                int node = Keyed(("swing", sweep.Id), angle.Value, angle.Id);
                _nodes[node].Length = true;
                _equations.Add(new([(node, 1)], angle.ParameterId, 1, 0, angle.Id, false));
                // A turn about the axis of the normal carries the next axis to the one after it.
                double way = along == (normal + 1) % 3 ? 1 : -1;
                _swings.Add(sweep.Id, (node, angle.Value, normal, way * sides.Along * sides.Across));
            }
            return true;
        }

        /// <summary>The side the point of the arc of an angle lies on, along the trace of the plane the angle is from and across that
        /// plane: the angle is drawn in the sector it opens to. The sides say which way a line turns only where the angle is drawn
        /// about a point of the plane (at <paramref name="plane"/> across it) in the plane of the sketch (at
        /// <paramref name="level"/>) and its point is clear of both; null for any other, a number that is none included.</summary>
        private static (int Along, int Across)? SectorSides(AngleSector sector, int along, int across, int normal, double plane, double level)
        {
            double[] at = [.. Enumerable.Range(0, 3).Select(axis => sector.Origin[axis] - sector.Centre[axis])];
            double size = Math.Sqrt(at.Sum(v => v * v)), clear = 1e-3 * sector.Radius;
            return sector.Radius > Tolerance && Math.Abs(size - sector.Radius) <= clear && Math.Abs(at[normal]) <= clear
                && Math.Abs(at[along]) > clear && Math.Abs(at[across]) > clear && Math.Abs(sector.Centre[across] - plane) <= clear
                && Math.Abs(sector.Centre[normal] - level) <= clear ? (Math.Sign(at[along]), Math.Sign(at[across])) : null;
        }

        /// <summary>An angle between a plane across an axis and a face of a form no type draws that nothing but its sketch refers to
        /// moves that form only: the plane cannot turn. Where another angle says the same of a line of that sketch (the same plane, the
        /// same value and flags, no label) and RelateSlopes reads it, this one holds nothing more.</summary>
        private bool RepeatsSlope(FamilyAngularDimension angle)
        {
            if (angle.ParameterId != -1 || angle.Driven || !IsReadAngle(angle) || angle.References is not [var first, var second]) return false;
            foreach (var (face, other) in new[] { (first, second), (second, first) })
            {
                if (face.SubTag != -1 || other is not { GeometryTag: 0, SubTag: -1 } || !NeverTurns(other.ElementId) || !_planes.ContainsKey(other.ElementId)
                    || records.UndrawnForms?.Contains(face.ElementId) != true || _lines.ContainsKey(face.ElementId) || _planes.ContainsKey(face.ElementId)
                    || _extrusions.ContainsKey(face.ElementId) || _revolutions.ContainsKey(face.ElementId) || _sweeps.ContainsKey(face.ElementId)
                    || _combinations.ContainsKey(face.ElementId) || _instances.ContainsKey(face.ElementId))
                    continue;
                var sketches = records.Referrers.Where(r => r.TargetId == face.ElementId && r.RecordId != face.ElementId && r.Field == "SketchBase.m_userId")
                    .Select(r => r.RecordId).ToHashSet();
                if (sketches.Count != 1 || records.Referrers.Any(r => r.TargetId == face.ElementId && r.RecordId != face.ElementId
                        && r.RecordId != angle.Id && !sketches.Contains(r.RecordId)))
                    continue;
                if (Angles.Any(twin => twin != angle && _slopeAngles.Contains(twin) && twin.ParameterId == -1 && !twin.Driven
                        && twin.SegmentFlags == angle.SegmentFlags && twin.Flags == angle.Flags && Math.Abs(twin.Value - angle.Value) <= Tolerance
                        && twin.References.Count == 2 && twin.References.Contains(other)
                        && twin.References.Any(r => r is { GeometryTag: 0, SubTag: -1 } && _lines.TryGetValue(r.ElementId, out var line) && sketches.Contains(line.SketchId))))
                    return true;
            }
            return false;
        }

        // Whether two lines stay on one line in every type: along the same axis, or leaning reference lines that keep slopes
        // the file draws parallel.
        private bool KeepCollinear(FamilySketchLine first, FamilySketchLine second)
        {
            if (Direction(first) is int along) return Direction(second) == along;
            if (_straightJoins.Contains((first.Id, second.Id))) return true;
            if (!_leaning.Contains(first.Id) || !_leaning.Contains(second.Id) || !_firmSlopes.Contains(first.Id) || !_firmSlopes.Contains(second.Id))
                return false;
            double[] a = [.. Enumerable.Range(0, 3).Select(axis => first.End[axis] - first.Start[axis])];
            double[] b = [.. Enumerable.Range(0, 3).Select(axis => second.End[axis] - second.Start[axis])];
            double[] cross = [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
            return Math.Sqrt(cross.Sum(c => c * c)) <= Tolerance * Math.Sqrt(a.Sum(c => c * c) * b.Sum(c => c * c));
        }

        // The normal of the plane of a sketch of a form that moves only along that normal: not the sketch of a sweep profile.
        private double[]? SketchNormal(int sketch) =>
            _extrusions.Values.FirstOrDefault(extrusion => extrusion.SketchId == sketch || extrusion.Blend?.TopSketchId == sketch)?.PlaneNormal
            ?? _revolutions.Values.FirstOrDefault(revolution => revolution.SketchId == sketch)?.PlaneNormal
            ?? _sweeps.Values.FirstOrDefault(sweep => sweep.PathSketchId == sketch)?.PathNormal;

        // Whether a plane drawn in the sketch of the profile of a sweep is the normal of the plane of its path: the frame of the
        // profile slides along the path and across it, in that plane, which leaves such a plane where it is; it moves only with the
        // plane of the path, so that has to be a level or a pinned plane, which no type moves.
        private bool StandsAcrossProfile(int sketch, FamilyPlaneRecord plane) =>
            _sweeps.Values.FirstOrDefault(sweep => sweep.ProfileSketchId == sketch && sweep.Loaded == null) is { PathHost: { } host } sweep
            && sweep.PathNormal.Length == 3
            && Math.Abs(Math.Abs(Enumerable.Range(0, 3).Sum(i => plane.Normal[i] * sweep.PathNormal[i])) - 1) <= Tolerance
            && records.Planes.FirstOrDefault(candidate => candidate.ElementId == host.ElementId) is { } path
            && (path.ClassName == "Level" || path.Pinned);

        // Whether a sweep that is not read names the plane as one its profile stands on.
        private bool OfUnreadSweep(int plane) => records.Referrers.Any(referrer => referrer is { ClassName: "SweepElem" } && referrer.TargetId == plane
            && !_sweeps.ContainsKey(referrer.RecordId)
            && referrer.Field is "ProfileData.m_profileRefPlaneId" or "ProfileData.m_thirdRefPlaneId" or "ProfileData.m_fourthRefPlaneId");

        // The file stores no plane for a face of a host. One aligned to a known place is there; else a length of one segment
        // from a known place says where it is saved, and the host stays there in every type. Only the stored face referred
        // to, on an outer side of the host, is taken so: one inside it can be a side of an opening, which goes with the
        // family.
        private void PlaceHostFaces(List<(FamilyDimensionRecord Record, int[] Nodes)> dimensions)
        {
            bool Unplaced(int node) => double.IsNaN(_nodes[Root(node)].Stored);
            HashSet<int>? chains = null;
            for (bool placed = true; placed;)
            {
                placed = false;
                foreach (var (_, nodes) in dimensions.Where(d => d.Record.IsAlignment))
                {
                    var known = nodes.Select(Root).Where(node => !Unplaced(node)).ToList();
                    if (known.Count == 0) continue;
                    foreach (int node in nodes.Select(Root).Where(Unplaced))
                    {
                        _nodes[node].Stored = _nodes[known[0]].Stored;
                        placed = true;
                    }
                }
                if (placed) continue;
                foreach (var (record, nodes) in dimensions.Where(d => !d.Record.IsAlignment && d.Nodes.Length == 2))
                    for (int end = 0; end < 2; end++)
                    {
                        if (!Unplaced(nodes[end]) || Unplaced(nodes[1 - end])) continue;
                        // A segment retained from a chain is not a stored single-segment dimension.
                        chains ??= records.Dimensions.Where(d => d.References.Count > 2).Select(d => d.Id).ToHashSet();
                        if (chains.Contains(record.Id)) continue;
                        int axis = AxisOf(record.Axis)!.Value;
                        double way = Math.Sign(record.Axis[axis]) * Math.Abs(record.SegmentValues[0]);
                        double at = _nodes[Root(nodes[1 - end])].Stored + (end == 0 ? -way : way);
                        if (!StoresOuterFace(record.References[end], axis, at)) continue;
                        _nodes[Root(nodes[end])].Stored = at;
                        _savedHostFaces.Add(nodes[end]);
                        placed = true;
                    }
            }
            foreach (var (record, nodes) in dimensions)
                if (nodes.Any(node => double.IsNaN(_nodes[Root(node)].Stored)))
                    throw Unrecognized($"host face measured by {record.Id}");
        }

        // Whether the stored host has the whole face referred to there, as the first or the last of its faces across the axis.
        private bool StoresOuterFace(FamilyReference reference, int axis, double at)
        {
            if (reference.SubTag != -1 || _planes[reference.ElementId].Faces is not { } faces) return false;
            bool There(FamilyHostFace face) => AxisOf(face.Normal) == axis && Math.Abs(face.Origin[axis] - at) <= Tolerance;
            var referred = faces.Where(face => face.Tag == reference.GeometryTag).ToList();
            if (referred.Count == 0 || !referred.All(There)) return false;
            var across = faces.Where(face => AxisOf(face.Normal) == axis).Select(face => face.Origin[axis]).ToList();
            return Math.Abs(across.Min() - at) <= Tolerance || Math.Abs(across.Max() - at) <= Tolerance;
        }

        private void Relate(FamilyDimensionRecord dimension, int[] nodes)
        {
            double Stored(int i) => _nodes[Root(nodes[i])].Stored;
            bool Empty(int i) => Math.Abs(Stored(i + 1) - Stored(i)) <= Tolerance;
            // 1 or -1 for the way segment i runs along the axis. The axis of a dimension points from each reference to the
            // next, which still tells the way of a segment saved without a length.
            int Way(int i) => Math.Sign(Empty(i) ? dimension.Axis[AxisOf(dimension.Axis)!.Value] : Stored(i + 1) - Stored(i));
            void Hold(long? parameter, int sign, double constant, bool weak, (int Node, int Coefficient)[] terms, bool mustHold = false)
            {
                _equations.Add(new([.. terms], parameter, sign, constant, dimension.Id, weak, MustHold: mustHold));
                if (!weak) _heldCaps.UnionWith(terms.Select(term => Root(term.Node)));
            }

            int segments = dimension.SegmentFlags.Count;
            // The segments of a locked equality keep their lengths, which is more than their being equal.
            if (dimension.IsEquality && !dimension.IsLockedEquality)
            {
                for (int i = 0; i + 1 < segments; i++)
                {
                    var (first, second) = (Way(i), Way(i + 1));
                    Hold(null, 1, 0, false, [(nodes[i], -first), (nodes[i + 1], first + second), (nodes[i + 2], -second)]);
                }
                return;
            }
            for (int i = 0; i < segments; i++)
            {
                // It only measures: it holds nothing, and what it measures may not move.
                if (dimension.ParameterIds[i] is var label && records.AssumedMeasured.Contains((int)label))
                {
                    _measuredPlaces.Add((label, nodes[i], nodes[i + 1]));
                    continue;
                }
                if (StaysOnRingPlane(dimension, i))
                {
                    Hold(null, 1, Stored(i + 1) - Stored(i), false, [(nodes[i + 1], 1), (nodes[i], -1)]);
                    _ringCarried.AddRange([nodes[i], nodes[i + 1]]);
                    continue;
                }
                // Revit 2022 marks an unlocked alignment as not locked, and no type of the families it was seen in moves either
                // side, so what it holds is not known: both sides stay where they are, and a type that moves one is refused.
                if (dimension.IsAlignment && dimension.SegmentFlags[i] == FamilyRules.UnlockedSegmentFlag)
                {
                    List<int> sides = [nodes[i], nodes[i + 1]];
                    _unlocked.Add(sides);
                    _stays.Add((sides, dimension.Id, false));
                    continue;
                }
                (int, int)[] length = [(nodes[i + 1], 1), (nodes[i], -1)];
                double value = dimension.IsAlignment ? 0
                    : (Stored(i + 1) < Stored(i) ? -1 : 1) * Math.Abs(dimension.SegmentValues[i]);
                if (dimension.ParameterIds[i] is var parameter && parameter != -1)
                    Hold(parameter, Way(i), 0, false, length);
                // Held like a lock, though nothing locks it: the arc is read with its centre on a plane that stays where it is.
                else if (dimension.SegmentFlags[i] is FamilyRules.LockedSegmentFlag or FamilyRules.EqualLockedSegmentFlag || _centreOnPlane.Contains(dimension.Id))
                    Hold(null, 1, value, false, length);
                else if (!dimension.DrivenSegments.Contains(i))
                {
                    Hold(null, 1, value, true, length);
                    _shown.Add(_equations[^1]);
                }
            }
        }

        // The weak relations that unlocked dimensions make.
        private readonly List<Equation> _shown = [];

        // A line that a constraint names beyond the join of its ends (a right angle, a length, a tangent) keeps what that holds only
        // while it stays level: it may not turn.
        private bool NamedByConstraint(FamilySketchLine line) => records.Constraints.Any(c => c.SketchId == line.SketchId
            && (c.CurveId == line.Id || c.OtherCurveId == line.Id || c.Tangent is { } t && (t.FirstLineId == line.Id || t.SecondLineId == line.Id)));

        /// <summary>The places along the cross axis of the straight lines of the profiles that are drawn along an axis and that
        /// nothing keeps there (<see cref="KeepsItsAxis"/>): each is one place for both ends of the line here, as the file draws it,
        /// though Revit may turn such a line (it was seen to, to meet an unlocked dimension).</summary>
        private List<(FamilySketchLine Line, int Across, int[] Places)> FreeLines()
        {
            var profiles = FormSketches();
            var free = new List<(FamilySketchLine, int, int[])>();
            foreach (var line in _lines.Values.Where(line => line.IsStraight && profiles.Contains(line.SketchId)))
                if (Direction(line) is int along && LineSketchNormal(line.SketchId) is { } sketchNormal && AxisOf(sketchNormal) is int normal
                        && normal != along && !KeepsItsAxis(line, normal))
                {
                    int across = 3 - normal - along;
                    free.Add((line, across, turning != null && turning.ContainsKey(line.Id)
                        ? [Root(Slot(line, 0, across)), Root(Slot(line, 1, across))] : [Root(Slot(line, -1, across))]));
                }
            return free;
        }

        /// <summary>The coordinate along <paramref name="axis"/> of a sketch plane: where it is, when it follows nothing, else
        /// what it follows, as far from it as it stands.</summary>
        private int PlaneNode(FamilyReference? host, double origin, int axis, int source)
        {
            if (host is not { } followedReference) return Add(origin, anchored: true);
            if (StandsOnMovingSketchPlane(followedReference, axis)) throw Unsupported($"sketch plane of {source}");
            int followed = Resolve(followedReference, axis, source);
            if (double.IsNaN(_nodes[followed].Stored)) _nodes[followed].Stored = origin;
            int plane = Add(origin);
            _equations.Add(new([(plane, 1), (followed, -1)], null, 1, origin - _nodes[followed].Stored, source, false));
            return plane;
        }

        /// <summary>The places of the forms kept as the file stores them: the plane of the sketch (the ends of an extrusion), both ends
        /// of every curve of it on the two axes of that plane, the centre and the radius of an arc and the centre and the semi-axes
        /// of an ellipse. Every relation that reaches one of them is read as for any other form; the form is drawn as stored only in a
        /// type that leaves all of them where the file has them (<see cref="FamilyStoredPlaces"/>).</summary>
        private void PlaceStored()
        {
            foreach (var form in _storedForms.Values)
            {
                var places = new List<int>();
                foreach (int sketch in form.Sketches)
                {
                    // The sketch plane of an extrusion or a revolution is the one coordinate its curves have along its
                    // normal; the curves of a sweep are placed in all three.
                    int? normal = null;
                    var lines = _lines.Values.Where(line => line.SketchId == sketch).ToList();
                    if (form.Sweep == null)
                    {
                        normal = AxisOf(form.Extrusion?.PlaneNormal ?? form.Revolution!.PlaneNormal)
                            ?? throw new Refused(form.Why.Code, form.Why.Detail);
                        if (form.Extrusion is { } extrusion)
                        {
                            var (low, high, _) = PlaceCaps(extrusion, normal.Value);
                            places.AddRange([low, high]);
                        }
                        else if (form.Revolution is { } revolution)
                        {
                            int plane = RevolutionPlane(revolution, normal.Value);
                            PlaceArcPlane(sketch, normal.Value, plane, form.Id);
                            places.Add(plane);
                        }
                    }
                    foreach (var line in lines)
                    {
                        foreach (int axis in Enumerable.Range(0, 3).Where(axis => axis != normal))
                        {
                            places.AddRange([Slot(line, 0, axis), Slot(line, 1, axis)]);
                            if (line.Arc != null || line.Ellipse != null) places.Add(Centre(line, axis));
                        }
                        if (line.Arc != null) places.Add(Radius(line));
                        if (line.Ellipse is { } ellipse)
                            foreach (var (which, semi) in new[] { (false, ellipse.XRadius), (true, ellipse.YRadius) })
                            {
                                int node = Keyed(("semiaxis", line.CircleId ?? line.Id, which), semi, line.CircleId ?? line.Id);
                                _nodes[node].Length = true;
                                places.Add(node);
                            }
                    }
                }
                // A path picked from the edges of a cap follows that cap and the curves it copies, so those are places of the sweep too.
                foreach (var curve in form.Sweep?.Path ?? [])
                {
                    if (!records.EdgeCopies.TryGetValue(curve.LineId, out var copy)) continue;
                    if (!_extrusions.TryGetValue(copy.ExtrusionId, out var owner) || owner.Blend != null
                        || !_lines.TryGetValue(copy.SourceLine, out var source))
                        throw new Refused(form.Why.Code, form.Why.Detail);
                    int across = AxisOf(owner.PlaneNormal)!.Value;
                    places.Add(Cap(owner, copy.EndCap));
                    foreach (int axis in Enumerable.Range(0, 3).Where(axis => axis != across))
                    {
                        places.AddRange([Slot(source, 0, axis), Slot(source, 1, axis)]);
                        if (source.Arc != null || source.Ellipse != null) places.Add(Centre(source, axis));
                    }
                    if (source.Arc != null) places.Add(Radius(source));
                }
                _storedPlaces[form.Id] = [.. places.Select(Root).Distinct()];
            }
        }

        /// <summary>The coordinates of the two ends of an extrusion, the lower one first, and the relations that place them
        /// from the sketch plane. An end that a strong relation holds keeps no offset of its own.</summary>
        private (int Low, int High, bool Swapped) PlaceCaps(FamilyExtrusionRecord extrusion, int axis)
        {
            int way = Math.Sign(extrusion.PlaneNormal[axis]);
            if (extrusion.Blend?.Swept is { } swept)
            {
                // The profiles of a swept blend stand at the ends of its path line, and each sketch plane is where its profile is.
                int first = Cap(extrusion, false), last = Cap(extrusion, true);
                foreach (var (cap, sketch, lineEnd) in new[] { (first, extrusion.SketchId, swept.StartEnd), (last, extrusion.Blend.TopSketchId, 1 - swept.StartEnd) })
                {
                    int stands = Slot(_lines[swept.LineId], lineEnd, axis);
                    _equations.Add(new([(cap, 1), (stands, -1)], null, 1, _nodes[cap].Stored - _nodes[stands].Stored, extrusion.Id, false));
                    PlaceArcPlane(sketch, axis, cap, extrusion.Id);
                }
                return _nodes[first].Stored <= _nodes[last].Stored ? (first, last, false) : (last, first, true);
            }
            int plane = PlaneNode(extrusion.PlaneHost, extrusion.PlaneOrigin[axis], axis, extrusion.Id);
            PlaceArcPlane(extrusion.SketchId, axis, plane, extrusion.Id);

            int start = Cap(extrusion, false), end = Cap(extrusion, true);
            bool grouped = _groupedForms.TryGetValue(extrusion.Id, out var group);
            if (grouped) HoldGroupCoordinate(group.Group, plane, group.Translation[axis]);
            bool blend = extrusion.Blend != null;
            foreach (var (cap, offset, property) in new[]
            {
                (start, extrusion.Start, blend ? BuiltInParameter.BLEND_START_PARAM : BuiltInParameter.EXTRUSION_START_PARAM),
                (end, extrusion.End, blend ? BuiltInParameter.BLEND_END_PARAM : BuiltInParameter.EXTRUSION_END_PARAM),
            })
            {
                long? bound = records.Associations.Where(a => a.ElementId == extrusion.Id
                    && a.ElementPropertyId == (long)property).Select(a => (long?)a.FamilyParameterId).FirstOrDefault();
                if (grouped && (!group.Alone || _heldCaps.Contains(cap)))
                    HoldGroupCoordinate(group.Group, cap, group.Translation[axis]);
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
                var previous = extrusion.ProfileCurves[loop[(i + loop.Count - 1) % loop.Count]];
                var curve = extrusion.ProfileCurves[loop[i]];
                var line = _lines[curve.LineId];
                // The corner is where the previous curve stops and this one starts; of two curves that join at both ends,
                // only the join between those two ends is it.
                bool joined = Joined(previous, curve);
                var corner = curve.Reversed ? line.End : line.Start;
                return Enumerable.Range(0, 3).Select(c =>
                {
                    if (c == axis) return -1;
                    if (joined) return Slot(_lines[previous.LineId], previous.Reversed ? 0 : 1, c);
                    int node = Add(corner[c]);
                    if (_groupedForms.TryGetValue(extrusion.Id, out var group))
                        HoldGroupCoordinate(group.Group, node, group.Translation[c]);
                    return node;
                }).ToArray();
            }).ToArray())];

        // The centre places of the group whose oldest element is a full circle with a labelled radial dimension, when the group
        // is that circle alone: its centre and the quadrant points the radius puts from it. Null for any other group.
        private List<int>? CircleCentre(List<int> group, int oldest)
        {
            if (!_halved.Contains(oldest) || !_lines.TryGetValue(oldest, out var circle) || circle.Arc == null
                || !(records.RadialDimensions ?? []).Any(radial => radial.Arc.ElementId == oldest && radial.ParameterId != -1 && !radial.Driven)
                || !_keys.TryGetValue(("radius", circle.CircleId ?? circle.Id), out int radius)) return null;
            var quadrants = _equations.Where(equation => equation.Terms.Count == 3 && Root(equation.Terms[2].Node) == Root(radius)).ToList();
            var centres = quadrants.Select(equation => Root(equation.Terms[1].Node)).ToHashSet();
            var ends = quadrants.Select(equation => Root(equation.Terms[0].Node)).ToHashSet();
            return group.All(node => centres.Contains(Root(node)) || ends.Contains(Root(node)))
                ? [.. group.Where(node => centres.Contains(Root(node)))] : null;
        }

        // A group of related coordinates without a level or a pinned plane is held by its oldest element, when that is a
        // centre or origin plane or a host. A host face a saved length placed holds its group as well, but takes that from
        // no such element: what moves one against the other is not computed. Any other group stays where it is stored, held by
        // its oldest element, in the types that leave it so; a type that moves it is refused unless that element is of a kind
        // Revit was seen to hold it (see FamilyStay).
        private void Anchor(IEnumerable<int> shown)
        {
            // A loose element counts among the elements of the plane a left-out dimension places it on: older than what holds
            // the group otherwise, it would hold that plane, which is not computed.
            foreach (var (element, plane) in _placedLoose)
                if (_keys.TryGetValue(("datum", plane), out int datum)) _nodes[Root(datum)].Elements.Add(element);
            var parent = new Dictionary<int, int>();
            int Find(int node) => FindGroup(parent, node);
            foreach (var part in _equations.SelectMany(Parts))
            {
                var places = part.Select(term => Root(term.Node)).Where(node => !_nodes[node].Length).ToList();
                if (places.Count == 0) continue;
                int first = Find(places[0]);
                foreach (int node in places) parent[Find(node)] = Find(first);
            }
            // An end of an arc of any turn hangs from its centre along each axis, as the equations of one of quarters tie them.
            foreach (var end in _arcEnds)
                foreach (var (place, centre) in new[] { (end.U, end.CentreU), (end.V, end.CentreV) })
                    parent[Find(Root(place))] = Find(Root(centre));
            var used = shown.Select(node => Find(Root(node))).ToHashSet();
            var hostFaces = _savedHostFaces.Select(Root).ToHashSet();
            var groups = parent.Keys.ToList().GroupBy(Find).ToDictionary(group => group.Key, group => group.ToList());
            var held = new List<(List<int> Nodes, int Oldest)>();
            foreach (var group in groups.Where(g => used.Contains(g.Key) && g.Value.Count > 1).Select(g => g.Value))
            {
                if (group.Any(node => _nodes[node].Anchored)) continue;
                var elements = group.SelectMany(node => _nodes[node].Elements).ToList();
                if (elements.Count == 0) continue;
                // Wide IDs get descending local keys, not creation order.
                int oldest = elements.MinBy(key => records.SourceIds.GetValueOrDefault(key, (long)key));
                bool holds = _planes.TryGetValue(oldest, out var plane) && (plane.Origin.Length == 0
                    || FamilyRules.IsCentreReferenceName(plane.ReferenceName) || plane.DefinesOrigin);
                if (!holds && group.Any(hostFaces.Contains)) continue;
                if (holds)
                    foreach (int node in group.Where(node => _nodes[node].Elements.Contains(oldest)))
                        _nodes[node].Anchored = true;
                else held.Add((group, oldest));
            }
            // A group a place along a direction settles stays free of an anchor of its own: the two others hold it.
            var settled = new HashSet<int>();
            bool Settled(int key) => settled.Contains(key) || groups[key].Any(node => _nodes[node].Anchored);
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var mixed in _equations.Where(equation => equation.IsMixed))
                    if (mixed.Terms.Select(term => Find(Root(term.Node))).Distinct().Where(key => !Settled(key)).ToList() is [var open])
                        changed |= settled.Add(open);
            }
            // Revit held the oldest element of such a group where the file stores it, when that was an ordinary reference plane or a
            // straight line of a sketch of its own that holds no form (the Revit API called the one compared a model line; the file
            // does not tell it from a reference line, and none was compared), in every type of the families it was compared with,
            // and moved the rest of the group. Any other oldest element, a face splitter's line among them, is not established to
            // hold it. A sketch of a form no type draws holds a form all the same: none of its lines was compared.
            var profiles = FormSketches();
            var undrawn = UndrawnFormSketches();
            profiles.UnionWith(undrawn.Sketches);
            // Revit kept the start of the straight path of a swept blend where the file has it, whatever its length did (the types of a
            // family compared, the branch of its swept blends).
            bool Verified(int oldest) => _planes.ContainsKey(oldest)
                || records.Extrusions.Any(extrusion => extrusion.Blend?.Swept?.LineId == oldest)
                || _lines.TryGetValue(oldest, out var line) && line.IsStraight && line.SketchId > 0 && !profiles.Contains(line.SketchId)
                    && !undrawn.Lines.Contains(line.Id) && !_splitters.ContainsValue(line.Id);
            var candidates = held.Where(stay => !settled.Contains(Find(stay.Nodes[0]))).ToList();
            // A group the other strong relations place, with the other candidates held where they are, is placed by them whichever
            // element Revit holds: nothing is left for a holder to decide, and holding one would only contradict a type that
            // sizes it (a regular polygon whose sides are all measured and kept at their slopes). It does not depend on the values.
            var holders = candidates.Select(stay => stay.Nodes.Where(node => _nodes[node].Elements.Contains(stay.Oldest)).ToHashSet()).ToList();
            var placedBy = new HashSet<int>();
            // Only the relations the places of a candidate are connected to through free places can determine it: another group's
            // relations do not, and eliminating them again for each candidate would cost the whole family for every group. The
            // relations are the strong ones, in the places they refer to, as the candidate test takes them.
            var roots = new int[_nodes.Count];
            for (int node = 0; node < roots.Length; node++) roots[node] = Root(node);
            var strong = _equations.Where(e => !e.IsWeak && !e.IsAssumed).Select(e => new FamilyEquation(
                [.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine)).ToList();
            var equationPlaces = strong.Select(e => e.Terms.Select(term => term.Variable).Distinct().ToArray()).ToList();
            var incident = new List<int>[_nodes.Count];
            for (int e = 0; e < strong.Count; e++)
                foreach (int place in equationPlaces[e])
                    (incident[place] ??= []).Add(e);
            var otherHolders = new int[_nodes.Count];
            int mark = 0;
            for (int i = 0; i < candidates.Count; i++)
                if (PlacedWithout(i)) placedBy.Add(i);
            bool PlacedWithout(int candidate)
            {
                mark++;
                for (int i = 0; i < holders.Count; i++)
                    if (i != candidate && !placedBy.Contains(i))
                        foreach (int node in holders[i]) otherHolders[roots[node]] = mark;
                bool Anchored(int root) => _nodes[root].Anchored || otherHolders[root] == mark;
                var asked = candidates[candidate].Nodes.Select(node => roots[node]).Distinct().ToList();
                var (model, queries) = ConnectedPlaces(asked, Anchored);
                return !Undetermined(model, queries);
            }
            (FamilyModel Model, int[] Queries) ConnectedPlaces(List<int> asked, Func<int, bool> anchored)
            {
                var reachable = new HashSet<int>();
                var pending = new Queue<int>();
                foreach (int root in asked)
                    if (reachable.Add(root) && !anchored(root)) pending.Enqueue(root);
                var connected = new List<int>();
                var seen = new HashSet<int>();
                while (pending.Count > 0)
                {
                    if (incident[pending.Dequeue()] is not { } touching) continue;
                    foreach (int e in touching)
                    {
                        if (!seen.Add(e)) continue;
                        connected.Add(e);
                        foreach (int next in equationPlaces[e])
                            if (reachable.Add(next) && !anchored(next)) pending.Enqueue(next);
                    }
                }
                connected.Sort();
                // The component alone, with its places in the order they have, so that the test does not carry the places and
                // relations of every other group.
                var componentPlaces = connected.SelectMany(e => equationPlaces[e]).Concat(asked).Distinct().OrderBy(place => place).ToList();
                var index = new Dictionary<int, int>(componentPlaces.Count);
                for (int i = 0; i < componentPlaces.Count; i++) index[componentPlaces[i]] = i;
                var variables = componentPlaces.Select(place => new FamilyVariable(_nodes[place].Stored, anchored(place))).ToList();
                var equations = connected.Select(e => strong[e] with
                {
                    Terms = [.. strong[e].Terms.Select(term => new FamilyTerm(index[term.Variable], term.Coefficient))],
                }).ToList();
                return (new FamilyModel(variables, equations, []), [.. asked.Select(root => index[root])]);
            }
            var followed = new HashSet<int>();
            for (int i = 0; i < candidates.Count; i++)
            {
                if (placedBy.Contains(i)) continue;
                var (group, oldest) = candidates[i];
                // A face of a profile of a loaded family is placed by the profile as it is laid into the host (Lay): a group holding one
                // whose oldest element is the sweep that owns the face, and that no checked element holds, follows the profile in every
                // type instead of staying where it is stored. Another unchecked oldest element (the line of another form, say) is not
                // shown to give way to it, so that group keeps its stay.
                if (!Verified(oldest) && group.Any(node => _laidFaces.Any(face => face.Sweep == oldest && Root(face.Node) == Root(node))))
                {
                    followed.UnionWith(group.Select(Root));
                    continue;
                }
                // A circle whose diameter or radius is labelled stays by its centre: its quadrant points follow the label, and
                // holding them too would contradict every type that gives it another one.
                if (CircleCentre(group, oldest) is { } centre) group = centre;
                foreach (int node in group.Where(node => _nodes[node].Elements.Contains(oldest)))
                    _nodes[node].Anchored = true;
                // A side whose slope a label gives cannot stay where the file has it in a type that turns it: which of its runs,
                // or its length, Revit then keeps was not established. Its ends stay along both axes of its sketch, unverified, so
                // such a type is refused.
                if (_turningSlopes.Contains(oldest) && LineSketchNormal(_lines[oldest].SketchId) is { } normal
                    && AxisOf(normal) is int across)
                {
                    var line = _lines[oldest];
                    var ends = Enumerable.Range(0, 3).Where(axis => axis != across)
                        .SelectMany(axis => new[] { Root(Slot(line, 0, axis)), Root(Slot(line, 1, axis)) });
                    _stays.Add(([.. group.Union(ends)], oldest, false));
                }
                else _stays.Add(([.. group], oldest, Verified(oldest)));
            }
            // The sides of an unlocked alignment that other strong relations place go where those put them: nothing is left for
            // the alignment to hold. All sides are asked in one pass: many alignments can hang from the same free place, and
            // solving for each would eliminate its relations again every time.
            if (_unlocked.Count > 0)
            {
                var asked = _stays.Where(stay => _unlocked.Contains(stay.Nodes) && stay.Nodes.All(node => incident[roots[node]] != null))
                    .SelectMany(stay => stay.Nodes).Select(node => roots[node]).Distinct().ToList();
                if (asked.Count > 0)
                {
                    var (places, queries) = ConnectedPlaces(asked, root => _nodes[root].Anchored);
                    var any = places.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.TrigParameterId }).OfType<long>()
                        .Distinct().ToDictionary(id => id, _ => 0.0);
                    var determined = FamilySolver.Determined(places, any, queries);
                    var determinedRoots = asked.Where((_, i) => determined.Contains(queries[i])).ToHashSet();
                    _stays.RemoveAll(stay => _unlocked.Contains(stay.Nodes) && stay.Nodes.All(node => determinedRoots.Contains(roots[node])));
                }
            }
            // What stays only for want of a relation that holds it would stay by the left-out dimension too, or move with it.
            // A group that follows a profile is placed by it, not by what holds it where it is stored: the dimension may still be what moves it.
            var staying = _stays.SelectMany(stay => stay.Nodes).Select(Root).Concat(followed).ToHashSet();
            foreach (var (dimension, connector, plane) in _centred)
                if (_keys.TryGetValue(("datum", plane), out int datum) && staying.Contains(Root(datum)))
                    throw Unrecognized($"reference of {Text(dimension)} to element {connector}");
            CheckDrawings();
            CheckLeftOut();
            // The host stays where it is.
            foreach (int node in hostFaces) _nodes[node].Anchored = true;
        }

        /// <summary>A drawing (<see cref="Drawing"/>) gives way to its labels only where the relations place everything it names outside
        /// itself without it, and nothing of that stays only because no relation holds it: a label of the drawing could move that.</summary>
        private void CheckDrawings()
        {
            if (_drawingLines.Count == 0 && _pressSketches.Count == 0) return;
            var own = Enumerable.Range(0, _nodes.Count).Where(node => _nodes[node].Elements.Any(_drawingLines.Contains)).Select(Root).ToHashSet();
            var (placed, placedLine) = PlacementWithout(own);
            // The sketch of the line of a leg (ReadPressSketch) has no node: what it names is placed by the relations of the model.
            foreach (int sketch in _drawingSketches.Concat(_pressSketches))
                foreach (var reference in Naming(sketch).SelectMany(references => references)
                    .Where(r => !_drawingLines.Contains(r.ElementId) && !(_lines.TryGetValue(r.ElementId, out var drawn) && drawn.SketchId == sketch)))
                    if (!Stands(reference, placed, placedLine))
                        throw Unrecognized($"{TangentJoin} of sketch {sketch}");
        }

        /// <summary>What an instance no type shows is placed by (<see cref="FamilyRecords.LeftOut"/>) is placed without it: each
        /// plane it names stays or is placed by the other relations, and each line has its place from them. A relation of the
        /// instance could otherwise move what it names.</summary>
        private void CheckLeftOut()
        {
            if (records.LeftOut.Count == 0) return;
            var (placed, placedLine) = PlacementWithout([]);
            foreach (var (relation, reference) in records.LeftOut)
                if (!Stands(reference, placed, placedLine)) throw Unrecognized($"reference of {Text(relation)} to element {reference.ElementId}");
        }

        /// <summary>Whether what a reference names stands where it does without the relations left out: a plane that stays, or whose
        /// place the others give; a line of the model whose place they give.</summary>
        private bool Stands(FamilyReference reference, Func<int[], bool> placed, Func<FamilySketchLine, int, bool> placedLine) =>
            _planes.TryGetValue(reference.ElementId, out var plane)
                ? plane.Stays || _keys.TryGetValue(("datum", plane.ElementId), out int datum) && placed([datum])
                : _lines.TryGetValue(reference.ElementId, out var line) && reference is { GeometryTag: 0, SubTag: -1 or 0 or 1 }
                    && (placedLine(line, reference.SubTag) || _pressSketches.Contains(line.SketchId) && PressPlaced(line, placed));

        /// <summary>Whether the sketch of a reference line (<see cref="ReadPressSketch"/>) places the line by itself, from planes
        /// that stand without the relations asked about (see <see cref="FamilyPressSketch"/>).</summary>
        private bool PressPlaced(FamilySketchLine line, Func<int[], bool> placed) =>
            LineSketchNormal(line.SketchId) is { } normal && FamilyPressSketch.PlacedLines(
                [.. _lines.Values.Where(other => other.SketchId == line.SketchId)], normal, records, [.. Angles],
                plane => _planes.TryGetValue(plane, out var found) && found.Normal.Length == 3
                    && (found.Stays || _keys.TryGetValue(("datum", plane), out int datum) && placed([datum])) ? found.Normal : null).Contains(line.Id);

        /// <summary>The model of the relations that stay, without those of the nodes in <paramref name="own"/>, and what it places: a
        /// set of nodes, and an end of a line or the line as a whole. A place no relation names is none the model has.</summary>
        private (Func<int[], bool> Placed, Func<FamilySketchLine, int, bool> PlacedLine) PlacementWithout(HashSet<int> own)
        {
            var staying = _stays.SelectMany(stay => stay.Nodes).Select(Root).ToHashSet();
            var without = new FamilyModel([.. Enumerable.Range(0, _nodes.Count).Select(node => new FamilyVariable(_nodes[node].Stored,
                    _nodes[Root(node)].Anchored && !staying.Contains(Root(node)) && !own.Contains(Root(node))))],
                [.. _equations.Where(e => (!e.IsWeak || e.IsGuide) && !e.IsAssumed && !e.Terms.Any(term => own.Contains(Root(term.Node))))
                    .Select(e => new FamilyEquation([.. e.Terms.Select(term => new FamilyTerm(Root(term.Node), term.Coefficient))],
                        e.Parameter, e.Sign, e.Constant, e.Source, SlopeParameterId: e.SlopeParameter, SlopeObtuse: e.SlopeObtuse, SlopeFunction: e.SlopeFunction, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine))], []);
            bool Placed(params int[] nodes) => nodes.All(node => node < without.Variables.Count) && !Undetermined(without, [.. nodes.Select(Root)]);
            bool PlacedLine(FamilySketchLine line, int end)
            {
                // The arc a sketch follows is placed where its centre and its radius are.
                if (line.Arc != null)
                    return end == -1 && _radialTurns.Any(turn => turn.Arc.Id == line.Id) && AxisOf(Normal(line.Arc)) is int normalAxis
                        && Placed(Centre(line, (normalAxis + 1) % 3), Centre(line, (normalAxis + 2) % 3), Radius(line));
                if (!line.IsStraight || LineSketchNormal(line.SketchId) is not { } normal || AxisOf(normal) is not int square) return false;
                int u = (square + 1) % 3, v = (square + 2) % 3;
                if (end == -1 && Direction(line) is int along) return along != square && Placed(Slot(line, -1, 3 - square - along));
                bool PlacedEnd(int at) => Placed(Slot(line, at, u), Slot(line, at, v));
                // A line along no axis is where one point of it is, as long as it keeps its slope.
                return end >= 0 ? PlacedEnd(end) : PlacedEnd(0) && (PlacedEnd(1) || _heldSlopes.Contains(line.Id));
            }
            return (Placed, PlacedLine);
        }

        private FamilyModel Assemble(Dictionary<int, int> axes, Dictionary<int, (int Low, int High, bool Swapped)> caps,
            Dictionary<int, int[][][]> vertices, Dictionary<int, (int Axis, int Normal)> turns,
            Dictionary<int, (int Plane, int AxisPosition, int[][][] Corners, int AxisAlong)> placed, Dictionary<int, PlacedSweep> swept,
            Dictionary<int, int[]> origins)
        {
            _laidStays.Clear();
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
            // Until here a slope of a guide line ties what it runs between, so that nothing it could place is taken for unheld (see
            // Anchor). The model is solved without it.
            _guides.AddRange(_equations.Where(equation => equation.IsGuide));
            _equations.RemoveAll(equation => equation.IsGuide);
            var equations = _equations.Select(e => new FamilyEquation(
                [.. e.Terms.Select(term => new FamilyTerm(Variable(term.Node), term.Coefficient))],
                e.Parameter, e.Sign, e.Constant, e.Source, e.IsWeak, e.IsOffset, e.MustHold, e.WorkPlane, e.SlopeParameter,
                e.SlopeObtuse, TrigParameterId: e.TrigParameter, TrigSine: e.TrigSine, Level: e.IsLevel, KeepsShape: e.KeepsShape, SlopeFunction: e.SlopeFunction)).ToList();

            // An arc of a profile in the plane square to the axis, run from its end when the loop runs it that way. One of any turn
            // runs between the corners of the loop (Quarters 0).
            FamilyArcSegment Segment(FamilySketchLine line, int axis, bool reversed, int facets)
            {
                if (_anyTurn.Contains(line.Id))
                {
                    int turn = AnyTurn(line, axis).Way;
                    return new(Variable(Centre(line, (axis + 1) % 3)), Variable(Centre(line, (axis + 2) % 3)), Variable(Radius(line)),
                        reversed ? -turn : turn, 0, 0, facets);
                }
                var shape = Shape(line, axis);
                var (start, way) = reversed ? (shape.EndDirection, -shape.Way) : (shape.StartDirection, shape.Way);
                return new(Variable(Centre(line, (axis + 1) % 3)), Variable(Centre(line, (axis + 2) % 3)),
                    Variable(Radius(line)), way, Quarter(start), shape.Quarters, facets);
            }
            static int Quarter((int U, int V) start) => start switch { (1, 0) => 0, (0, 1) => 1, (-1, 0) => 2, _ => 3 };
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
                int axis = axes[extrusion.Id];
                FamilyArcSegment? Arc(int key)
                {
                    var curve = extrusion.ProfileCurves[key];
                    var line = _lines[curve.LineId];
                    bool ellipse = _ellipses.Contains(line.Id);
                    if (line.Arc == null && !ellipse) return null;
                    // The file stores a curved side as a row of flat faces, as many as its face tag has faces; an arc of a blend has
                    // facets of its own, which the faces of its side meet.
                    int? recorded = extrusion.Blend != null ? extrusion.Blend.ArcFacets?.GetValueOrDefault(key)
                        : extrusion.FaceHistory.Where(face => face.Value is [3, var drawn] && drawn == key)
                            .Select(face => extrusion.FaceFacets?.GetValueOrDefault(face.Key)).FirstOrDefault(count => count > 0);
                    if (ellipse)
                    {
                        // As for a revolution: cut at equal steps of its angle, from the end that the loop runs it from.
                        var shape = EllipseShape(line, axis)!;
                        var (start, way) = curve.Reversed ? (shape.EndDirection, -shape.Way) : (shape.StartDirection, shape.Way);
                        return new FamilyArcSegment(Variable(Centre(line, (axis + 1) % 3)), Variable(Centre(line, (axis + 2) % 3)),
                            Variable(SemiAxis(line, (axis + 1) % 3)), way, Quarter(start), shape.Quarters,
                            recorded is > 0 and int cut ? cut : 3 * shape.Quarters)
                        {
                            RadiusV = Variable(SemiAxis(line, (axis + 2) % 3)),
                        };
                    }
                    return Segment(line, axis, curve.Reversed, recorded is > 0 and int stored ? stored : 3 * Quarters(line, axis));
                }
                IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? arcs = !extrusion.Loops.Any(loop => loop.Any(key => Arc(key) != null))
                    ? null : [.. extrusion.Loops.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(Arc)])];
                // The profile at the start of a blend is the lower one: its top when its end is below its start.
                FamilyBlend? blend = null;
                if (extrusion.Blend is { } other)
                {
                    var (first, second) = swapped ? (1, 0) : (0, 1);
                    blend = new(loops[second], arcs?[second], swapped ? other.TopInward : other.BottomInward,
                        swapped ? other.BottomInward : other.TopInward)
                    {
                        Steps = other.Steps?.Select(step => !swapped ? step : step.Across >= 0 ? step with { Segment = step.Across, Across = step.Segment }
                            : step with { OnStart = !step.OnStart }).ToList(),
                    };
                    loops = [loops[first]];
                    if (arcs != null) arcs = [arcs[first]];
                }
                long? materialParameter = Bound(BuiltInParameter.MATERIAL_ID_PARAM);
                return new FamilyExtrusion(extrusion.Id, loops, axis, lower, Variable(high),
                    Materials(extrusion, records.CutForms.ContainsKey(extrusion.Id) ? CutFormMaterials(extrusion)
                        // Never drawn: what a cut adds to the faces of the stand-in has no material to give.
                        : records.StandIns.Contains(extrusion.Id) ? extrusion.FaceMaterials.Where(pair => extrusion.FaceHistory.ContainsKey(pair.Key))
                        : extrusion.FaceMaterials, swapped), materialParameter, Bound(BuiltInParameter.IS_VISIBLE_PARAM), arcs)
                {
                    Paint = materialParameter == null ? null : Paint(extrusion, swapped),
                    Blend = blend,
                    Lean = LeanOf(extrusion.Id),
                };
            }).ToList();
            var revolutions = _revolutions.Values.Select(revolution =>
            {
                var (axis, normal) = turns[revolution.Id];
                var (plane, axisPosition, corners, axisAlong) = placed[revolution.Id];
                var loops = corners.Select(loop => (IReadOnlyList<FamilyVertex>)loop
                    .Select(corner => new FamilyVertex(Variable(corner[0]), Variable(corner[1]), Variable(corner[2]))).ToList()).ToList();
                FamilyArcSegment? Arc(FamilyProfileCurve curve)
                {
                    var line = _lines[curve.LineId];
                    // Along the profile a quarter turn has the facets of one of a whole turn, so a circle is cut alike both ways; a
                    // quarter of an ellipse as one of a circle.
                    int quarter = (int)Math.Ceiling(FamilyRevolutionBuilder.Facets / 4.0);
                    if (_ellipses.Contains(line.Id))
                    {
                        var shape = EllipseShape(line, normal)!;
                        var (start, way) = curve.Reversed ? (shape.EndDirection, -shape.Way) : (shape.StartDirection, shape.Way);
                        return new FamilyArcSegment(Variable(Centre(line, (normal + 1) % 3)), Variable(Centre(line, (normal + 2) % 3)),
                            Variable(SemiAxis(line, (normal + 1) % 3)), way, Quarter(start), shape.Quarters, shape.Quarters * quarter)
                        {
                            RadiusV = Variable(SemiAxis(line, (normal + 2) % 3)),
                        };
                    }
                    return line.Arc == null ? null : Segment(line, normal, curve.Reversed, Quarters(line, normal) * quarter);
                }
                IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? arcs = !Curves(revolution).Any(line => line.Arc != null || line.Ellipse != null)
                    ? null : [.. revolution.Loops.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(Arc)])];
                // Revit turns a profile by a positive angle away from the side the normal of its sketch plane points to, whichever
                // way the axis line runs: so do the stored faces of every part turn of the corpus. A type turns from the angle the
                // file stores to the one a parameter gives, so a whole turn keeps them where one does.
                long? startParameter = BoundOf(revolution.Id, BuiltInParameter.REVOLUTION_START_ANGLE);
                long? endParameter = BoundOf(revolution.Id, BuiltInParameter.REVOLUTION_END_ANGLE);
                bool whole = Math.Abs(Math.Abs(revolution.EndAngle - revolution.StartAngle) - 2 * Math.PI) <= Tolerance
                    && startParameter == null && endParameter == null;
                int towards = -Math.Sign(revolution.PlaneNormal[normal]);
                return new FamilyRevolution(revolution.Id, loops, axis, normal, Variable(axisPosition), Variable(plane),
                    new Dictionary<FamilyFaceKey, int>(), BoundOf(revolution.Id, BuiltInParameter.MATERIAL_ID_PARAM),
                    BoundOf(revolution.Id, BuiltInParameter.IS_VISIBLE_PARAM), arcs)
                {
                    StartAngle = whole ? 0 : towards * revolution.StartAngle,
                    EndAngle = whole ? 2 * Math.PI : towards * revolution.EndAngle,
                    StartAngleParameterId = startParameter, EndAngleParameterId = endParameter, Sense = towards,
                    Lean = _axisLean.GetValueOrDefault(revolution.Id), AxisAlong = axisAlong < 0 ? -1 : Variable(axisAlong),
                    Gaps = [.. _openCorners.Where(corner => corner.Revolution == revolution.Id).Select(corner => new FamilyGap(
                        new(Variable(corner.Stop[0]), Variable(corner.Stop[1]), Variable(corner.Stop[2])),
                        new(Variable(corner.Start[0]), Variable(corner.Start[1]), Variable(corner.Start[2]))))],
                };
            }).ToList();
            var sweeps = (records.Sweeps ?? []).Where(sweep => !_rings.ContainsKey(sweep.Id)).Select(sweep =>
            {
                var shape = _shapes[sweep.Id];
                var (path, loops, gaps, bends, turnNodes) = swept[sweep.Id];
                FamilyVertex Corner(int[] corner)
                {
                    int Component(int axis) => corner[axis] < 0 ? -1 : Variable(corner[axis]);
                    return new FamilyVertex(Component(0), Component(1), Component(2));
                }
                FamilyArcSegment? Arc(FamilyProfileCurve curve)
                {
                    var line = _lines[curve.LineId];
                    if (line.Arc == null && !_ellipses.Contains(line.Id)) return null;
                    // The file stores a curved side as a row of flat faces, as many as its face tag has faces, and the arc is cut alike
                    // along every segment of the path. Along an arc of the path a tag has the faces of that row for every division
                    // of the arc, which it does not say how many are: the faces say (see FamilySweepBuilder.Cut), and the tag does not
                    // count. Without faces stored for it, it cuts each quarter into three.
                    var stored = sweep.SideFaces.Where(face => face.Value.ProfileLine == curve.LineId
                            && !(_lines.TryGetValue(face.Value.PathLine, out var along) && along.Arc != null))
                        .Select(face => sweep.FaceFacets?.GetValueOrDefault(face.Key) ?? 0).Where(count => count > 0).Distinct().ToList();
                    // A tag along a leg that ends at a mitre across the leg has strips besides its facets: the facets are what the tag with
                    // fewest faces has, which the stored faces then prove or refuse (see FamilySweepBuilder.Tiled).
                    if (stored.Count > 1 && shape.Pointed.Count > 0) stored = [stored.Min()];
                    if (stored.Count > 1) throw Unsupported($"facets of curve {curve.LineId} of sweep {sweep.Id}");
                    if (_ellipses.Contains(line.Id))
                    {
                        // Cut at equal steps of its angle, from the end the loop runs it from.
                        var oval = EllipseShape(line, shape.Along)!;
                        var (start, way) = curve.Reversed ? (oval.EndDirection, -oval.Way) : (oval.StartDirection, oval.Way);
                        return new FamilyArcSegment(Variable(Centre(line, (shape.Along + 1) % 3)), Variable(Centre(line, (shape.Along + 2) % 3)),
                            Variable(SemiAxis(line, (shape.Along + 1) % 3)), way, Quarter(start), oval.Quarters, stored.FirstOrDefault(3 * oval.Quarters))
                        {
                            RadiusV = Variable(SemiAxis(line, (shape.Along + 2) % 3)),
                        };
                    }
                    return Segment(line, shape.Along, curve.Reversed, stored.FirstOrDefault(3 * Quarters(line, shape.Along)));
                }
                IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? arcs = !Curves(sweep).Any(line => line.Arc != null || line.Ellipse != null)
                    ? null : [.. sweep.Loops.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(Arc)])];
                var corners = path.Select(Corner).ToList();
                var outlines = loops.Select(loop => (IReadOnlyList<FamilyVertex>)loop.Select(Corner).ToList()).ToList();
                if (sweep.Loaded != null) (outlines, arcs) = Lay(sweep, variables, equations, Variable);
                // How the arcs of any other path are cut into segments is not known.
                if (sweep.MaxSegment > 0 && turnNodes is null) throw Unsupported($"segmented path of sweep {sweep.Id}");
                return new FamilySweep(sweep.Id, shape.Normal, corners, shape.Steps, sweep.Closed, shape.On, outlines,
                    BoundOf(sweep.Id, BuiltInParameter.MATERIAL_ID_PARAM), BoundOf(sweep.Id, BuiltInParameter.IS_VISIBLE_PARAM), arcs)
                {
                    Gaps = [.. gaps.Select(gap => new FamilyGap(Corner(gap.First), Corner(gap.Second))), .. _laidGaps.GetValueOrDefault(sweep.Id) ?? []],
                    Lean = LeanOf(sweep.Id),
                    ProfileAt = sweep.Leveled && !shape.Own.Contains(shape.On) ? Variable(OnPath(sweep, 3 - shape.Normal - shape.Along)) : -1,
                    Swing = _swings.TryGetValue(sweep.Id, out var swing) ? new FamilySwing(Variable(swing.Node), swing.Stored, swing.Axis, swing.Factor) : null,
                    Bends = bends.Any(arc => arc >= 0) ? [.. bends.Select(arc => arc >= 0 ? Variable(arc) : -1)] : [],
                    Slants = [.. swept[sweep.Id].Slants.Select(slant => slant is { } s
                        ? new FamilySlant(Corner(s.From), Corner(s.To), s.HeldStart, s.HeldEnd, s.Own)
                        { Tangent = s.Tangent is { } t ? new FamilySlantTangent(Corner(t.Centre), Variable(t.Radius), t.Side) : null } : null)],
                    Turn = turnNodes is { } nodes ? new FamilyTurn(Variable(nodes.Radius), Variable(nodes.Angle), shape.Turn!.Centre, shape.Turn.Span != null) : null,
                    MaxSegment = sweep.MaxSegment,
                    CapEdgeCaps = sweep.Path.Count > 0 && records.EdgeCopies.TryGetValue(sweep.Path[0].LineId, out var copy)
                        ? (Variable(Cap(_extrusions[copy.ExtrusionId], false)), Variable(Cap(_extrusions[copy.ExtrusionId], true)))
                        : sweep.Path.Count > 0 && records.SweepEdges.TryGetValue(sweep.Path[0].LineId, out var onSweep) && onSweep.Cap
                            ? (Variable(SweepEdgePlane(sweep, onSweep with { AtEnd = false }, shape.Normal)), Variable(SweepEdgePlane(sweep, onSweep with { AtEnd = true }, shape.Normal)))
                            : null,
                };
            }).ToList();
            // A swept blend between loaded profiles is the shape between the outlines of the two sweeps that stand for its profiles,
            // which no type draws: the first at the end of the path line it stands at, the other at the other end.
            FamilyExtrusion Blended(FamilyLoadedBlend blend)
            {
                var form = blend.Form;
                var (bottom, top) = (sweeps.First(sweep => sweep.ElementId == blend.Bottom), sweeps.First(sweep => sweep.ElementId == blend.Top));
                var line = _lines[blend.LineId];
                int along = _shapes[blend.Bottom].Along;
                int bottomCap = Variable(Slot(line, blend.BottomEnd, along)), topCap = Variable(Slot(line, 1 - blend.BottomEnd, along));
                bool swapped = variables[bottomCap].Stored > variables[topCap].Stored;
                int lower = swapped ? topCap : bottomCap;
                FamilyVertex Along(FamilyVertex corner) => new(corner.X < 0 ? lower : corner.X, corner.Y < 0 ? lower : corner.Y, corner.Z < 0 ? lower : corner.Z);
                IReadOnlyList<FamilyVertex>[] loops = [[.. bottom.Loops[0].Select(Along)], [.. blend.TopCorners.Select(corner => Along(top.Loops[0][corner]))]];
                var (first, second) = swapped ? (1, 0) : (0, 1);
                long? materialParameter = BoundOf(form.Id, BuiltInParameter.MATERIAL_ID_PARAM);
                return new FamilyExtrusion(form.Id, [loops[first]], along, lower, swapped ? bottomCap : topCap,
                    Materials(form, form.FaceMaterials, swapped), materialParameter, BoundOf(form.Id, BuiltInParameter.IS_VISIBLE_PARAM))
                {
                    Paint = materialParameter == null ? null : Paint(form, swapped),
                    Lean = LeanOf(form.Id),
                    Blend = new(loops[second], null, swapped ? form.Blend!.TopInward : form.Blend!.BottomInward,
                        swapped ? form.Blend.BottomInward : form.Blend.TopInward),
                };
            }
            extrusions.AddRange(records.LoadedBlends.Select(Blended));
            sweeps.RemoveAll(sweep => records.LoadedBlends.Any(blend => blend.Bottom == sweep.ElementId || blend.Top == sweep.ElementId));
            var combinations = (records.Combinations ?? []).Select(combination =>
                new FamilyCombination(combination.Id, [.. combination.Members])
                {
                    Voids = [.. combination.Voids ?? []], Spared = [.. combination.Spared ?? []], Paint = SplitPaint(combination, Variable),
                }).ToList();
            CheckCutters();
            var readBetween = ReadBetween();
            var members = _arrayGroups.Values.ToDictionary(member => member.Instance.Id, member => new FamilyArrayPlace(
                member.Array.Id, member.Array.CountParameterId, member.Index, member.Array.Groups.Count, member.Array.LastHeld)
            {
                Cutter = records.CutForms.Values.Any(cutters => cutters.Contains(member.Instance.Id)),
                BetweenRead = readBetween.Contains(member.Array.Id),
            });
            // A radial array places its members at the stored angles. Only a label that drives the radius needs a value.
            foreach (var member in _radialGroups.Values)
                members.Add(member.Instance.Id, new FamilyArrayPlace(member.Array.Id, member.Array.CountParameterId, member.Index,
                    member.Array.Groups.Count, true)
                {
                    RadiusParameterId = _radiusLabels.GetValueOrDefault(member.Array.Id),
                    BetweenRead = readBetween.Contains(member.Array.Id),
                });
            IEnumerable<int> FixedBy(FamilyStandTurn stand) =>
                FamilySolver.UsedBy(revolutions.Single(form => form.ElementId == stand.RevolutionId)).Distinct().Order();
            var placements = _instances.Values.Where(instance => instance.Shown).Select(instance => new FamilyPlacement(
                instance.Id, instance.SymbolId, instance.MasterSymbolId, [.. origins[instance.Id].Select(Variable)], instance.Basis,
                BoundOf(instance.Id, BuiltInParameter.IS_VISIBLE_PARAM))
                {
                    Array = members.GetValueOrDefault(instance.Id),
                    Spin = _spins.GetValueOrDefault(instance.Id),
                    Leg = _legs.GetValueOrDefault(instance.Id),
                    Turn = _stands.TryGetValue(instance.Id, out var stand)
                        ? _offAxis.ContainsKey(instance.Id)
                            // The origin is turned in the three places it is read from: they are three variables.
                            ? origins[instance.Id].Select(Variable).Distinct().Count() != 3 ? throw Unsupported($"stand of instance {instance.Id}")
                            : stand with
                            {
                                Fixed = [.. FixedBy(stand)],
                                Frame = new(Variable(origins[instance.Id][stand.Across]), Variable(origins[instance.Id][stand.Normal]),
                                    Variable(placed[stand.RevolutionId].AxisPosition), Variable(placed[stand.RevolutionId].Plane)),
                                ImageTag = _standImages.TryGetValue(instance.Id, out var image) ? image.PlaneTag : -1,
                                LineParameterId = _standImages.TryGetValue(instance.Id, out image) ? image.Label.ParameterId : null,
                                LineStored = _standImages.TryGetValue(instance.Id, out image) ? image.Label.Value : 0,
                                LineStart = _standImages.TryGetValue(instance.Id, out image)
                                    ? new(Variable(Slot(image.Line, 0, stand.Across)), Variable(Slot(image.Line, 0, stand.Normal))) : null,
                            }
                            : stand with { Fixed = [.. FixedBy(stand)] }
                        : null,
                }).ToList();
            // A model text moves with the plane it stands on, as an instance does.
            placements.AddRange(records.Texts.Select(text => new FamilyPlacement(text.Id, -1, -1, [.. origins[text.Id].Select(Variable)],
                text.Basis, BoundOf(text.Id, BuiltInParameter.IS_VISIBLE_PARAM))));
            // Every imported drawing stands at one point nothing moves, as the file has it.
            if (records.Imports is { Count: > 0 } imports)
            {
                int still = variables.Count;
                variables.Add(new(0, true));
                placements.AddRange(imports.Order().Select(id => new FamilyPlacement(id, 0, 0, [still, still, still],
                    [[1, 0, 0], [0, 1, 0], [0, 0, 1]], BoundOf(id, BuiltInParameter.IS_VISIBLE_PARAM))));
            }
            var measured = records.AssumedMeasured.Order().Select(parameter =>
            {
                var why = new RvtFamilyRefusal("underdetermined",
                    "a type moves what the measured parameter " + parameter.ToString(CultureInfo.InvariantCulture) + " measures");
                var places = _measuredPlaces.Where(place => place.Parameter == parameter)
                    .SelectMany(place => new[] { Variable(place.First), Variable(place.Second) }).Distinct().Order().ToArray();
                // Without its dimension nothing says where the measured places are, and a relation that takes the parameter would
                // hold them to the saved value.
                if (places.Length == 0 || equations.Any(equation => equation.ParameterId == parameter
                        || equation.SlopeParameterId == parameter || equation.TrigParameterId == parameter))
                    throw new Refused(why.Code, why.Detail);
                return new FamilyStoredPlaces(places, why);
            }).ToList();
            return new(variables, equations, [.. extrusions.Where(form => IsDrawn(form.ElementId))])
            {
                Measured = measured,
                Parallels = Parallels(Variable),
                Meetings = [.. _meetings.Select(meeting => new FamilyGap(new(Variable(meeting.First0), Variable(meeting.First1), -1),
                    new(Variable(meeting.Second0), Variable(meeting.Second1), -1)))],
                Apart = [.. _apart.Select(apart => new FamilyApart(Variable(apart.First), Variable(apart.Second), apart.Source))],
                Guides = [.. _guides.Select(guide => new FamilyEquation(
                    [.. guide.Terms.Select(term => new FamilyTerm(Variable(term.Node), term.Coefficient))], null, 1, guide.Constant, guide.Source))],
                Revolutions = [.. revolutions.Where(form => IsDrawn(form.ElementId))],
                Sweeps = [.. sweeps.Where(form => IsDrawn(form.ElementId))],
                Combinations = combinations, VoidCutParameters = _voidCuts, CutForms = records.CutForms,
                Frozen = _frozen.Keys.Concat(_storedForms.Keys).ToDictionary(form => form, _ => (IReadOnlyList<GeoFace>)[]),
                Stored = _storedForms.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => new FamilyStoredPlaces(
                    [.. _storedPlaces[pair.Key].Select(Variable).Distinct().Order()], pair.Value.Why,
                    BoundOf(pair.Key, BuiltInParameter.IS_VISIBLE_PARAM), BoundOf(pair.Key, BuiltInParameter.MATERIAL_ID_PARAM))),
                Placements = placements, FaceMaterialParameters = [.. _faceMaterials.Order()], TurnedLegs = _outletLabels,
                UnseenExtrusions = [.. extrusions.Where(form => !IsDrawn(form.ElementId))],
                UnseenRevolutions = [.. revolutions.Where(form => !IsDrawn(form.ElementId))],
                UnseenSweeps = [.. sweeps.Where(form => !IsDrawn(form.ElementId))],
                ArcEnds = [.. _arcEnds.Select(end => new FamilyArcEnd(Variable(end.U), Variable(end.V), Variable(end.CentreU),
                    Variable(end.CentreV), Variable(end.Radius), end.Angle, end.Source,
                    end.Span is { } span ? new FamilyArcSpan(Variable(span.Node), span.Base, span.Factor) : null)), .. _laidArcEnds],
                HoldOrder = [.. index.Where(pair => !_nodes[pair.Key].Anchored && _nodes[pair.Key].Elements.Count > 0)
                    .Select(pair => (Variable: pair.Value, Oldest: _nodes[pair.Key].Elements.MinBy(key => records.SourceIds.GetValueOrDefault(key, (long)key))))
                    .OrderBy(hold => records.SourceIds.GetValueOrDefault(hold.Oldest, (long)hold.Oldest)).ThenBy(hold => hold.Variable)
                    // Only a plane was seen to stay where it is when the relations leave the group free (the lines and path of a group with no anchor at all are not that case).
                    .Select(hold => new FamilyHold(hold.Variable, _planes.ContainsKey(hold.Oldest)))],
                Stays = [.. _stays.Select(stay => new FamilyStay(
                    [.. (_stationStays.Contains(stay.Nodes) ? stay.Nodes : stay.Nodes.Concat(Shaping(stay.Nodes))).Select(Variable).Distinct().Order()],
                    stay.Oldest, stay.Verified)), .. _laidStays,
                    .. _outletCuffs.OrderBy(cuff => cuff.Key).Select(cuff => new FamilyStay([Variable(origins[cuff.Key][cuff.Value.Normal])], cuff.Key))],
                HeldPlanes = [.. _heldPlanes.Values.OrderBy(plane => plane.ElementId).Select(plane => plane with
                {
                    Offsets = [.. _equations.Select((equation, index) => (equation, index))
                        .Where(item => item.equation.Held != null && item.equation.Source == plane.ElementId)
                        .Select(item => new FamilyHeldOffset(item.equation.Held!.Value.Tag, item.equation.Held.Value.Axis,
                            item.equation.Constant, item.index, item.equation.Held.Value.End))],
                })],
                ProfileFormulas = [.. _profileFormulas.Select(formula => formula with
                {
                    Associated = [.. _offsetInputs.GetValueOrDefault(formula.SweepId) ?? []],
                })],
                // Last, when every variable there will be has been made.
                Places = Places(),
            };

            Dictionary<(int, int), int> Places()
            {
                var places = new Dictionary<(int, int), int>();
                foreach (var (key, node) in _keys)
                {
                    (int, int)? place = key switch
                    {
                        ("datum", int id) when AxisOf(_planes[id].Normal) is int normal => (id, normal),
                        ("slot", int id, -1, int across) => (id, across),
                        _ => null,
                    };
                    if (place is { } named && index.TryGetValue(Root(node), out int variable)) places[named] = variable;
                }
                return places;
            }

            // The arc a path turns through and the arcs at its corners are placed from the corners: what else they reach in the
            // plane of the path moves with their radii and angle, which a group that stays keeps too.
            IEnumerable<int> Shaping(List<int> group) => swept
                .Where(sweep => sweep.Value.Path.Any(corner => corner.Where((node, axis) => axis != _shapes[sweep.Key].Normal)
                    .Any(node => node >= 0 && group.Contains(Root(node)))))
                .SelectMany(sweep => sweep.Value.Bends.Where(arc => arc >= 0)
                    .Concat(sweep.Value.Turn is { } turn ? [turn.Radius, turn.Angle] : []));
        }

        /// <summary>The paint over the material a parameter gives, by the faces of the model; null when no face is painted. A
        /// mark of a tag no face has paints nothing.</summary>
        private static Dictionary<FamilyFaceKey, int>? Paint(FamilyExtrusionRecord extrusion, bool swapped)
        {
            if (extrusion.PaintedFaces is not { } marks) return null;
            var paint = Materials(extrusion, marks.Where(mark => extrusion.FaceHistory.ContainsKey(mark.Key)), swapped);
            // The faces of one end share a key: a stored one without the paint of another cannot be told from it.
            var bare = extrusion.FaceMaterials.Keys.Concat(extrusion.FaceFacets?.Keys ?? [])
                .Where(tag => !marks.ContainsKey(tag) && extrusion.FaceHistory.ContainsKey(tag))
                .Select(tag => KeyValuePair.Create(tag, 0));
            if (Materials(extrusion, bare, swapped).Keys.Any(paint.ContainsKey))
                throw Unsupported($"paint of element {extrusion.Id}");
            return paint.Count > 0 ? paint : null;
        }

        /// <summary>The materials of the faces a cut form has of its own. The walls a cut adds have tags of no face of the form; they
        /// are drawn as the form is, so each must have the material of the faces the form keeps.</summary>
        private static IEnumerable<KeyValuePair<int, int>> CutFormMaterials(FamilyExtrusionRecord extrusion)
        {
            var kept = extrusion.FaceMaterials.Where(pair => extrusion.FaceHistory.ContainsKey(pair.Key)).ToList();
            if (extrusion.FaceMaterials.Where(pair => !extrusion.FaceHistory.ContainsKey(pair.Key))
                .Any(pair => kept.Count == 0 || kept.Any(own => own.Value != pair.Value)))
                throw Unsupported($"materials of the cut faces of element {extrusion.Id}");
            return kept;
        }

        /// <summary>The step of a blend whose side the history names by <paramref name="curve"/> (a key of the bottom, or the
        /// complement of one of the top), and the segment of its profile; null for a side that a corner pair or a side between equal
        /// profiles gives.</summary>
        private static (bool Across, bool OnStart, int Segment)? SideOfStep(FamilyExtrusionRecord extrusion,
            IReadOnlyList<FamilyBlendStep> steps, int curve)
        {
            int at = extrusion.Loops[curve >= 0 ? 0 : 1].ToList().IndexOf(curve);
            if (at < 0) return null;
            var step = curve >= 0 ? steps.FirstOrDefault(item => item.OnStart && item.Segment == at)
                : steps.FirstOrDefault(item => !item.OnStart && item.Segment == at && item.Across < 0);
            return step == null ? null : (step.Across >= 0, step.OnStart, at);
        }

        /// <summary>Materials given by face tag, by the faces of the model, whose start cap is the lower one.</summary>
        private static Dictionary<FamilyFaceKey, int> Materials(FamilyExtrusionRecord extrusion,
            IEnumerable<KeyValuePair<int, int>> byTag, bool swapped)
        {
            var materials = new Dictionary<FamilyFaceKey, int>();
            foreach (var (tag, material) in byTag)
            {
                if (!extrusion.FaceHistory.TryGetValue(tag, out var face))
                    throw Unrecognized($"face tag {tag} of element {extrusion.Id}");
                // A blend has one loop at each end, the first of the model's.
                for (int loop = 0; loop < (extrusion.Blend != null ? 1 : extrusion.Loops.Count); loop++)
                {
                    FamilyFaceKey? key = face switch
                    {
                        // Where the file names each side, a side between two segments is keyed by the segment of the model's first
                        // profile, a side from one to a corner of the other by its segment, in the profile that has it.
                        [3, var curve] when extrusion.Blend?.Steps is { } steps && SideOfStep(extrusion, steps, curve) is var (across, onStart, at) =>
                            new(FamilyFaceKind.Side, across ? 0 : onStart != swapped ? 0 : 1, across && swapped ? steps.First(step => step.Across >= 0 && step.Segment == at).Across : at),
                        [1] or [2] => new((face[0] == 1) != swapped ? FamilyFaceKind.StartCap : FamilyFaceKind.EndCap, loop),
                        // Where the corners of a blend are joined by pairs, the side is on a segment of the bottom alone, which is the
                        // second profile of the model when the start is above the end.
                        [3, var curve] when extrusion.Loops[loop].ToList().IndexOf(curve) is >= 0 and var segment =>
                            new(FamilyFaceKind.Side, swapped && extrusion.Blend?.Steps != null ? loop + 1 : loop, segment),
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
