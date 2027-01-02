using System.Globalization;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>A coordinate of the family along one axis, in feet; an anchored one keeps its stored value.</summary>
internal readonly record struct FamilyVariable(double Stored, bool Anchored);

/// <summary>A variable and how many of it a relation counts: a whole number, or the slope at which an angle holds a slanted line.</summary>
internal readonly record struct FamilyTerm(int Variable, double Coefficient);

/// <summary>What the label of a <see cref="FamilyEquation.SlopeParameterId"/> relation is taken of: its tangent (the slope of a line),
/// or its sine or cosine (an end of an arc that it turns).</summary>
internal enum FamilySlopeFunction
{
    Tangent,
    Sine,
    Cosine,
}

/// <summary>
/// Σ Coefficient·variable = <c>Sign</c>·the value of <c>ParameterId</c> when it is set, otherwise <c>Constant</c>.
/// <c>SourceElementId</c> is the record of the family the relation comes from. A weak relation, from an unlocked dimension,
/// holds only what the others leave free, and yields to them; a weak relation that must hold yields only where it holds, or the
/// type is refused (inconsistent). An offset relation places an extrusion end or an instance relative to its datum: its parameter may be
/// below zero, where a labelled dimension may have no length but not less; so may an angle that its label holds.
/// With a <c>SlopeParameterId</c> the relation is the run of a line along one axis against its run along the other, and the
/// label of the angle it keeps with a plane gives the slope in each type: the first two terms are the run across, and each of
/// the others is the tangent of the angle (in radians, the value of that parameter) with the sign of its coefficient, which is the
/// way the file draws the line leaning. The line then keeps its angle however a type turns the label. The file shows the label
/// of the angle it was saved with on one side of a right angle (<c>SlopeObtuse</c>: beyond it); a type that gives the label a
/// value on the other side, or none between zero and a half turn, is refused, as nothing shows how Revit leans the line there.
/// A relation without the parameter takes the coefficients as they are.
/// With a <c>SlopeFunction</c> of sine or cosine the others of those terms are the sine or the cosine of the label instead: the end of
/// an arc that the label turns by its angle from an end on an axis is the centre plus the radius times them; such a label is an
/// angle up to a right angle in every type.
/// With a <c>TrigParameterId</c> the relation is the run of a point along one axis from another, along a line a label turns: its
/// right side is (<c>Sign</c>·the value of <c>ParameterId</c> + <c>Constant</c>) times the cosine (the sine, with <c>TrigSine</c>)
/// of the label, so the length along the line may be a label too.
/// </summary>
internal sealed record FamilyEquation(IReadOnlyList<FamilyTerm> Terms, long? ParameterId, int Sign, double Constant,
    int SourceElementId, bool IsWeak = false, bool IsOffset = false, bool MustHold = false, bool WorkPlane = false,
    long? SlopeParameterId = null, bool SlopeObtuse = false, long? TrigParameterId = null, bool TrigSine = false, bool Level = false, bool KeepsShape = false,
    FamilySlopeFunction SlopeFunction = FamilySlopeFunction.Tangent)
{
    /// <summary>The right side of the relation in a type that gives the labels <paramref name="values"/>, or the parameter that
    /// is missing from them.</summary>
    internal (double? Target, long? Missing) TargetIn(IReadOnlyDictionary<long, double> values)
    {
        double scale = 1;
        if (TrigParameterId is long turn)
        {
            if (!values.TryGetValue(turn, out double angle)) return (null, turn);
            scale = FamilySolver.Turned(angle, TrigSine);
        }
        if (ParameterId is not long parameter) return (Constant * scale, null);
        if (!values.TryGetValue(parameter, out double value)) return (null, parameter);
        return ((Sign * value + (TrigParameterId != null ? Constant : 0)) * scale, null);
    }
}

/// <summary>The variables of a profile vertex; the component along the axis of its extrusion is not used.</summary>
internal readonly record struct FamilyVertex(int X, int Y, int Z);

internal enum FamilyFaceKind { StartCap, EndCap, Side }

/// <summary>Which face of a form. <c>Leg</c> is set only where a sweep names the face a profile line is swept into along one leg of its
/// path (or round one arc of it, numbered after the legs): -1 for every other face.</summary>
internal readonly record struct FamilyFaceKey(FamilyFaceKind Kind, int Loop = -1, int Segment = -1, int Leg = -1);

/// <summary>
/// The segment of a profile loop from its corner to the next one when it is an arc about the point (<c>CenterU</c>,
/// <c>CenterV</c>) of the radius <c>Radius</c>, in the two axes that follow the axis of the extrusion or the normal of the
/// sketch plane of the revolution. Its ends lie on the
/// axes through the centre: it starts in the direction <c>StartQuarter</c> (0, 1, 2, 3 for U, V, -U, -V) and turns
/// <c>Quarters</c> (1 to 3) quarter turns the way <c>Way</c> says, 1 counter-clockwise seen from the end of the axis and -1
/// clockwise. A face of its side, like the outline of an end, is made of <c>Facets</c> equal turns.
/// </summary>
internal readonly record struct FamilyArcSegment(int CenterU, int CenterV, int Radius, int Way, int StartQuarter, int Quarters,
    int Facets)
{
    /// <summary>For a part of an ellipse, the variable of its semi-axis along V, <c>Radius</c> being that along U: a point of it
    /// at the angle a from U towards V is the centre plus the one times the cosine of a along U and this times the sine along V.
    /// Null for an arc of a circle. Only a part of whole quarters is one.</summary>
    public int? RadiusV { get; init; }
}

/// <summary>
/// An end (<c>U</c>, <c>V</c>) of an arc that is no quarter turn on the axes through its centre, in the two axes that follow the
/// axis of its plane: it lies on the circle about (<c>CenterU</c>, <c>CenterV</c>) of the radius <c>Radius</c>. With an
/// <c>Angle</c> (in radians, from U towards V) the sketch holds it at that angle, and it is the centre plus the radius that way.
/// Without one it is where the circle meets what the other relations hold of it: one coordinate gives the other, on the side of
/// the centre the end is saved on. <c>SourceElementId</c> is the arc. With a <c>Span</c> the end is at the angle that variable
/// (the angle of the arc between its ends, in radians) gives it, once the centre, the radius and the span are known.
/// </summary>
internal readonly record struct FamilyArcEnd(int U, int V, int CenterU, int CenterV, int Radius, double? Angle, int SourceElementId,
    FamilyArcSpan? Span = null);

/// <summary>The angle of an end of an arc that its span places: <c>Base</c> plus <c>Factor</c> times the variable <c>Variable</c>,
/// in radians from U towards V. An arc whose ends lie across a plane through its centre, at the angle between them that a label
/// gives, has them at half the span either side of the way its middle points, which is <c>Base</c>.</summary>
internal readonly record struct FamilyArcSpan(int Variable, double Base, double Factor);

/// <summary>
/// An extrusion of closed loops along <c>Axis</c> (0, 1 or 2 for X, Y or Z), from the variable <c>Start</c> to the
/// variable <c>End</c>. <c>Arcs[loop][i]</c> is set when the segment of that loop that starts at its corner i is an arc;
/// without arcs it is null.
/// </summary>
internal sealed record FamilyExtrusion(int ElementId, IReadOnlyList<IReadOnlyList<FamilyVertex>> Loops, int Axis, int Start,
    int End, IReadOnlyDictionary<FamilyFaceKey, int> Materials, long? MaterialParameterId, long? VisibilityParameterId,
    IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? Arcs = null)
{
    /// <summary>The faces painted over the material that <c>MaterialParameterId</c> gives; null when no parameter gives one or
    /// no face is painted.</summary>
    public IReadOnlyDictionary<FamilyFaceKey, int>? Paint { get; init; }

    /// <summary>The profile at <c>End</c> of a blend, whose one loop is then the profile at <c>Start</c>; null for an
    /// extrusion, which has the same profile at both ends.</summary>
    public FamilyBlend? Blend { get; init; }

    /// <summary>The angle about Y, in radians, that turns the frame the form is solved in into that of the family (see
    /// <see cref="FamilyTurnedFrame"/>); 0 for a form in the frame of the family.</summary>
    public double Lean { get; init; }
}

/// <summary>
/// The end profile of a blend (<see cref="FamilyExtrusion.Blend"/>): one closed loop, with its arcs as <c>Arcs</c> of an
/// extrusion has them, whose segment i side faces join to segment i of the loop at the start: a line to a line, an arc to an arc
/// of as many quarters, each with facets of its own. Each end face looks into the solid or out of it as the file stores it.
/// </summary>
internal sealed record FamilyBlend(IReadOnlyList<FamilyVertex> Loop, IReadOnlyList<FamilyArcSegment?>? Arcs, bool StartInward,
    bool EndInward)
{
    /// <summary>Set where the file joins corners of the two profiles one to another (a circle blended into corners), in the
    /// order the faces follow round the solid; null where segment i is joined to segment i.</summary>
    public IReadOnlyList<FamilyBlendStep>? Steps { get; init; }
}

/// <summary>A side face of a blend whose corners are joined by pairs: it runs from segment <c>Segment</c> of one profile (the one
/// at the start where <c>OnStart</c>) to corner <c>Apex</c>, the start of that segment, of the other. A step with <c>Across</c>
/// at least 0 is a side from segment <c>Segment</c> of the first profile to segment <c>Across</c> of the other (<c>Apex</c> -1).</summary>
internal sealed record FamilyBlendStep(bool OnStart, int Segment, int Apex, int Across = -1);

/// <summary>
/// A turn of closed loops of straight lines and arcs about a line along <c>Axis</c> (0, 1 or 2 for X, Y or Z) that
/// lies in the plane of the sketch, whose normal runs along <c>Normal</c>. <c>AxisPosition</c> is the coordinate of the axis
/// along the third axis and <c>PlanePosition</c> that of the plane along <c>Normal</c>, which is the coordinate along it of
/// every corner. <c>Materials</c> is keyed by the curve of a loop (<see cref="FamilyFaceKind.Side"/>, loop, curve).
/// <c>Arcs</c> is as that of an extrusion.
/// </summary>
internal sealed record FamilyRevolution(int ElementId, IReadOnlyList<IReadOnlyList<FamilyVertex>> Loops, int Axis, int Normal,
    int AxisPosition, int PlanePosition, IReadOnlyDictionary<FamilyFaceKey, int> Materials, long? MaterialParameterId,
    long? VisibilityParameterId, IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? Arcs = null)
{
    /// <summary>The angle, in radians, the axis line leans from the axis <c>Axis</c> towards the other axis of the plane of the
    /// sketch, the same in every type; 0 for an axis along <c>Axis</c>. The distance from the axis and the place along it are then
    /// the turn of the corner by this angle about the start of the axis (<c>AxisPosition</c> and <c>AxisAlong</c>).</summary>
    public double Lean { get; init; }

    /// <summary>The coordinate along <c>Axis</c> of the start of a leaning axis; -1 for an axis along <c>Axis</c>.</summary>
    public int AxisAlong { get; init; } = -1;

    /// <summary>The corners of the profile that no join makes: the end of the curve before it and the start of the one after, which
    /// the profile closes only where a type keeps them together.</summary>
    public IReadOnlyList<FamilyGap> Gaps { get; init; } = [];

    /// <summary>The angle, in radians, the turn starts at, from where the sketch draws the profile, positive towards the
    /// positive end of the axis <c>Normal</c>: 0 for a whole turn no parameter gives an angle of.</summary>
    public double StartAngle { get; init; }

    /// <summary>The angle the turn ends at, as <see cref="StartAngle"/>: 2π for a whole turn no parameter gives an angle of. The
    /// turn runs between the two, whichever is the larger.</summary>
    public double EndAngle { get; init; } = 2 * Math.PI;

    /// <summary>Whether the profile turns a whole turn, closing on itself.</summary>
    public bool IsWholeTurn => Math.Abs(Math.Abs(EndAngle - StartAngle) - 2 * Math.PI) <= 1e-9;

    /// <summary>The parameter that gives the angle the turn starts at, in radians as the file stores the angle; null where the
    /// file fixes it. <see cref="Sense"/> makes its value <see cref="StartAngle"/>.</summary>
    public long? StartAngleParameterId { get; init; }

    /// <summary>The parameter that gives the angle the turn ends at, as <see cref="StartAngleParameterId"/>.</summary>
    public long? EndAngleParameterId { get; init; }

    /// <summary>1 or -1: the angles of the model are those of the file times this, as Revit turns a profile away from the side the
    /// normal of its sketch plane points to.</summary>
    public int Sense { get; init; } = 1;

    /// <summary>The revolution with the angles the values of a type give it where parameters give them, or why the type has no
    /// turn of it: a parameter it gives no value, or a turn through nothing or more than a whole turn, as the builder refuses one
    /// of the saved type.</summary>
    public (FamilyRevolution? Turned, RvtFamilyRefusal? Refusal) TurnedBy(IReadOnlyDictionary<long, double> values)
    {
        const double Tolerance = 1e-6;
        if (StartAngleParameterId == null && EndAngleParameterId == null) return (this, null);
        foreach (long parameter in new[] { StartAngleParameterId, EndAngleParameterId }.OfType<long>())
            if (!values.ContainsKey(parameter)) return (null, new("underdetermined", parameter.ToString(CultureInfo.InvariantCulture)));
        double start = StartAngleParameterId is long first ? Sense * values[first] : StartAngle;
        double end = EndAngleParameterId is long last ? Sense * values[last] : EndAngle;
        double turn = Math.Abs(end - start);
        if (!(turn > Tolerance && turn <= 2 * Math.PI + Tolerance)) return (null, new("unsupported-construct", $"sweep of {ElementId}"));
        // A whole turn within the tolerance is the whole turn.
        if (2 * Math.PI - turn <= Tolerance) end = start + Math.Sign(end - start) * 2 * Math.PI;
        return (this with { StartAngle = start, EndAngle = end }, null);
    }
}

/// <summary>The way a segment of the path of a sweep runs: along the axis <c>Axis</c>, with it (1) or against it (-1).</summary>
internal readonly record struct FamilyStep(int Axis, int Way);

/// <summary>Two variables that a type must keep apart, and the element whose relation needs it.</summary>
internal readonly record struct FamilyApart(int First, int Second, int SourceElementId);

/// <summary>Two corners of a profile that no join of its sketch makes one: a type where they part has no closed profile.</summary>
internal readonly record struct FamilyGap(FamilyVertex First, FamilyVertex Second);

/// <summary>
/// A leg of the path of a sweep along no axis of its plane. It lies on the line through the two points <c>From</c> and <c>To</c>
/// (variables of the family, in the plane of the path), and its two corners are on that line: at the start of the leg the corner
/// has the coordinate along the axis <c>HeldStart</c> from its own variable, at the end the one along <c>HeldEnd</c>, and the other
/// coordinate of each is where the line is at that one, which is no variable: the vertex of the path repeats the variable of
/// the held coordinate there, and the line replaces it. What holds the coordinate is the plane an end of the leg is aligned to,
/// or the axis leg an arc joins it to. An <c>Own</c> leg has no arc at either end and no line but its own: <c>From</c> and <c>To</c>
/// are its two corners, and the legs next to it meet it at mitres. A held axis of -1 is a corner that is a point of the model in both
/// coordinates (the end of a leg a label turns): the vertex is the corner as it is, it is on the line because the line goes through it.
/// </summary>
internal sealed record FamilySlant(FamilyVertex From, FamilyVertex To, int HeldStart, int HeldEnd, bool Own = false)
{
    /// <summary>Set for a leg that starts at the corner <c>From</c> (the same as <c>To</c>) and runs along the tangent from there to
    /// the circle of the arc that rounds its other end; that end is on the line where the coordinate <c>HeldEnd</c> holds it.</summary>
    public FamilySlantTangent? Tangent { get; init; }
}

/// <summary>The circle a leg of a path is tangent to: its centre (a point in the plane of the path) and radius (variables), and the
/// side of the tangent as the file draws it: the tangent point is the centre plus the radius along the direction of the corner
/// from the centre scaled by its share, plus <c>Side</c> times the rest, turned a quarter the way the plane turns.</summary>
internal sealed record FamilySlantTangent(FamilyVertex Centre, int Radius, int Side);

/// <summary>
/// The one arc of a path of a sweep that is the whole path and turns through an angle the type gives: <c>Radius</c> and
/// <c>Angle</c> (in radians) are the variables of its radius and of the angle, and <c>Centre</c> is the direction from where
/// the profile stands to the centre of the arc, along an axis of the plane of the path. The path then holds one corner, where the
/// profile stands, and one step, the way the path leaves it. With <c>Mid</c> the profile stands at the middle of the arc, which runs
/// half of the angle either side of it: the corner is that middle, and the arc starts half the angle before it.
/// </summary>
internal readonly record struct FamilyTurn(int Radius, int Angle, FamilyStep Centre, bool Mid = false);

/// <summary>
/// A sweep of closed loops of straight lines and arcs along a path of straight segments in the plane across the axis
/// <c>Normal</c>, each along another of its axes than the one before, which meet at mitres. <c>Path</c> holds the corners of
/// the path: segment i runs from corner i to the next one (the first again in a <c>Closed</c> path) the way <c>Steps[i]</c>
/// says. The loops are drawn on the segment <c>On</c>, in the plane across it; the component along its axis is not used. A
/// point of a profile keeps its distance from each segment to the side of it the profile plane has it on, and its coordinate
/// along <c>Normal</c>. <c>Arcs</c> is as that of an extrusion. A corner of an open path may be rounded by a quarter arc that is
/// tangent to both its legs: <c>Bends[i]</c> is the variable of its radius for corner i, or -1 for a corner without one (the list
/// is empty for a path without arcs). The corner is then where the two legs would meet, and each leg ends that radius short of
/// it; a leg of the path that is no line of the file (before an arc that starts the path, after one that ends it, between two arcs)
/// is the rest of the way to that corner, which the radius uses up.
/// </summary>
internal sealed record FamilySweep(int ElementId, int Normal, IReadOnlyList<FamilyVertex> Path, IReadOnlyList<FamilyStep> Steps,
    bool Closed, int On, IReadOnlyList<IReadOnlyList<FamilyVertex>> Loops, long? MaterialParameterId, long? VisibilityParameterId,
    IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? Arcs = null)
{
    public IReadOnlyList<FamilyGap> Gaps { get; init; } = [];

    /// <summary>As <see cref="FamilyExtrusion.Lean"/>.</summary>
    public double Lean { get; init; }

    public IReadOnlyList<int> Bends { get; init; } = [];

    /// <summary>Per step, the line a leg that runs along no axis of the plane of the path lies on, or null for a leg along an axis;
    /// empty when no leg is slanted. The <c>Steps</c> entry of such a leg is only the axis it runs most along, with the way along
    /// that, in the saved type. A corner of a slanted leg that an arc rounds is rounded by an arc tangent to both legs (<c>Bends</c>
    /// is its radius), of any turn short of a half: the legs end the setback <c>radius * tan(turn / 2)</c> short of the corner. A
    /// slanted leg has an arc at each end that is not an end of the path, and a profile on one is a turned one (<see cref="ProfileAt"/>).</summary>
    public IReadOnlyList<FamilySlant?> Slants { get; init; } = [];

    /// <summary>The variable of the place across the leg the profile is drawn on where the profile stands, for a profile turned across
    /// a leg that an arc rounds (see <see cref="FamilyProfileLevel"/>): the leg starts there, which is no corner of the path. -1 for
    /// any other, whose profile stands at the corner.</summary>
    public int ProfileAt { get; init; } = -1;

    /// <summary>Set for a path that is one arc of any angle (<c>Path</c> and <c>Steps</c> then hold its one corner and one step).</summary>
    public FamilyTurn? Turn { get; init; }

    /// <summary>For a path cut into segments, the largest angle a piece of an arc of it may turn (radians); 0 for a path that is not
    /// cut. A <c>Turn</c> of such a path that turns no more is two legs, the one the profile stands on and one to the end of the arc,
    /// which meet at a mitre where the tangents of the ends of the arc meet (see <see cref="FamilySweepBuilder"/>).</summary>
    public double MaxSegment { get; init; }

    /// <summary>Whether the arcs of the path are cut as the file cuts them: each arc of the profile in the lines of the divisions of
    /// both its edges, which are as many as keep their chords near enough (see <see cref="FamilySweepBuilder.ArcDivisions"/>). Its
    /// faces say so (see <see cref="FamilySweepBuilder"/>); without them an arc of the path is cut in divisions of 22.5 degrees.</summary>
    public bool RingsByRule { get; init; }

    /// <summary>The end faces of an open path that the file stores looking into the solid (see
    /// <see cref="FamilySweepBuilder"/>); they are then built so, in every type.</summary>
    public FamilyEnds CapsTurned { get; init; }

    /// <summary>The variables of the start cap and of the end cap of the extrusion whose cap the path of a sweep is picked from the
    /// edges of (see <see cref="FamilyCapEdge"/>); null for any other path. The path stays on the cap the edge was picked from only
    /// in a type that keeps the caps in the order they have in the saved type.</summary>
    public (int Start, int End)? CapEdgeCaps { get; init; }

    /// <summary>Set for a path of one straight leg that a labelled angle to a plane swings about its start (see <see cref="FamilySwing"/>).</summary>
    public FamilySwing? Swing { get; init; }
}

/// <summary>An angle that swings a straight leg of a sweep about its start. The model places the leg as the saved type draws it,
/// along an axis, with the length its own label gives; the faces of the sweep are then turned about the start, in the plane across
/// the axis <c>Axis</c>, by <c>Factor</c> (1 or -1) times what the angle (the variable <c>Angle</c>, in radians) is more than
/// <c>Stored</c>, which is the angle between the leg and the plane as saved.</summary>
internal sealed record FamilySwing(int Angle, double Stored, int Axis, double Factor);

/// <summary>The ends of the path of a sweep.</summary>
[Flags]
internal enum FamilyEnds
{
    None = 0,
    Start = 1,
    End = 2,
    Both = Start | End,
}

/// <summary>
/// A combination of forms: the shape of the family is that of the extrusions, revolutions and sweeps <c>Members</c> names, which
/// are always shown with it, and which no other combination holds. Its shape is the union of the solids less the active voids (see
/// <see cref="FamilyCombine"/>). If the file stores no voids and the union gives no closed shape, or its members differ in
/// material, its faces are those of its members, whole.
/// </summary>
internal sealed record FamilyCombination(int ElementId, IReadOnlyList<int> Members)
{
    public IReadOnlyList<int> Voids { get; init; } = [];

    /// <summary>The solids a void is not taken off, though it reaches into them: a void cuts every other solid.</summary>
    public IReadOnlyList<(int Solid, int Void)> Spared { get; init; } = [];

    /// <summary>What paints pieces of its faces, for each plane that has such pieces.</summary>
    public IReadOnlyList<FamilySplitPaint> Paint { get; init; } = [];

    /// <summary><see cref="Spared"/> by the numbers of the forms in lists of the solids and of the voids that cut.</summary>
    internal List<(int Solid, int Void)> SparedIn(List<int> solids, List<int> voids) =>
        [.. Spared.Select(pair => (solids.IndexOf(pair.Solid), voids.IndexOf(pair.Void))).Where(pair => pair is (>= 0, >= 0))];
}

/// <summary>
/// Paint on pieces of the faces of a combination that lie in one plane, square to <c>Axis</c>. The <c>Lines</c> of face splitters part
/// the faces (<see cref="FamilyCombine.Paint"/>), and each of the <c>Marks</c> gives a piece between some of them its material. Which piece
/// is told by the saved state: <c>Looks</c> is the side of the plane the faces look to, <c>Pieces</c> how many pieces all the faces there
/// have, <c>Runs</c> how many pairs of pieces each line parts, <c>Order</c> how each two lines of one direction stand, and <c>Regions</c> the material of a painted piece and what it is of
/// and lies along: the number of its face, then for each line the number of the line, that of the pair along the line and 0 on the left
/// of the line, 1 on its right.
/// </summary>
internal sealed record FamilySplitPaint(int Axis, IReadOnlyList<FamilySplitLine> Lines,
    IReadOnlyList<(int Material, IReadOnlyList<int> Lines)> Marks)
{
    /// <summary>The number of the marked piece of each of the <c>Marks</c> (<see cref="FamilySplitMark.Tag"/>); empty when not known.</summary>
    public IReadOnlyList<int?> Tags { get; init; } = [];

    public int Looks { get; init; }
    public int Pieces { get; init; }
    public IReadOnlyList<int> Runs { get; init; } = [];
    public IReadOnlyList<int> Order { get; init; } = [];
    public IReadOnlyList<(int Material, IReadOnlyList<int> Along)> Regions { get; init; } = [];

    /// <summary>What every piece is of and lies along, as a region tells it, where a mark is left out as of a piece the saved state
    /// does not have: a type has to have the same pieces, or it may have that one. Empty where no mark is left out.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Whole { get; init; } = [];

    /// <summary>The refusal of a type, or a family, whose painted pieces are not known.</summary>
    internal static readonly RvtFamilyRefusal Unknown = new("unsupported-construct", "paint of the faces of a split combination");

    internal IEnumerable<int> Used => Lines.SelectMany(line => new[] { line.Start, line.End })
        .SelectMany(end => new[] { end.X, end.Y, end.Z });
}

/// <summary>The line of a face splitter, which runs along <c>Along</c>, up it (<c>Way</c> 1) or down (-1) in every type.</summary>
internal sealed record FamilySplitLine(FamilyVertex Start, FamilyVertex End, int Along, int Way);

/// <summary>
/// A family loaded into the family and placed in it. <c>Origin</c> holds the variables of the three coordinates of the point
/// it stands at; <c>Basis</c> its stand, the images in the frame of the family of the three axes of its symbol, which no type
/// changes. <c>SymbolId</c> is the symbol the instance is of and <c>MasterSymbolId</c> the one that holds what its
/// parameters are associated with. The shape of the family includes the shape of the instance, placed.
/// </summary>
internal sealed record FamilyPlacement(int ElementId, int SymbolId, int MasterSymbolId, IReadOnlyList<int> Origin,
    double[][] Basis, long? VisibilityParameterId)
{
    /// <summary>The original placement has already selected this variant; its selectors are not forwarded.</summary>
    internal bool SelectionResolved { get; init; }

    internal FamilyPlacement WithSelectedSymbol(int symbol) => this with
        { SymbolId = symbol, MasterSymbolId = symbol, SelectionResolved = true };

    /// <summary>Its place in an array of the family; null for an instance of none.</summary>
    public FamilyArrayPlace? Array { get; init; }

    /// <summary>How a parameter turns it, for an instance that stands on a cap of a revolution; null for any other.</summary>
    public FamilyStandTurn? Turn { get; init; }

    /// <summary>How a labelled angle to a line turns it in the plane it stands on; null for an instance no angle turns.</summary>
    public FamilyAngleTurn? Spin { get; init; }

    /// <summary>How a label turns it, for an instance that stands on a leg a label turns (<see cref="FamilyLegTurn"/>); null for any
    /// other.</summary>
    public FamilyLegTurn? Leg { get; init; }

    /// <summary>The parameter of its loaded family that the planes the host holds stretch, for an instance whose length nothing gives
    /// (<see cref="FamilyFlex"/>); null for any other.</summary>
    public FamilyFlex? Flex { get; init; }
}

/// <summary>A number of an instance that nothing gives and the planes the host holds stretch: the parameter <c>ParameterId</c> of
/// the loaded family is what its type holds plus the change <c>Variable</c> of the model, which is nothing unless the relations of
/// the host need it.</summary>
internal sealed record FamilyFlex(long ParameterId, int Variable);

/// <summary>The basis of an instance turned by <c>angle</c> in the plane of the axes <c>across</c> and <c>normal</c>, from the first
/// towards the second: every image of an axis turns, so the instance turns about its own origin.</summary>
internal static class FamilyBasisTurn
{
    internal static double[][] About(double[][] basis, int across, int normal, double angle, bool snap = true)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        // A quarter turn lays the axes on axes exactly.
        if (snap && Math.Abs(sin) <= 1e-9) sin = 0;
        if (snap && Math.Abs(cos) <= 1e-9) cos = 0;
        return [.. basis.Select(image =>
        {
            double[] turned = [.. image];
            turned[across] = cos * image[across] - sin * image[normal];
            turned[normal] = sin * image[across] + cos * image[normal];
            return turned;
        })];
    }

    /// <summary>The place of <paramref name="point"/> turned by <paramref name="angle"/> without snapping, to match the cap,
    /// about the line along the third axis that stands at <paramref name="axisAcross"/> and <paramref name="axisNormal"/> along the
    /// two axes.</summary>
    internal static double[] Point(double[] point, double axisAcross, double axisNormal, int across, int normal, double angle)
    {
        double[] radius = [.. point];
        radius[across] -= axisAcross;
        radius[normal] -= axisNormal;
        var turned = About([radius], across, normal, angle, snap: false)[0];
        turned[across] += axisAcross;
        turned[normal] += axisNormal;
        return turned;
    }
}

/// <summary>
/// The turn of an instance by a labelled angle between a plane of it and a line that no type turns, in the plane it stands on.
/// The instance turns about its origin by the change of the label from the angle the file stores (<c>Stored</c>), in the plane of
/// the axes <c>Across</c> and <c>Normal</c>, from the first towards the second; <c>Factor</c> (1 or -1) makes the change of the
/// label the way the plane turns, as the saved type draws the two.
/// </summary>
internal sealed record FamilyAngleTurn(long ParameterId, double Stored, int Across, int Normal, int Factor)
{
    /// <summary>Whether the instance follows a ray with a known direction rather than the nearest turn of a line.</summary>
    public bool Directed { get; init; }

    /// <summary>The basis of the instance in the type whose values are given, or why the type has none: an
    /// angle that is no angle between two lines, or one the nearest turn of which is not the one Revit takes.</summary>
    internal (double[][]? Basis, RvtFamilyRefusal? Refusal) Turned(double[][] basis, IReadOnlyDictionary<long, double> values)
    {
        if (!values.TryGetValue(ParameterId, out double value)) return (null, new("underdetermined", ParameterId.ToString(CultureInfo.InvariantCulture)));
        double angle = Factor * (value - Stored);
        // A line has no way: the angle turns the plane by the nearest turn only while it is within a quarter turn of the saved one.
        if (!(value > 0 && value < Math.PI && (Directed || Math.Abs(angle) < Math.PI / 2 - 1e-6)))
            return (null, new("unsupported-construct", $"angle {ParameterId.ToString(CultureInfo.InvariantCulture)} that turns an instance"));
        return (FamilyBasisTurn.About(basis, Across, Normal, angle), null);
    }
}

/// <summary>
/// The turn of an instance that stands along a line a label gives the angle to a plane (the leg of a bend): the instance turns
/// with the line, about the axis square to the sketch of the line, by the change of the label from the angle the file stores.
/// <c>Across</c> and <c>Normal</c> are the two axes the turn is in, from the first towards the second, and <c>Factor</c> (1 or -1)
/// is the side of the stored plane ray the angle is measured on. The origin of the instance is placed by the relations of the
/// model (<c>Along</c>, the two that run it along the leg by the length <c>LengthParameterId</c> less <c>Back</c>, the depth of
/// the instance as saved). Where the loaded family calculates the two planes the instance is held by (<c>OnLegEquation</c>, the
/// plane that lies on the leg, and <c>OnMarkerEquation</c>, the plane at its far end, whose offset along its axis goes along
/// the leg as <c>MarkerSign</c> says), a type gives <c>RunParameterId</c>, the length of the leg less that depth, and
/// <c>OffLegParameterId</c>, how far the plane on the leg lies off the leg, which must be none.
/// </summary>
internal sealed record FamilyLegTurn(long ParameterId, double Stored, int Across, int Normal, int Factor, long LengthParameterId, double Back,
    int OnLegEquation, int OnMarkerEquation, int MarkerSign, IReadOnlyList<int> Along)
{
    /// <summary>The numbers of a type that a loaded family calculates (<c>FamilyHeldPlaces</c>), once it does.</summary>
    public long? RunParameterId { get; init; }

    public long? OffLegParameterId { get; init; }

    /// <summary>The basis of the instance in the type that gives the label <paramref name="values"/>, or why the type has none: a
    /// label it gives no value, or one that is no angle between a plane and a line (nothing but the open range from 0 to a half
    /// turn leaves the line a leg), a leg with no length for the instance, or a plane that lies off the leg.</summary>
    internal (double[][]? Basis, RvtFamilyRefusal? Refusal) Turned(double[][] basis, IReadOnlyDictionary<long, double> values)
    {
        RvtFamilyRefusal Missing(long id) => new("underdetermined", id.ToString(CultureInfo.InvariantCulture));
        RvtFamilyRefusal Inconsistent(long id) => new("inconsistent", id.ToString(CultureInfo.InvariantCulture));
        if (!values.TryGetValue(ParameterId, out double value)) return (null, Missing(ParameterId));
        if (!(value > 0 && value < Math.PI)) return (null, Inconsistent(ParameterId));
        // A leg no longer than the instance is deep has no place for it along the leg.
        long runId = RunParameterId ?? LengthParameterId;
        if (!values.TryGetValue(runId, out double run)) return (null, Missing(runId));
        if (!(run > (RunParameterId == null ? Back : 0))) return (null, Inconsistent(runId));
        if (OffLegParameterId is long off)
        {
            if (!values.TryGetValue(off, out double away)) return (null, Missing(off));
            if (!(Math.Abs(away) <= 1e-6)) return (null, Inconsistent(off));
        }
        return (FamilyBasisTurn.About(basis, Across, Normal, Factor * (value - Stored)), null);
    }
}

/// <summary>
/// The turn of an instance that stands on the cap of a revolution whose angle a parameter gives. The cap, and the instance with
/// it, turn about the axis of the revolution by the change of that angle from the one the file stores; the instance stands on the
/// axis, so only its basis turns. <c>Across</c> and <c>Normal</c> are the two axes the turn is in, from the first towards the
/// second, and <c>Factor</c> (1 or -1) makes the change of the angle of the file the angle of that turn (the side of the axis the
/// profile is on, and the way the sketch plane faces). A start or end angle without a parameter is held as stored. <c>Fixed</c>
/// are the variables of the revolution: the instance is carried only by a revolution that no type moves. An instance off the axis
/// has a <c>Frame</c> too: its origin turns about the axis as well, and of the revolution only the variables of the frame may move,
/// as far as the frame allows.
/// </summary>
internal sealed record FamilyStandTurn(int RevolutionId, long? StartParameterId, double StartStored, long? EndParameterId,
    double EndStored, bool AtEnd, int Across, int Normal, int Factor)
{
    public IReadOnlyList<int> Fixed { get; init; } = [];

    /// <summary>Where an instance off the axis stands, and where the axis and the sketch plane stand; null for one on the axis.</summary>
    public FamilyStandFrame? Frame { get; init; }

    /// <summary>The label of an angle to a line that the instance is aligned to and that turns with the cap: a type that gives it
    /// another turn than the cap's is refused (the alignment would turn the instance off the cap); null for none.</summary>
    public long? LineParameterId { get; init; }

    /// <summary>The value of <see cref="LineParameterId"/> that the file stores.</summary>
    public double LineStored { get; init; }

    /// <summary>Where that line starts, across and along the sketch plane: it turns about its start, which must be where the cap
    /// turns about (the axis) once the type turns it; null with no such line.</summary>
    public (int Across, int Normal)? LineStart { get; init; }

    /// <summary>The variables the relations must determine for the turn.</summary>
    internal IEnumerable<int> Used => Frame is { } frame
        ? Fixed.Concat(frame.Variables).Concat(LineStart is { } start ? [start.Across, start.Normal] : []) : Fixed;

    /// <summary>The tag of the plane of the instance that a locked alignment holds to the line that turns with the cap
    /// (<c>FindStandImage</c>): the relation holds in the frame the instance has before it turns, so what the model holds of that
    /// plane is its place in that frame. -1 for none.</summary>
    public int ImageTag { get; init; } = -1;

    /// <summary>The angle the cap, and the instance with it, are turned in the type whose values are given, or why the type has
    /// none: a parameter it gives no value, a turn through nothing or more than a whole turn, as the revolution is refused.</summary>
    internal (double Angle, RvtFamilyRefusal? Refusal) AngleOf(IReadOnlyDictionary<long, double> values)
    {
        const double Tolerance = 1e-6;
        foreach (long parameter in new[] { StartParameterId, EndParameterId, LineParameterId }.OfType<long>())
            if (!values.ContainsKey(parameter)) return (0, new("underdetermined", parameter.ToString(CultureInfo.InvariantCulture)));
        double start = StartParameterId is long first ? values[first] : StartStored;
        double end = EndParameterId is long last ? values[last] : EndStored;
        // The caps are numbered for a turn that runs from the start angle up to the end angle, or, for an instance off the axis,
        // down from it (seen so); a type that reverses the way the file runs the turn is not known.
        double turn = Frame == null ? end - start : (end - start) * Math.Sign(EndStored - StartStored);
        if (!(turn > Tolerance && turn <= 2 * Math.PI + Tolerance)) return (0, new("unsupported-construct", $"sweep of {RevolutionId}"));
        // A whole turn has no cap to stand on.
        if (turn >= 2 * Math.PI - Tolerance) return (0, new("unsupported-construct", $"whole turn of revolution {RevolutionId} that holds an instance"));
        return (Factor * (AtEnd ? end - EndStored : start - StartStored), null);
    }

    /// <summary>How far the turn by <paramref name="angle"/> moves the origin of an instance off the axis, which stands at the
    /// places <paramref name="positions"/> of the variables <paramref name="origin"/> (the axis at those of the frame).</summary>
    internal double[] OriginMoved(IReadOnlyList<int> origin, IReadOnlyList<double> positions, double angle)
    {
        double[] at = [.. origin.Select(variable => positions[variable])];
        var turned = FamilyBasisTurn.Point(at, positions[Frame!.AxisAcross], positions[Frame.AxisNormal], Across, Normal, angle);
        return [.. turned.Select((value, axis) => value - at[axis])];
    }

    /// <summary>The basis of the instance in the type whose values and solved places are given, and for an instance off the axis
    /// its origin (null for one on it), or why the type has none: a parameter it gives no value, a turn through nothing or more
    /// than a whole turn, as the revolution is refused, or a revolution the type moves.</summary>
    internal (double[][]? Basis, double[]? Origin, RvtFamilyRefusal? Refusal) Turned(double[][] basis, IReadOnlyList<int> origin,
        IReadOnlyDictionary<long, double> values, IReadOnlyList<double> positions, IReadOnlyList<FamilyVariable> variables)
    {
        const double Tolerance = 1e-6;
        var (angle, refusal) = AngleOf(values);
        if (refusal != null) return (null, null, refusal);
        // Carried as the saved type has it only while the revolution itself stays where the file has it, but for its frame.
        if (Fixed.Any(variable => Frame?.Variables.Contains(variable) != true
                && !(Math.Abs(positions[variable] - variables[variable].Stored) <= Tolerance)))
            return (null, null, new("unsupported-construct", $"turn of revolution {RevolutionId} that holds an instance"));
        if (Frame is not { } frame) return (FamilyBasisTurn.About(basis, Across, Normal, angle), null, null);
        // The line the instance is aligned to turns with the cap: by the change of its label, against the turn of the basis (the
        // line is turned the way the angle between it and its plane grows). Where a label below zero would turn it is not known.
        if (LineParameterId is long line)
        {
            double label = values[line];
            double capStored = AtEnd ? EndStored : StartStored;
            long? capParameter = AtEnd ? EndParameterId : StartParameterId;
            double cap = capParameter is long parameter ? values[parameter] : capStored;
            double scale = Math.Max(Math.Max(Math.Abs(label), Math.Abs(LineStored)), Math.Max(Math.Abs(cap), Math.Abs(capStored)));
            // A small angular mismatch can open a large gap at the far end of the line. Allow only roundoff in the angle differences.
            double roundoff = 4 * (Math.BitIncrement(1.0) - 1.0) * scale;
            if (!(double.IsFinite(label) && label >= 0 && Math.Abs(label - LineStored + angle) <= roundoff))
                return (null, null, new("unsupported-construct", $"angle {line.ToString(CultureInfo.InvariantCulture)} that turns a line of an instance"));
        }
        // A line that is turned about its start is turned with the cap only where it starts at the axis.
        if (LineStart is { } at && angle != 0
            && !(Math.Abs(positions[at.Across] - positions[frame.AxisAcross]) <= Tolerance && Math.Abs(positions[at.Normal] - positions[frame.AxisNormal]) <= Tolerance))
            return (null, null, new("unsupported-construct", $"turn of revolution {RevolutionId} that holds an instance"));
        // The instance keeps its place from the axis and from the plane of the sketch as the file has it, however far the revolution
        // stands from the origin: what moves them apart is not known.
        if (!(Math.Abs(positions[frame.OriginAcross] - positions[frame.AxisAcross] - (variables[frame.OriginAcross].Stored - variables[frame.AxisAcross].Stored)) <= Tolerance
                && Math.Abs(positions[frame.OriginNormal] - positions[frame.AxisNormal] - (variables[frame.OriginNormal].Stored - variables[frame.AxisNormal].Stored)) <= Tolerance))
            return (null, null, new("unsupported-construct", $"turn of revolution {RevolutionId} that holds an instance"));
        // Snapping the rotation at a large radius can move the instance away from the generated cap.
        return (FamilyBasisTurn.About(basis, Across, Normal, angle, snap: false), FamilyBasisTurn.Point([.. origin.Select(variable => positions[variable])],
            positions[frame.AxisAcross], positions[frame.AxisNormal], Across, Normal, angle), null);
    }
}

/// <summary>The variables that place an instance off the axis of the revolution it stands on: where it stands and where the axis
/// and the plane of the sketch (the plane the axis lies in) stand, along the two axes of the turn.</summary>
internal sealed record FamilyStandFrame(int OriginAcross, int OriginNormal, int AxisAcross, int AxisNormal)
{
    internal IEnumerable<int> Variables => [OriginAcross, OriginNormal, AxisAcross, AxisNormal];
}

/// <summary>
/// The place of an instance in a linear array of the family (a Pattern), whose members are groups of one instance each, equally
/// spaced: <c>Index</c> along the array, 0 for the original. A type gives the array as many members as its count parameter,
/// <c>CountParameterId</c>, holds, or <c>Stored</c>, the count of the saved type, when it has none. The file stores the members
/// of that count only. An array that holds its second member places the others at its spacing, so a type of fewer members has
/// none beyond its count. One that holds its last member (<c>LastHeld</c>) spreads them between the first and the last, which
/// puts them where the file has them only at the stored count. A type may give an array that holds its second member more members
/// than the file stores: Revit was measured to add them along the line of the first two, which the file does not say. Any other
/// count is refused, as one below two, which Revit has no array of.
/// </summary>
internal sealed record FamilyArrayPlace(int ArrayId, long? CountParameterId, int Index, int Stored, bool LastHeld)
{
    /// <summary>The most members a type may give an array that goes past its stored ones: a count above it is refused before any
    /// member is placed. It is a bound on the work (each member of cutters is one more void to join to the form, and the join grows
    /// faster than the count when the voids overlap it), not a limit of Revit; the same in the page (<c>MAX_ADDED_ARRAY</c>).</summary>
    internal const int MaxExtendedMembers = 100;

    /// <summary>Whether the member cuts a form out (<see cref="FamilyModel.CutForms"/>): the members beyond the stored ones then cut
    /// (FamilyCutForms), else they are drawn (ElementMeshes.AddMembers).</summary>
    public bool Cutter { get; init; }

    /// <summary>The parameter that gives the radius of a radial array (a member of one holds its last: it keeps the stored count);
    /// null for any other array. A type that gives it no size is refused: every member would stand at the centre.</summary>
    public long? RadiusParameterId { get; init; }

    /// <summary>In an array that holds its last member, whether a relation reads a member between the first and the last:
    /// another count moves it.</summary>
    public bool BetweenRead { get; init; }

    // The count a type gives the array; null when it gives none, or one that is no whole number.
    internal int? Count(IReadOnlyDictionary<long, double> values) =>
        CountParameterId is not long parameter ? Stored
        : values.TryGetValue(parameter, out double count) && count == Math.Floor(count) && count is >= 0 and <= int.MaxValue ? (int)count
        : null;

    /// <summary>Whether the type has this member: its count is more than the index.</summary>
    public bool Shows(IReadOnlyDictionary<long, double> values) => Count(values) is int count && Index < count;

    /// <summary>The refusal of a type that gives the array a count whose members are not known; null for one whose are.</summary>
    /// <param name="values">The values of the type.</param>
    /// <param name="unseen">Checks whether the type hides all members of the given array, if its count would otherwise be refused.</param>
    public RvtFamilyRefusal? Refusal(IReadOnlyDictionary<long, double> values, Func<int, bool>? unseen = null) =>
        RadiusParameterId is long radius && !(values.GetValueOrDefault(radius, double.NaN) > 1e-6) ? new("unsupported-construct", $"radius of array {ArrayId}")
        : Count(values) is int count && count >= 2
            && ((count <= Stored || !LastHeld && Stored >= 2 && count <= MaxExtendedMembers)
                && (!LastHeld || count == Stored) || !BetweenRead && unseen?.Invoke(ArrayId) == true) ? null
        : new("unsupported-construct", $"count of array {ArrayId}");
}

/// <summary>
/// A group of related coordinates without a level, a pinned plane or an oldest element of a kind that was seen to hold its group.
/// Which element Revit holds then was not established, but it holds one where it is stored. The relations of a group measure
/// only distances within it, so a type whose relations the stored places of the group already meet leaves it where it is,
/// whichever element holds it. The model holds the oldest, <c>ElementId</c>, and a type that moves any of <c>Variables</c> from
/// its stored value is refused. A group that is <c>Verified</c> is held by its oldest element, an ordinary reference plane or a
/// straight line of a sketch of its own that holds no form, drawn or not (one the Revit API called a model line), which Revit
/// held in every type of the families it was compared with: a type may move the rest of it. It is still listed, for a family that
/// lays this one into its own (the group stays where the host has it there, and a profile is solved with every stay unverified).
/// </summary>
internal sealed record FamilyStay(IReadOnlyList<int> Variables, int ElementId, bool Verified = false);

/// <summary>A place that the oldest element it belongs to holds where it is stored, when the relations leave a place of its group free
/// and a type moves what that place is tied to (see <see cref="FamilyModel.HoldOrder"/>); <c>Verified</c>: the oldest element is a reference plane, the one kind seen to stay.</summary>
internal readonly record struct FamilyHold(int Variable, bool Verified);

/// <summary>
/// A plane of a placed instance of a loaded family that misses the point the instance stands at, or a planar face of the shape
/// the file stores for its symbol or a reference line of it wherever it is, that a dimension measures.
/// Where it stands depends on what the loaded family is given; the model holds it as far from that point as the saved type has
/// it, which is where it is in every type that gives the instance what the saved type does: the same number for each of
/// <c>Inputs</c>, the parameters of the host that the instance and its symbols follow, the type of the instance among them. A
/// type that gives one of them another number, or none, is refused with <c>Detail</c>, whether or not it shows the instance.
/// The offsets, the turn and the mirror of the profile of a sweep that parameters give are held so too: as the file stores them,
/// in every type that gives those parameters, the <c>Inputs</c> of the sweep, what the saved type does. So is the profile of a
/// loaded profile family whose formulas the host could change (they are not calculated): its <c>Inputs</c> are the parameters
/// of the host that drive it. <c>ElementId</c> is the instance or the sweep.
/// </summary>
internal sealed record FamilyHeldPlane(int ElementId, IReadOnlyList<long> Inputs, string Detail)
{
    /// <summary>For an instance, the coordinates of what its symbol has that are held, each by a relation of the model; where
    /// the loaded family places them, they are calculated for each type instead (<c>FamilyHeldPlaces</c>).</summary>
    public IReadOnlyList<FamilyHeldOffset> Offsets { get; init; } = [];
}

/// <summary>The coordinate along <c>Axis</c> of what a symbol has at the geometry tag <c>Tag</c>, held <c>Offset</c> from the
/// point the instance stands at by the relation <c>Equation</c> of the model. <c>End</c> is the end (0 or 1) of the line with that
/// tag, where only that end is held and not the whole line.</summary>
internal sealed record FamilyHeldOffset(int Tag, int Axis, double Offset, int Equation, int? End = null);

/// <summary>
/// The formulas of a loaded profile family that give lengths of the profile of the sweep <c>SweepId</c> from what the host
/// drives (<c>Parameters</c>, by the parameter of the profile) and what the saved type holds for the rest (<c>Values</c>). Each of
/// <c>Synthetic</c>, a length of the profile that a formula gives and the host does not drive, is a parameter of its own in the
/// relations of the model, under a number that no parameter of a file has (<see cref="FirstSyntheticId"/> and above): what a type
/// gives it is what the formulas give for the type (<see cref="FamilyProfileValues"/>), or what the saved type holds where they do
/// not reproduce it. <c>HoldDetail</c> is the detail of the hold of the profile as saved (<see cref="FamilyHeldPlane"/>) that the
/// formulas make, which calculating them replaces: of its inputs only <c>Associated</c> stay, the host parameters that give the
/// offsets, the turn or the flip of the profile (the sweep's own properties), which are held as saved whatever the formulas give.
/// </summary>
internal sealed record FamilyProfileFormulas(int SweepId, FamilyLoadedFormulas Formulas, IReadOnlyDictionary<long, long> Parameters,
    IReadOnlyDictionary<long, double> Values, IReadOnlyDictionary<long, long> Synthetic, string HoldDetail)
{
    /// <summary>Above the parameters of a file (their keys are 32-bit), and exact in a page, where a number is a double.</summary>
    public const long FirstSyntheticId = 1L << 40;

    public IReadOnlyList<long> Associated { get; init; } = [];

    /// <summary>The parameters of the profile family that a formula gives or its geometry measures.</summary>
    public IReadOnlySet<long> Formulated { get; init; } = new HashSet<long>();

    /// <summary>Whether the one parameter the host drives has a formula, and the one length of the profile is what that formula is
    /// of: the length is then the number that makes the formula give what the host drives.</summary>
    public bool Inverse { get; init; }
}

/// <summary>A side of a profile that a locked thickness holds beside another side: it runs as that side runs in the type, at
/// <c>Offset</c> from it, square to both. <c>Leader</c> and <c>Follower</c> are u and v of the two ends of each line; the u of the
/// follower is placed by the relations and its v by this.</summary>
internal sealed record FamilyParallel(IReadOnlyList<int> Leader, IReadOnlyList<int> Follower, double Offset, int SourceElementId);

/// <summary>The forms of a family and the relations that place them.</summary>
internal sealed record FamilyModel(IReadOnlyList<FamilyVariable> Variables, IReadOnlyList<FamilyEquation> Equations,
    IReadOnlyList<FamilyExtrusion> Extrusions)
{
    /// <summary>The slopes of lines of guide sketches, which no parameter gives. They place nothing: a type is solved without them,
    /// and refused (inconsistent) where they do not hold with what that places, with the arcs and with the groups that stay
    /// (<see cref="FamilyStay"/>).</summary>
    public IReadOnlyList<FamilyEquation> Guides { get; init; } = [];

    /// <summary>The corners of a profile that two of its lines end together at, where the sketch joins them by no relation of its
    /// own (see <see cref="FamilyRecords.MadeJoints"/>): each end is placed by what the sketch holds, and the profile is closed
    /// only where the two coincide (the first two coordinates of each vertex are those of the plane of the profile).</summary>
    public IReadOnlyList<FamilyGap> Meetings { get; init; } = [];

    /// <summary>Pairs of variables that a type must give two values: where it gives one value, a relation that reads one of them from
    /// the other (a line held in a plane that leans by their difference) leaves a place free, and the type is refused (inconsistent).</summary>
    public IReadOnlyList<FamilyApart> Apart { get; init; } = [];

    public IReadOnlyList<FamilyRevolution> Revolutions { get; init; } = [];

    public IReadOnlyList<FamilySweep> Sweeps { get; init; } = [];

    public IReadOnlyList<FamilyCombination> Combinations { get; init; } = [];

    /// <summary>The members of combinations that no type moves, which no relation reads and the file stores whole: each is the
    /// faces the file holds for it, looking out of it, in every type (empty until the saved state is checked). Their shape is
    /// whatever the file says, curves this does not build included.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> Frozen { get; init; } = new Dictionary<int, IReadOnlyList<GeoFace>>();

    /// <summary>The places of the members of <see cref="Frozen"/> that are read as forms (<see cref="FamilyRecords.StoredForms"/>), by
    /// member: the member is the faces the file stores in a type that leaves all of them where they are stored, and the type is refused
    /// for the reason the form was not built where it moves any.</summary>
    public IReadOnlyDictionary<int, FamilyStoredPlaces> Stored { get; init; } = new Dictionary<int, FamilyStoredPlaces>();

    /// <summary>For each measured parameter that a catalogue row is given as the saved type has it: the places it measures, which a
    /// type may not move, as the value would then be another one.</summary>
    public IReadOnlyList<FamilyStoredPlaces> Measured { get; init; } = [];

    /// <summary>The forms that are cut by instances of loaded families, with the elements of those instances. The file stores such
    /// a form cut; it is computed whole and cut by the voids of the instances (FamilyCutForms), in the page as well.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<int>> CutForms { get; init; } = new Dictionary<int, IReadOnlyList<int>>();

    /// <summary>The parameter that decides whether a void of a combination cuts ("Cuts Geometry"), by the void: a type that gives
    /// it zero cuts nothing with that void, which then is no part of its combination.</summary>
    public IReadOnlyDictionary<int, long> VoidCutParameters { get; init; } = new Dictionary<int, long>();

    public IReadOnlyList<FamilyPlacement> Placements { get; init; } = [];

    /// <summary>The parameters that give faces of forms their material: a type that stores a material for one is not
    /// read, as which faces get it is not.</summary>
    public IReadOnlyList<long> FaceMaterialParameters { get; init; } = [];

    /// <summary>The labels of each leg that a label turns about its start: its angle to the stub, which a type gives between
    /// nothing and a half turn, and its length, which is more than none. A type that gives either anything else is refused.</summary>
    public IReadOnlyList<(long Angle, long Length)> TurnedLegs { get; init; } = [];

    /// <summary>The ends of arcs that lie on their circles where the relations alone do not put them (see <see cref="FamilyArcEnd"/>).</summary>
    public IReadOnlyList<FamilyArcEnd> ArcEnds { get; init; } = [];

    /// <summary>The sides that a thickness holds beside a side that turns with the type (see <see cref="FamilyParallel"/>).</summary>
    public IReadOnlyList<FamilyParallel> Parallels { get; init; } = [];

    /// <summary>The groups of related coordinates that no element of a checked kind holds (see <see cref="FamilyStay"/>).</summary>
    public IReadOnlyList<FamilyStay> Stays { get; init; } = [];

    /// <summary>Every place an element belongs to that nothing anchors, the oldest element first. Where the relations leave places
    /// of a group free that a type does not leave as stored (the ends of a beam spaced evenly about its centre, while a dimension from
    /// one end grows), Revit kept the oldest element where it was and moved the rest, as it did for a group with no anchor at all
    /// (see <see cref="FamilyStay"/>). Only <see cref="FamilySolver.Solve"/> with <c>keepStored</c> looks at them, and only for a type
    /// it would refuse for lacking a place otherwise, so that no type that is computed without them changes.</summary>
    public IReadOnlyList<FamilyHold> HoldOrder { get; init; } = [];

    /// <summary>The planes, faces and lines of instances, and the profiles of sweeps, that stand where the saved type has them
    /// (see <see cref="FamilyHeldPlane"/>).</summary>
    public IReadOnlyList<FamilyHeldPlane> HeldPlanes { get; init; } = [];

    /// <summary>The variable of each reference plane and straight line that the relations place, by element and the axis it is
    /// a coordinate along.</summary>
    public IReadOnlyDictionary<(int ElementId, int Axis), int> Places { get; init; } = new Dictionary<(int, int), int>();

    /// <summary>The loaded profile families whose formulas give lengths of a profile (see <see cref="FamilyProfileFormulas"/>).</summary>
    public IReadOnlyList<FamilyProfileFormulas> ProfileFormulas { get; init; } = [];

    /// <summary>The forms no type draws that relations name (voids, forms not shown at the Fine detail level): their variables
    /// take part in the relations, and nothing but the saved state looks at them.</summary>
    public IReadOnlyList<FamilyExtrusion> UnseenExtrusions { get; init; } = [];

    public IReadOnlyList<FamilyRevolution> UnseenRevolutions { get; init; } = [];

    public IReadOnlyList<FamilySweep> UnseenSweeps { get; init; } = [];
}

/// <summary>The value of every variable for one type, or why there is none.</summary>
internal sealed record FamilySolution(double[]? Positions, RvtFamilyRefusal? Refusal)
{
    /// <summary>The element IDs involved in an inconsistency, for retrying only the affected arc shapes.</summary>
    internal IReadOnlySet<long>? Conflicts { get; init; }

    /// <summary>The variables whose place depends on which of the weak relations that contradict each other Revit lets go: nothing
    /// the family draws or places reads them (<see cref="FamilySolver"/>), and a host that reads a place of it must not.</summary>
    public IReadOnlySet<int> Unsettled { get; init; } = new HashSet<int>();
}

/// <summary>The variables a form kept as the file stores it stands on, the reason a type that moves one is refused with, and the
/// parameters that show it and give it its material (null for none): a type that gives either another value than the saved type
/// is refused too, as what the form looks like then was not read.</summary>
internal sealed record FamilyStoredPlaces(IReadOnlyList<int> Variables, RvtFamilyRefusal Why, long? VisibilityParameterId = null,
    long? MaterialParameterId = null)
{
    public IEnumerable<long> Parameters => new[] { VisibilityParameterId, MaterialParameterId }.OfType<long>();
}
