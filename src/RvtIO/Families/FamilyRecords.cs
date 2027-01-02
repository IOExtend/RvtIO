using System.Runtime.CompilerServices;
using RvtIO.BuiltIns;

namespace RvtIO.Families;

/// <summary>What a dimension or an alignment measures: an element, a tag of its geometry and a sub tag. The sub tag is -1
/// for a whole face, edge or line, and 0 or 1 for an end of a line or an edge.</summary>
internal readonly record struct FamilyReference(int ElementId, int GeometryTag, int SubTag);

/// <summary>A linear dimension or an alignment. Segment i lies between references i and i + 1 along <c>Axis</c>.
/// <c>ParameterIds</c> holds -1 for a segment without a label; <c>DrivenSegments</c> are those the family's dimension
/// manager computes from others.</summary>
internal sealed record FamilyDimensionRecord(int Id, bool IsAlignment, double[] Axis, long Flags,
    IReadOnlyList<long> SegmentFlags, IReadOnlyList<FamilyReference> References, IReadOnlyList<long> ParameterIds,
    IReadOnlyList<double> SegmentValues, IReadOnlySet<int> DrivenSegments)
{
    /// <summary>An unlocked, unlabelled dimension that is no equality only shows a distance and holds nothing.</summary>
    public bool OnlyShows => !IsAlignment && (FamilyRules.IsKnownDimensionFlags(false, Flags) || Flags == 13)
        && (Flags & FamilyRules.EqualityDimensionFlag) == 0 && ParameterIds.All(parameter => parameter == -1)
        && SegmentFlags.All(flags => flags == FamilyRules.UnlockedSegmentFlag);

    // Revit 2022 writes the equality bit on some lengths of one segment and drives them as any other length: 136 and 137 on
    // locked labelled ones, 136 on an unlocked labelled one, 140 on unlocked ones that the dimension manager does not compute from others, labelled or not.
    // Segments none of which is marked equal have nothing to be equal to.
    private bool IsLengthWithEqualityBit => !IsAlignment
        && (Flags is 136 or 137 && ParameterIds is [not -1] && SegmentFlags is [FamilyRules.LockedSegmentFlag]
            // 136 on one unlocked labelled length of two references that nothing computes: Revit 2022 placed its planes at the
            // distance the label gives in each type of a family it was seen in, as it does for a length of flags 12.
            || Flags is 136 && ParameterIds is [not -1] && SegmentFlags is [FamilyRules.UnlockedSegmentFlag] && References.Count == 2
                && DrivenSegments.Count == 0
            || Flags is 140 && SegmentFlags.Count > 0 && SegmentFlags.All(flags => flags == FamilyRules.UnlockedSegmentFlag)
                && DrivenSegments.Count == 0
            // 141 (140 and the bit 0x1) was seen only on one unlocked unlabelled segment between two references that nothing computes,
            // and Revit 2022 drives it as 140 does.
            || Flags is 141 && SegmentFlags is [FamilyRules.UnlockedSegmentFlag] && ParameterIds is [-1] && References.Count == 2
                && DrivenSegments.Count == 0);

    /// <summary>An equality of two or more segments that are all locked, unlabelled, at one length. Whether the padlock locks the
    /// chain or each segment, every segment keeps that length in every type, which is how it is held; the equality adds nothing.</summary>
    public bool IsLockedEquality => IsEquality && !SpacesArray && SegmentFlags.Count > 1 && SegmentValues.Count == SegmentFlags.Count
        && SegmentFlags.All(flags => flags == FamilyRules.EqualLockedSegmentFlag) && ParameterIds.All(parameter => parameter == -1)
        && SegmentValues.All(value => Math.Abs(Math.Abs(value) - Math.Abs(SegmentValues[0])) <= 1e-9);

    // Revit 2022 writes the flags of an array's spacing (12 with the bit 0x40) on one locked unlabelled length of two references too:
    // a window's frame, which holds a reference plane at a face of its host. It holds that length as any locked one.
    private bool IsLockedLengthWithTheBit0x40 => !IsAlignment && Flags == FamilyRules.ArraySpacingFlags
        && SegmentFlags is [FamilyRules.LockedSegmentFlag] && ParameterIds is [-1] && References.Count == 2;

    /// <summary>A length of one segment labelled with the built-in length of the instance, whose flags carry the bit Revit adds
    /// for it. It is a label as any other: each type stores a value for that parameter.</summary>
    public bool IsInstanceLength => !IsAlignment && FamilyRules.IsInstanceLengthFlags(Flags)
        && ParameterIds is [var parameter] && FamilyRules.IsInstanceLength(parameter);

    /// <summary>A flag-141 dimension of unlocked segments with no label, one segment fewer than its references: shown only. A sketch
    /// that nothing reads may hold it (FindDraggedSketches); the relations of one are not read.</summary>
    public bool IsUnlockedShown141 => Flags is 141 && SegmentFlags.Count > 0 && SegmentFlags.All(flags => flags == FamilyRules.UnlockedSegmentFlag)
        && ParameterIds.All(parameter => parameter == -1) && References.Count == SegmentFlags.Count + 1 && DrivenSegments.Count == 0;

    /// <summary>Whether the flags are those of a dimension whose relations were checked against Revit.</summary>
    public bool HasKnownFlags => SpacesArray || IsLengthWithEqualityBit || IsInstanceLength || IsLockedLengthWithTheBit0x40
        || IsShownLengthWithTheBit0x1 || IsLockedWithoutTheBit0x8 || FamilyRules.IsKnownDimensionFlags(IsAlignment, Flags);

    // Flags 4 of a length and 6 of an alignment (12 and 14 less the bit 0x8): seen, and checked against Revit, only on locked ones of
    // two references, labelled or not, that nothing computes. What the bit means for any other is not known.
    private bool IsLockedWithoutTheBit0x8 => Flags == (IsAlignment ? 6 : 4) && SegmentFlags is [FamilyRules.LockedSegmentFlag]
        && References.Count == 2 && DrivenSegments.Count == 0;

    // Flags 13 (12 and the bit 0x1): Revit 2022 shows such a length unlocked and unlabelled, with one value in every type, as it does
    // one of flags 12. What the bit means for a locked or a labelled one was not seen, so those stay unknown.
    private bool IsShownLengthWithTheBit0x1 => Flags == 13 && OnlyShows;

    /// <summary>A dimension whose segments keep equal lengths.</summary>
    public bool IsEquality => SpacesArray || !IsAlignment && !IsLengthWithEqualityBit && (Flags & FamilyRules.EqualityDimensionFlag) != 0;

    /// <summary>A dimension an array lists as one that keeps its members equally spaced (<see cref="FamilyArrayRecord"/>), which
    /// it is: unlabelled, every segment an equality, with the flags <see cref="FamilyRules.ArraySpacingFlags"/>.</summary>
    public bool SpacesArray { get; init; }

    /// <summary>The point the file keeps for each reference (<c>Dimension.m_refPnts</c>), null where it has none. A dimension
    /// along no axis is measured from it for a reference plane that does not cross the dimension: it is the point of the plane
    /// that the dimension line leaves from, the centre of a hexagon for a plane through its centre.</summary>
    public IReadOnlyList<double[]>? RefPoints { get; init; }
}

/// <summary>A linear array of the family (a Pattern): the parameter its count is labelled with (null for none), its members,
/// each a group, the original first and then the copies in the order the array places them, the dimensions that keep them
/// equally spaced, one along each axis, and whether it holds its last member rather than its second.</summary>
internal sealed record FamilyArrayRecord(int Id, long? CountParameterId, IReadOnlyList<int> Groups, IReadOnlyList<int> DimensionIds,
    bool LastHeld);

/// <summary>A radial array of the family (a RadialArray) whose members are one group each: the parameter its count is labelled
/// with (null for none), its groups, the original first, the angle each is turned by from the original, the circle its radius is
/// measured on, whether the members turn with it, and the offset it adds to a copy.</summary>
internal sealed record FamilyRadialArrayRecord(int Id, long? CountParameterId, IReadOnlyList<int> Groups, IReadOnlyList<double> Angles,
    FamilyArc Circle, bool TurnsMembers, double[] Offset);

/// <summary>The circle or arc a curve is: its centre, the unit axes of its plane, its radius, and the angles of its ends
/// (a point of it is the centre plus the radius times the cosine of the angle along <c>XAxis</c> and the sine along
/// <c>YAxis</c>).</summary>
internal sealed record FamilyArc(double[] Center, double[] XAxis, double[] YAxis, double Radius, double StartAngle,
    double EndAngle);

/// <summary>The ellipse or the part of one a curve is (GEllipse): its centre, the unit axes of its plane, its semi-axes along
/// them, and the angles of its ends (a point of it is the centre plus <c>XRadius</c> times the cosine of the angle along
/// <c>XAxis</c> and <c>YRadius</c> times the sine along <c>YAxis</c>).</summary>
internal sealed record FamilyEllipse(double[] Center, double[] XAxis, double[] YAxis, double XRadius, double YRadius,
    double StartAngle, double EndAngle);

/// <summary>A constraint of a sketch (VarSketchAngleConstrObj) that holds the parameter <c>Parameter</c> of the curve of the
/// ellipse <c>LineId</c> at <c>Angle</c>: 2 its turn in the sketch, 5 and 6 the angles of its start and of its end.</summary>
internal sealed record FamilyEllipseAngle(int SketchId, int LineId, int Parameter, double Angle);

/// <summary>A radius or diameter dimension of an arc: the arc it measures, its label (-1 for none), the value it holds,
/// its flags and the kind of its dimension style (<c>DimensionStyle.m_dimensionStyleType</c>; -1 when not read).</summary>
internal sealed record FamilyRadialDimension(int Id, FamilyReference Arc, long ParameterId, double Value, long Flags,
    long SegmentFlags, bool Driven, long StyleType);

/// <summary>A locked alignment of two arcs (<c>ArcAlignment</c>): the two are one circle, whatever a type gives it; where
/// each of them starts and ends is not part of it.</summary>
internal sealed record FamilyArcAlignment(int Id, FamilyReference First, FamilyReference Second, long Flags);

/// <summary>A segment of an angular dimension: the two lines or planes it measures between, its label (-1 for none), the
/// angle it holds in radians, the flags of the dimension and of the segment, and whether the family's dimension manager
/// computes it from others. A dimension of several segments is one such record for each, all with its id. A dimension of one
/// segment keeps the point of each of its two sides the angle is drawn between (<c>Rays</c>, from the corner of the angle), which
/// tell the sector the angle is measured in.</summary>
internal sealed record FamilyAngularDimension(int Id, IReadOnlyList<FamilyReference> References, long ParameterId, double Value,
    long Flags, long SegmentFlags, bool Driven)
{
    public IReadOnlyList<double[]>? Rays { get; init; }

    /// <summary>Where the dimension is drawn: the point its arc passes through and the centre of that arc, with the radius and the
    /// normal of the plane the angle is drawn in; null where the file keeps no such place for it (the sector has not been set).
    /// The point lies in the sector the angle opens to.</summary>
    public AngleSector? Sector { get; init; }
}

/// <summary>The place an angular dimension is drawn at (see <see cref="FamilyAngularDimension.Sector"/>).</summary>
internal sealed record AngleSector(double[] Origin, double[] Centre, double Radius, double[] Normal);

/// <summary>A constraint of a sketch that holds the end <c>End</c> (0 or 1) of the arc curve <c>ArcLineId</c> at an
/// angle of its own.</summary>
internal sealed record FamilyArcEndAngle(int SketchId, int ArcLineId, int End);

/// <summary>A curve element: a line of a sketch, or one in no sketch (<c>SketchId</c> 0). <c>Arc</c> is set for an arc; its
/// ends are in <c>Start</c> and <c>End</c> as for a line. A circle that is one closed arc of the sketch is two half arcs in
/// the profile of an extrusion; each half is a line of its own, with an id no element has, and <c>CircleId</c> names the
/// closed arc whose centre and radius it shares. <c>IsRevolutionAxis</c> marks the line a revolution turns about
/// (<c>RevolutionCurveData.m_axis</c>), which is no part of its profile. <c>Ellipse</c> is set for an ellipse, whose ends are
/// in <c>Start</c> and <c>End</c> too; it is no arc.</summary>
internal sealed record FamilySketchLine(int Id, int SketchId, bool IsStraight, double[] Start, double[] End,
    FamilyArc? Arc = null, int? CircleId = null, bool IsRevolutionAxis = false, FamilyEllipse? Ellipse = null, bool Pinned = false)
{
    /// <summary>The member of a 3D path this line stands for, which is the element its places count for: the copy of an edge of an
    /// extrusion has an id no element has (see <see cref="FamilyEdgeCopy"/>).</summary>
    public int? Member { get; init; }

    /// <summary>The id of half <paramref name="half"/> (0 or 1) of the circle <paramref name="circleId"/>: -(2c + 1) and -(2c + 2),
    /// which no two circles share. A half is made when the profile that holds the circle is read, so its id may be any of those.</summary>
    public static int HalfId(int circleId, int half) => -(circleId * 2 + half) - 1;
}

/// <summary>End <c>End</c> of a curve joins end <c>OtherEnd</c> of another; <c>OtherEnd</c> -1: it lies on that curve.</summary>
internal sealed record FamilySketchJoint(int LineId, int End, int OtherLineId, int OtherEnd);

/// <summary>The class of a constraint object of the solver of a sketch. <c>CurveId</c> is the curve a horizontal or vertical
/// one holds, where it is read (null for any other, and for a sketch with points); of a right angle between two lines it is the
/// first line and <c>OtherCurveId</c> the second; of a tangent join <c>Tangent</c> is the two curve ends it holds, where it is
/// read; of a distance that holds the start and the end of one curve apart <c>CurveId</c> is that curve and <c>Distance</c> the
/// length it holds.</summary>
internal sealed record FamilySketchConstraint(int SketchId, string ClassName, int? CurveId = null, int? OtherCurveId = null,
    FamilyTangentJoin? Tangent = null, double? Distance = null);

/// <summary>The ends (0 or 1) of two curves that a tangent join of a sketch holds together at one point.</summary>
internal sealed record FamilyTangentJoin(int FirstLineId, int FirstEnd, int SecondLineId, int SecondEnd);

/// <summary>A reference plane, a level or a host element. A host has no plane of its own: <c>Origin</c> and <c>Normal</c>
/// are empty, and <c>Faces</c> are the planar faces of its stored geometry.</summary>
internal sealed record FamilyPlaneRecord(int ElementId, string ClassName, long ReferenceName, double[] Origin,
    double[] Normal, bool Pinned = false, bool DefinesOrigin = false, IReadOnlyList<FamilyHostFace>? Faces = null)
{
    /// <summary>A plane that stays where it is whatever the parameters are: a level, a pinned plane, a plane that defines the
    /// origin or one of the centre planes.</summary>
    public bool Stays => Origin.Length > 0
        && (ClassName == "Level" || Pinned || DefinesOrigin || FamilyRules.IsCentreReferenceName(ReferenceName));
}

/// <summary>The sketch line a profile curve copies; <c>Reversed</c> when the curve runs from the line's end to its
/// start.</summary>
internal readonly record struct FamilyProfileCurve(int LineId, bool Reversed);

/// <summary>An extrusion: its start and end offsets from the sketch plane along <c>PlaneNormal</c> (the way it goes, which
/// is the normal of its sketch or the opposite of it), what the sketch plane follows
/// (null when nothing), its profile loops as keys of <c>ProfileCurves</c> in order, and the history of its faces and
/// edges by their geometry tags. <c>FaceMaterials</c> gives the stored material of each face tag, and <c>FaceFacets</c> how
/// many faces the file stores for it (a curved side is stored as a row of flat ones).</summary>
internal sealed record FamilyExtrusionRecord(int Id, int SketchId, double Start, double End, double[] PlaneOrigin,
    double[] PlaneNormal, FamilyReference? PlaneHost, IReadOnlyList<IReadOnlyList<int>> Loops,
    IReadOnlyDictionary<int, FamilyProfileCurve> ProfileCurves, IReadOnlyDictionary<int, int[]> FaceHistory,
    IReadOnlyDictionary<int, int[]> EdgeHistory, IReadOnlyDictionary<int, int> FaceMaterials,
    IReadOnlyDictionary<int, int>? FaceFacets = null)
{
    /// <summary>The material painted over a face, by the tag of the face (<c>GeomMaterialMarker</c>); null when none is.</summary>
    public IReadOnlyDictionary<int, int>? PaintedFaces { get; init; }

    /// <summary>Set for a blend: <c>Loops</c> are then its bottom profile, at <c>Start</c>, and its top one, at <c>End</c>,
    /// drawn in the sketch <c>SketchId</c> and in another one of the same plane; each one closed loop, the top run from the
    /// curve the side of the first bottom curve goes to, the way the sides go. A side face is in <c>FaceHistory</c> as
    /// <c>[3, bottom curve]</c>.</summary>
    public FamilyBlendRecord? Blend { get; init; }

    /// <summary>The normal of the sketch itself, where <c>PlaneNormal</c> may be the opposite of it; null when they are one.</summary>
    public double[]? SketchNormal { get; init; }

    /// <summary>The category and the material the file stores for the extrusion (<c>GenSweep.m_categoryId</c>, <c>m_materialId</c>),
    /// -1 for none; null where the extrusion is not read from them.</summary>
    public long? CategoryId { get; init; }

    public long? MaterialId { get; init; }
}

/// <summary>What a blend has besides an extrusion (<see cref="FamilyExtrusionRecord.Blend"/>): the sketch of its top profile,
/// whether the file stores its bottom and its top face looking into the solid, and how many facets the file cuts each arc of
/// either profile into, by its key in <c>ProfileCurves</c> (null, or an arc left out: not stored).</summary>
internal sealed record FamilyBlendRecord(int TopSketchId, bool BottomInward, bool TopInward,
    IReadOnlyDictionary<int, int>? ArcFacets = null)
{
    /// <summary>Set for a swept blend along one straight line: its profiles are drawn across that line, at its ends, and the
    /// bottom one at the end <c>StartEnd</c> (0 or 1) of the line <c>LineId</c>. <c>Planes</c> are the two planes each profile has
    /// along its own axes, which pass through the line.</summary>
    public FamilySweptPath? Swept { get; init; }

    /// <summary>The faces of a blend whose corners the file joins by pairs, in the order round the solid, as
    /// <see cref="FamilyBlend.Steps"/>; null where curve k of the bottom goes to curve k of the top.</summary>
    public IReadOnlyList<FamilyBlendStep>? Steps { get; init; }
}

/// <summary>The line of the path of a swept blend, which end of it the bottom profile stands at, the planes along each profile
/// (<c>Planes</c>) and the two planes the profiles are drawn on, which stand across the line at its ends (<c>Stands</c>, by key).</summary>
internal sealed record FamilySweptPath(int LineId, int StartEnd, IReadOnlyList<FamilyPlaneRecord> Planes, IReadOnlyList<int> Stands);

/// <summary>A revolution: its start and end angles (from the sketch plane, about the axis), what the sketch plane follows
/// (null when nothing), the closed loops of lines and arcs that are its profile (each curve a sketch line, with the way it is
/// run) and the sketch line it turns about.</summary>
internal sealed record FamilyRevolutionRecord(int Id, int SketchId, double StartAngle, double EndAngle, double[] PlaneOrigin,
    double[] PlaneNormal, FamilyReference? PlaneHost, IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops, int AxisLineId)
{
    /// <summary>The edges that are circles about the axis, by their tags: each is turned by an end of the sketch line named.</summary>
    public IReadOnlyDictionary<int, int>? CircleEdges { get; init; }

    /// <summary>The faces a profile curve sweeps, by their tags: each is turned by the sketch line named.</summary>
    public IReadOnlyDictionary<int, int>? SideFaces { get; init; }

    /// <summary>The faces that are the ends of the turn, by their tags: 1 for the one at the start angle and 2 for the one at the
    /// end angle, as the history of the faces names them (the caps of an extrusion are 1 and 2 the same way).</summary>
    public IReadOnlyDictionary<int, int>? CapFaces { get; init; }
}

/// <summary>The side face of a sweep that a profile curve makes along a curve of the path: the sketch lines of the two.</summary>
internal readonly record struct FamilySideFace(int ProfileLine, int PathLine);

/// <summary>A sweep of a sketched profile along a path of straight lines of a sketch: the sketch plane of the path (where it is,
/// and what it follows), its curves in order, closed or not; the profile sketch plane and its closed loops of lines and arcs;
/// <c>ProfileLine</c>, the path curve the profile stands on; <c>ProfilePlanes</c>, the planes the profile is drawn from, the one
/// across the path first and the two along it after; the side faces by their geometry tags; and the faces at the ends of a path
/// that does not close, by their geometry tags (false for the one at its start, true for the one at its end); and <c>FaceFacets</c>,
/// how many faces the file stores for each face tag (a curved side is a row of flat faces). A sweep whose profile is a profile
/// family (<c>Loaded</c>) has no profile sketch, loops or side faces of its own, and only the plane across the path.</summary>
internal sealed record FamilySweepRecord(int Id, int PathSketchId, double[] PathOrigin, double[] PathNormal, FamilyReference? PathHost,
    IReadOnlyList<FamilyProfileCurve> Path, bool Closed, int ProfileSketchId, double[] ProfileOrigin, double[] ProfileNormal,
    IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops, int ProfileLine, IReadOnlyList<FamilyPlaneRecord> ProfilePlanes,
    IReadOnlyDictionary<int, FamilySideFace> SideFaces, IReadOnlyDictionary<int, bool>? EndFaces = null,
    IReadOnlyDictionary<int, int>? FaceFacets = null)
{
    public FamilyLoadedProfile? Loaded { get; init; }

    /// <summary>For a path cut into segments, the largest angle a piece of an arc of it may turn (radians); 0 for a path that is not.</summary>
    public double MaxSegment { get; init; }

    /// <summary>The faces of the sweep that the file stores as flat faces in one plane square to an axis, by face tag: the axis
    /// and where the plane is.</summary>
    public IReadOnlyDictionary<int, (int Axis, double At)> Levels { get; init; } = new Dictionary<int, (int, double)>();

    /// <summary>Whether the profile was turned across the axis its leg runs most along (see <see cref="FamilyProfileLevel"/>).</summary>
    public bool Leveled { get; init; }

    /// <summary>The category and the material the file stores for the sweep (<c>GenSweep.m_categoryId</c>, <c>m_materialId</c>), -1
    /// for none; null where the sweep is not read from them.</summary>
    public long? CategoryId { get; init; }

    public long? MaterialId { get; init; }

    /// <summary>The edges of the sweep that run along a segment of its path, by tag, with the curve of the path each runs along:
    /// the edge swept from an end of a curve of the profile. Reversed means the stored edge runs against that curve's direction.
    /// </summary>
    public IReadOnlyDictionary<int, FamilyProfileCurve> EdgeRuns { get; init; } = new Dictionary<int, FamilyProfileCurve>();

    /// <summary>The keys the history of the sweep gives each edge, by its tag (set for a sweep of a loaded profile).</summary>
    public IReadOnlyDictionary<int, int[]> EdgeHistory { get; init; } = new Dictionary<int, int[]>();
}

/// <summary>The profile of a sweep that a loaded profile family draws. <c>Records</c> are what the document of that family says
/// of the one sketch it holds, <c>SketchId</c> that sketch and <c>Loops</c> its closed loops. The origin of the document goes to
/// the point <c>Origin</c> of the path, and its x and y to <c>PlaneX</c> and <c>PlaneY</c> there: mirrored across y when
/// <c>Flipped</c>, or turned by <c>Angle</c> (radians) from <c>PlaneX</c> towards <c>PlaneY</c>. <c>Parameters</c> names the host
/// parameter of each parameter of the profile the host drives, and <c>Values</c> the value the host holds for each parameter of
/// the profile in the type it was saved at.</summary>
internal sealed record FamilyLoadedProfile(FamilyRecords Records, int SketchId, IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops,
    double[] Origin, double[] PlaneX, double[] PlaneY, bool Flipped, double Angle, IReadOnlyDictionary<long, long> Parameters,
    IReadOnlyDictionary<long, double> Values)
{
    /// <summary>What calculates the parameters of the profile family from the ones it is given; null when its formulas and tables are
    /// not read.</summary>
    public FamilyLoadedFormulas? Formulas { get; init; }

    /// <summary>The side faces of the sweep by their geometry tags: the line of the profile family (by its id there) and the line
    /// of the path of the host that each is swept from.</summary>
    public IReadOnlyDictionary<int, FamilySideFace> Sides { get; init; } = new Dictionary<int, FamilySideFace>();

    /// <summary>The line of the profile family a curve tag of its sketch names.</summary>
    public Func<long, int?>? LineOfTag { get; init; }

    /// <summary>How many corners of the profile no join of the sketch makes, where two lines end together: the profile is closed by
    /// where it stands, which only a profile no parameter gives anything holds in every type.</summary>
    public int UnjoinedCorners { get; init; }

    /// <summary>The offset the sweep keeps the profile at from the point of the path, in feet along x and y of the plane.</summary>
    public (double X, double Y) Shift { get; init; }

    /// <summary>Why the formulas of a profile family that has some are not read; null where they are, or it has none.</summary>
    public string? FormulasNotRead { get; init; }
}

/// <summary>The formulas and size tables of a loaded profile family, calculated: <c>Evaluate</c> gives the number of each numeric
/// parameter of the family for the numbers (and, for a text parameter, the texts) its inputs give, or why it cannot (see
/// <see cref="FamilyFormulas.Evaluate"/>); <c>Reporting</c> are the parameters the geometry of the family measures, which no
/// type gives.</summary>
internal sealed record FamilyLoadedFormulas(
    Func<Func<long, double?>, Func<long, string?>, (IReadOnlyDictionary<long, double>? Values, RvtFamilyRefusal? Refusal)> Evaluate,
    IReadOnlySet<long> Reporting)
{
    /// <summary>Whether a formula of the family takes a parameter into more than sums, differences, products and quotients: a
    /// function or a comparison of it bends or breaks somewhere, whatever it gives at the sizes it is tried at.</summary>
    public bool Bends { get; init; }

    /// <summary>The parameters that hold a whole number (a yes/no, a count), which the symbol of the family keeps apart from the
    /// others (<see cref="FamilySymbolRecord.Wholes"/>).</summary>
    public IReadOnlySet<long> Wholes { get; init; } = new HashSet<long>();

    /// <summary>The parameters the formulas calculate from one, through others; null where that is not known.</summary>
    public Func<long, IReadOnlySet<long>?> CalculatedFrom { get; init; } = _ => null;
}

/// <summary>The face of a member of a combination that a face of the combination is: the member, and the tag its face has in it.</summary>
internal readonly record struct FamilyFaceOrigin(int Member, int Tag);

/// <summary>A combination of forms ("Joined Solid Geometry"): the forms it joins into one shape, <c>Voids</c> naming those of
/// them that are cut out of the others. <c>Faces</c> says which face of which member each face of the combination is, by the tag
/// of the face of the combination; null when the steps that add the members do not read the way the files seen so far
/// do. <c>Spared</c> pairs a solid with a void that does not cut it.</summary>
internal sealed record FamilyCombinationRecord(int Id, IReadOnlyList<int> Members,
    IReadOnlyDictionary<int, FamilyFaceOrigin>? Faces = null, IReadOnlyList<int>? Voids = null,
    IReadOnlyList<(int Solid, int Void)>? Spared = null)
{
    /// <summary>The edge of a member that each edge of the combination is, by the tag of the edge of the combination, as the steps
    /// that add the members list them (<c>[3, the tag the edge has in the member, the place of the step, -1]</c>); an edge a step
    /// lists otherwise is left out, and null when none reads.</summary>
    public IReadOnlyDictionary<int, FamilyFaceOrigin>? Edges { get; init; }

    /// <summary>The paint marks that name a face the combination has, each on a piece that face splitters part off a face of a member;
    /// null when one of them does not read so.</summary>
    public IReadOnlyList<FamilySplitMark>? SplitMarks { get; init; }
}

/// <summary>A paint mark on a piece of a split face: its material, the face of the combination the piece is of
/// (<see cref="FamilyCombinationRecord.Faces"/>), and the face splitters whose steps lead to the piece.</summary>
internal sealed record FamilySplitMark(int Material, int Face, IReadOnlyList<int> Splitters)
{
    /// <summary>The number the history of the combination gives the marked piece.</summary>
    public int? Tag { get; init; }
}

/// <summary>A field of a record of the family that refers to another element.</summary>
internal sealed record FamilyReferrer(int RecordId, string ClassName, string Field, int TargetId);

/// <summary>An element that a relation left out of the records names (<c>Relation</c> is the id of that relation).</summary>
internal sealed record FamilyLeftOut(int Relation, FamilyReference Reference);

/// <summary>A property of an element that a family parameter drives.</summary>
internal sealed record FamilyAssociation(int ElementId, long ElementPropertyId, long FamilyParameterId);

/// <summary>A planar face of the stored geometry of a host: its tag, a point on it and its normal.</summary>
internal sealed record FamilyHostFace(int Tag, double[] Origin, double[] Normal);

/// <summary>A plane of a symbol in the frame of the symbol: a point on it and its unit normal.</summary>
internal sealed record FamilyLocalPlane(double[] Origin, double[] Normal);

/// <summary>A reference line of a symbol in the frame of the symbol: a point on it and its direction, and the distances from that
/// point (along the direction) at which it starts and ends.</summary>
internal sealed record FamilyLocalLine(double[] Origin, double[] Direction, double Start = double.NaN, double End = double.NaN);

/// <summary>The plane of a sketch: its normal, and what it follows (null when it follows nothing).</summary>
internal sealed record FamilySketchPlane(double[] Normal, FamilyReference? Host);

/// <summary>A family loaded into the family and placed in it: its element and symbol (keys), and where it stands in the frame of
/// the family: the image of the origin, and of each of the three axes of the symbol. <c>HostId</c> is the element the instance
/// stands on (-1 for none); when it is a work plane, <c>Host</c> is what that plane follows (null when nothing) and
/// <c>HostNormal</c> its normal. <c>Shown</c>: the family shows it in some type.</summary>
internal sealed record FamilyInstanceRecord(int Id, int SymbolId, int MasterSymbolId, double[] Origin, double[][] Basis, int HostId,
    FamilyReference? Host = null, double[]? HostNormal = null, bool Shown = false)
{
    /// <summary>Whether the instance is pinned (<c>Element.m_locked</c>).</summary>
    public bool Pinned { get; init; }

    /// <summary>Whether the family of the instance has no geometry in any type, so that the instance draws nothing and cuts nothing.</summary>
    public bool DrawsNothing { get; init; }
}

/// <summary>A face, or an edge, of a form of a loaded family: the number of the form in its family table and the tag of the face or
/// edge in the form.</summary>
internal readonly record struct FamilyFormPart(long Number, int Tag, bool Edge);

/// <summary>A symbol of a loaded family: the id of its family in the file, the host parameters its parameters are associated
/// with (<c>ElementPropertyId</c> is the id of the parameter in the file, <c>FamilyParameterId</c> the key of the host
/// parameter), and its reference planes by geometry tag.</summary>
internal sealed record FamilySymbolRecord(int Id, long FamilyId, IReadOnlyList<FamilyAssociation> Associations,
    IReadOnlyDictionary<int, FamilyLocalPlane> Planes)
{
    /// <summary>The bindings before idle texts were removed, when pruning removed any.</summary>
    internal IReadOnlyList<FamilyAssociation>? OriginalAssociations { get; init; }

    /// <summary>The name of the symbol, which is the name of the type of its loaded family it stands for; null when the file gives none.</summary>
    public string? Name { get; init; }

    /// <summary>The numbers the symbol holds for its parameters, by the id of each parameter in the file.</summary>
    public IReadOnlyDictionary<long, double> Values { get; init; } = new Dictionary<long, double>();

    /// <summary>The whole numbers the symbol holds for its parameters (a yes/no, a count), by the id of each parameter in the file.</summary>
    public IReadOnlyDictionary<long, long> Wholes { get; init; } = new Dictionary<long, long>();

    /// <summary>What the symbol holds for the parameter <paramref name="id"/>, a <paramref name="whole"/> number or another one.</summary>
    public double NumberOf(long id, bool whole) => whole && Wholes.TryGetValue(id, out long count) ? count : Values[id];

    /// <summary>The texts the symbol holds for its parameters, by the id of each parameter in the file: a parameter that holds no
    /// text holds the empty one.</summary>
    public IReadOnlyDictionary<long, string> Texts { get; init; } = new Dictionary<long, string>();

    /// <summary>The planar faces of the shape the file stores for the symbol, by geometry tag, each tag on one plane: where the
    /// saved type of the loaded family has them.</summary>
    public IReadOnlyDictionary<int, FamilyLocalPlane> Faces { get; init; } = new Dictionary<int, FamilyLocalPlane>();

    /// <summary>The straight reference lines of the symbol by geometry tag, where the saved type of the loaded family has
    /// them.</summary>
    public IReadOnlyDictionary<int, FamilyLocalLine> Lines { get; init; } = new Dictionary<int, FamilyLocalLine>();

    /// <summary>By geometry tag, the number that the family table of the loaded family gives the reference plane the symbol has
    /// there, as the history of the symbol says it (<see cref="FamilyRecords.Numbered"/>).</summary>
    public IReadOnlyDictionary<int, long> PlaneNumbers { get; init; } = new Dictionary<int, long>();

    /// <summary>By geometry tag, a face or an edge of a form of the loaded family, as the history of the symbol says it. The symbol
    /// stores none where its type hides the form.</summary>
    public IReadOnlyDictionary<int, FamilyFormPart> FormParts { get; init; } = new Dictionary<int, FamilyFormPart>();

    /// <summary>As <see cref="PlaneNumbers"/>, for the elements whose curves the symbol has as reference lines.</summary>
    public IReadOnlyDictionary<int, long> LineNumbers { get; init; } = new Dictionary<int, long>();
}

/// <summary>A model text: the normal of the work plane it stands on, and whether it is pinned (Element.m_locked).</summary>
internal sealed record FamilyTextRecord(double[] Normal, bool Pinned);

/// <summary>A connector on a reference plane or a line, or on a face whose loop of edges it is bound to (<c>OnLoop</c>): what
/// it stands on, the normals of its own planes through its centre by geometry tag (ConnectorElem faces), and whether it is
/// pinned (Element.m_locked). One on a loop is placed by that face, not by what it is dimensioned to.</summary>
internal sealed record FamilyConnectorRecord(int Host, IReadOnlyDictionary<int, double[]> CentrePlanes, bool Pinned, bool OnLoop = false);

/// <summary>What the records of a family say about the placing of its forms, as plain values.
/// <c>UnsupportedContent</c> names what is shown and cannot be recomputed. <c>FormulaParameterIds</c> are the parameters a
/// formula or a measurement sets: the value a type stores for one is the value it has, so it is used as stored.
/// <c>ControlIconIds</c> are the control icons (the arrows that flip an element) of the family. <c>UndrawnForms</c> are the
/// forms no type draws. <c>Imports</c> are the imported drawings the family shows in some type.</summary>
internal sealed record FamilyRecords(IReadOnlyList<FamilyDimensionRecord> Dimensions,
    IReadOnlyList<FamilySketchLine> Lines, IReadOnlyList<FamilySketchJoint> Joints,
    IReadOnlyList<FamilySketchConstraint> Constraints, IReadOnlyList<FamilyPlaneRecord> Planes,
    IReadOnlyList<FamilyExtrusionRecord> Extrusions, IReadOnlyList<FamilyReferrer> Referrers,
    IReadOnlyList<FamilyAssociation> Associations, IReadOnlySet<long> FormulaParameterIds,
    IReadOnlyList<string> UnsupportedContent, IReadOnlyList<FamilyRadialDimension>? RadialDimensions = null,
    IReadOnlyList<FamilyArcEndAngle>? ArcEndAngles = null, IReadOnlySet<int>? ControlIconIds = null,
    IReadOnlyList<FamilyRevolutionRecord>? Revolutions = null, IReadOnlyList<FamilyCombinationRecord>? Combinations = null,
    IReadOnlyList<FamilyInstanceRecord>? Instances = null, IReadOnlyList<FamilySymbolRecord>? Symbols = null,
    IReadOnlyList<FamilyAngularDimension>? AngularDimensions = null, IReadOnlySet<int>? UndrawnForms = null,
    IReadOnlySet<int>? Imports = null, IReadOnlyList<FamilySweepRecord>? Sweeps = null)
{
    // A record copied with different planes or associations must not reuse the original result.
    private static readonly ConditionalWeakTable<FamilyRecords, LevelOffsets> OffsetCache = new();

    private sealed class LevelOffsets(FamilyRecords records)
    {
        public Dictionary<int, long?> Parameters { get; } = records.Associations
            .Where(association => association.ElementPropertyId == (long)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)
            .GroupBy(association => association.ElementId)
            .ToDictionary(group => group.Key, group => group.Count() == 1 ? (long?)group.First().FamilyParameterId : null);

        public Lazy<double?> Height { get; } = new(() =>
        {
            double? height = null;
            foreach (var plane in records.Planes)
            {
                if (plane.ClassName != "Level" || plane.Origin.Length != 3) continue;
                double elevation = plane.Origin[2];
                if (height is double known && !known.Equals(elevation)) return null;
                height = elevation;
            }
            return height;
        });
    }

    /// <summary>Whether a parameter gives how far above its level an instance that stands on no element is. The level is known
    /// only where every level of the document is at one height.</summary>
    public bool OffsetFromLevel(FamilyInstanceRecord instance, out long parameter, out double level)
    {
        (parameter, level) = (0, 0);
        if (instance.HostId > 0 || instance.Pinned) return false;
        var offsets = OffsetCache.GetValue(this, static records => new(records));
        if (!offsets.Parameters.TryGetValue(instance.Id, out long? given) || given is not long id || offsets.Height.Value is not double height)
            return false;
        (parameter, level) = (id, height);
        return true;
    }

    /// <summary>The <see cref="Imports"/> that are free forms.</summary>
    public IReadOnlySet<int> FreeForms { get; init; } = new HashSet<int>();

    /// <summary>Source IDs of elements whose local keys do not preserve their identity.</summary>
    public IReadOnlyDictionary<int, long> SourceIds { get; init; } = new Dictionary<int, long>();

    /// <summary>The forms that are cut by instances of loaded families, with the elements of those instances: the file stores each
    /// of them cut, and the model builds it whole and cuts it by the voids of those instances.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<int>> CutForms { get; init; } = new Dictionary<int, IReadOnlyList<int>>();

    /// <summary>The forms that stand for the face a loaded family is placed on, cut by voids of its own: never drawn, and stored cut.</summary>
    public IReadOnlySet<int> StandIns { get; init; } = new HashSet<int>();

    /// <summary>The voids that cut the stand-in forms: the shape of such a family is made of them, so none is left out for want of
    /// a dimension that names it.</summary>
    public IReadOnlySet<int> StandInVoids { get; init; } = new HashSet<int>();

    /// <summary>The elements of the family by the numbers its table gives them, which the symbols of a family it is loaded into
    /// name them by (<see cref="FamilySymbolRecord.PlaneNumbers"/>).</summary>
    public IReadOnlyDictionary<long, int> Numbered { get; init; } = new Dictionary<long, int>();

    /// <summary>The planes of the sketches that hold curve elements, by sketch, where they are read.</summary>
    public IReadOnlyDictionary<int, FamilySketchPlane> SketchPlanes { get; init; } = new Dictionary<int, FamilySketchPlane>();

    /// <summary>The lines of the sketch are the shape itself: those of a profile family that a sweep carries.</summary>
    public bool LinesAreShape { get; init; }

    /// <summary>The joins of the lines of a profile family that no join of its sketch makes, where two lines end together and each
    /// end meets one other and nothing else: they are in <c>Joints</c> too, which close the loops.</summary>
    public IReadOnlyList<FamilySketchJoint> MadeJoints { get; init; } = [];

    /// <summary>The parameters the records of the family read: every one a record of it names, but for what a record keeps of
    /// its own, for the list of its own parameters and of those that families loaded into it count as trivial, for what is
    /// given to an element that has no shape, for what gives an element only materials and for what gives a form only materials
    /// and its visibility. What a loaded family follows is in <c>Symbols</c>.
    /// Null when that is not known, for a record or a symbol that is not read.</summary>
    public IReadOnlySet<long>? UsedParameters { get; init; }

    /// <summary>The bindings of hidden instances that move nothing of their loaded family (see
    /// <see cref="FamilyNested.ShapelessBindings"/>), by element and property.</summary>
    public IReadOnlySet<(int ElementId, long ElementPropertyId)> ShapelessBindings { get; init; } = new HashSet<(int, long)>();

    /// <summary>The model texts a type shows, each as the faces the file stores for it, standing on its work plane: the instance
    /// record holds the plane it stands on and what that follows (no symbol: both symbol ids are -1).</summary>
    public IReadOnlyList<FamilyInstanceRecord> Texts { get; init; } = [];

    /// <summary>The model texts no type shows that a dimension names. Null when that is not read.</summary>
    public IReadOnlyDictionary<int, FamilyTextRecord>? HiddenTexts { get; init; }

    /// <summary>The connectors on reference planes, on sketch lines or on the loop of edges of a face that a dimension names. Null
    /// when that is not read.</summary>
    public IReadOnlyDictionary<int, FamilyConnectorRecord>? Connectors { get; init; }

    /// <summary>The local keys of the decoded group types of this family.</summary>
    public IReadOnlySet<int> GroupTypeIds { get; init; } = new HashSet<int>();

    /// <summary>What the relations that <see cref="FamilyEmptyContent.HideInstances"/> left out, because they only placed an instance no type
    /// shows, name besides that instance. Each of those has to stand where it does without them (the model builder checks it): a
    /// relation that moved one of them would be a place the shape depends on.</summary>
    public IReadOnlyList<FamilyLeftOut> LeftOut { get; init; } = [];

    /// <summary>The linear arrays of the family.</summary>
    public IReadOnlyList<FamilyArrayRecord> Arrays { get; init; } = [];

    /// <summary>The radial arrays of the family that are read whole.</summary>
    public IReadOnlyList<FamilyRadialArrayRecord> RadialArrays { get; init; } = [];

    /// <summary>The parameters of ellipses that their sketches hold at an angle, in sketches without points.</summary>
    public IReadOnlyList<FamilyEllipseAngle> EllipseAngles { get; init; } = [];

    /// <summary>The locked alignments of two arcs.</summary>
    public IReadOnlyList<FamilyArcAlignment> ArcAlignments { get; init; } = [];

    /// <summary>The unlocked alignments of two arcs. One is read only where it makes a filled region follow a form; any other is
    /// refused where it takes part.</summary>
    public IReadOnlyList<FamilyArcAlignment> UnlockedArcAlignments { get; init; } = [];

    /// <summary>Whether an element of the family has paint on a face: it stays whatever material a parameter gives.</summary>
    public bool HasPaint { get; init; }

    /// <summary>Whether no paint mark of the family names a face its element has, so the paint is not drawn anywhere.</summary>
    public bool PaintIsDead { get; init; }

    /// <summary>Whether every paint mark that names a face of its element is one of <see cref="FamilyCombinationRecord.SplitMarks"/>.</summary>
    public bool PaintIsSplit { get; init; }

    /// <summary>The distinct texts the types of the family give each text parameter that a loaded family uses through an
    /// association, by the id of the parameter, in the order of the types. A type gives the instance the text it has by its place in
    /// the list, which the numbers of the type hold for the parameter (<c>ElementMeshes.ValuesIn</c>).</summary>
    public IReadOnlyDictionary<long, IReadOnlyList<string>> HostTexts { get; init; } = new Dictionary<long, IReadOnlyList<string>>();

    /// <summary>The lines of the path of a sweep that are copies of the edges of a cap of an extrusion, by the id of the line.</summary>
    public IReadOnlyDictionary<int, FamilyEdgeCopy> EdgeCopies { get; init; } = new Dictionary<int, FamilyEdgeCopy>();

    /// <summary>The lines of the path of a sweep that are copies of an edge of a sweep of a loaded profile, by the id of the line.</summary>
    public IReadOnlyDictionary<int, FamilySweepEdge> SweepEdges { get; init; } = new Dictionary<int, FamilySweepEdge>();

    /// <summary>The lines of paths that are edges between two sides of an extrusion (<see cref="FamilySideEdge"/>).</summary>
    public IReadOnlyDictionary<int, FamilySideEdge> SideEdges { get; init; } = new Dictionary<int, FamilySideEdge>();

    /// <summary>The measured parameters that the types are given as the saved type has them: their dimensions hold nothing, and
    /// the places they measure become <see cref="FamilyModel.Measured"/>.</summary>
    public IReadOnlySet<int> AssumedMeasured { get; init; } = new HashSet<int>();

    /// <summary>Whether these are the records of a family loaded into the one that is read.</summary>
    public bool IsLoadedFamily { get; init; }

    /// <summary>The branch whose records are turned into a frame of its own, null for a family without one.</summary>
    public FamilyTurnedSet? Turned { get; init; }

    /// <summary>The swept blends between two profiles that loaded families draw. Each profile is one of the sweeps of the family
    /// (<see cref="FamilyLoadedBlend"/>), which no type draws as such.</summary>
    public IReadOnlyList<FamilyLoadedBlend> LoadedBlends { get; init; } = [];

    /// <summary>The members of the combinations that are read, which the reader could not read, by element, with what it said of each
    /// (it is in <see cref="UnsupportedContent"/> too). The model takes one as the file stores it where nothing a type gives reaches
    /// it (<c>FamilyModelBuilder.FindFrozen</c>); it is refused otherwise.</summary>
    public IReadOnlyDictionary<int, string> UnreadMembers { get; init; } = new Dictionary<int, string>();

    /// <summary>The forms the model takes as the file stores them although they are read: a form whose shape it cannot rebuild, which
    /// it keeps the places of as variables (see <see cref="FamilyStoredForm"/>), and draws as its stored faces in a type that moves
    /// none of them (<c>FamilyModelBuilder.BuildStored</c>). Their records are no longer among the extrusions and revolutions.</summary>
    public IReadOnlyDictionary<int, FamilyStoredForm> StoredForms { get; init; } = new Dictionary<int, FamilyStoredForm>();

    /// <summary>The source lines picked by the curve tags of each 3D path, including paths of forms not read.</summary>
    public IReadOnlyDictionary<int, IReadOnlySet<int>> PathPicks { get; init; } = new Dictionary<int, IReadOnlySet<int>>();
}

/// <summary>A swept blend along one straight line between two profiles that loaded families draw. Each profile is the profile of
/// a sweep of its own along that line, <c>Bottom</c> and <c>Top</c> (the ids of those sweeps), which places it; the blend is the
/// shape between the two. <c>Form</c> carries what the file stores of it: its face history, its materials and which way its end
/// faces look (<see cref="FamilyBlendRecord"/>), with the corners of the profiles as keys. <c>TopCorners[k]</c> is the corner of the
/// top profile (as its family draws the loop) that corner k of the bottom is joined to. <c>BottomEnd</c> is the end (0 or 1) of the
/// line <c>LineId</c> the bottom profile stands at.</summary>
internal sealed record FamilyLoadedBlend(FamilyExtrusionRecord Form, int Bottom, int Top, IReadOnlyList<int> TopCorners, int LineId, int BottomEnd)
{
    /// <summary>The id of the sweep that stands for the second profile of the blend <paramref name="blend"/>: the id of no element.</summary>
    internal static int TopSweepId(int blend) => int.MaxValue - blend;
}

/// <summary>The records of a branch that <see cref="FamilyTurnedFrame"/> turned about Y by <c>Angle</c> (radians, the way that takes
/// the X axis to the lines it leans on): every element of it by its id, the forms, and the dimensions that stand between the branch
/// and the rest and are not across Y: <c>Cross</c> are kept as the file has them, and <c>Rotated</c> are turned with the branch,
/// but for the points they keep, which are where the planes of the rest are. <c>Holding</c> are the angles that held the
/// lines of the branch at their slant: with it turned, nothing is left for them to hold.</summary>
internal sealed record FamilyTurnedSet(double Angle, IReadOnlySet<int> Ids, IReadOnlySet<int> Forms, IReadOnlySet<int> Cross,
    IReadOnlySet<int> Rotated, IReadOnlySet<int> Holding);

/// <summary>A line of a path that stands for an edge of a profile curve of an extrusion on one of its caps: the line of the sketch
/// of that curve, <c>SourceLine</c>, moved along the normal of the extrusion to its end cap (<c>EndCap</c>) or to its start cap.
/// It has the id of no element, and moves with the line and with the cap.</summary>
internal readonly record struct FamilyEdgeCopy(int ExtrusionId, bool EndCap, int SourceLine);

/// <summary>A line of a path that stands for an edge of a sweep whose profile a loaded family draws, and the sweep is straight along
/// an axis. A <c>Cap</c> edge is the line of a profile curve on the cap at the start or at the end of the path (<c>AtEnd</c>): it
/// runs between the corners <c>First</c> and <c>Second</c> of the loop <c>Loop</c> of the profile, in one order or the other. An
/// edge along the path is where the corner <c>First</c> is swept along it, a <c>Backward</c> one running from the end of the path to its start. The line has the id of no element.</summary>
internal readonly record struct FamilySweepEdge(int Sweep, int Loop, int First, int Second, bool Cap, bool AtEnd, bool Backward = false);

/// <summary>A line of a path that stands for an edge between two sides of an extrusion: it runs from cap to cap through the corner
/// where the end <c>End</c> of the profile line <c>Line</c> is joined to another, a <c>Backward</c> one from the end cap to the start
/// cap. It has the id of no element.</summary>
internal readonly record struct FamilySideEdge(int ExtrusionId, int Line, int End, bool Backward);

/// <summary>A form of a family that the model keeps as the file stores it: its extrusion, revolution or sweep record, and why its
/// shape is not rebuilt (the reason a type that moves it is refused with).</summary>
internal sealed record FamilyStoredForm(int Id, RvtFamilyRefusal Why, FamilyExtrusionRecord? Extrusion, FamilyRevolutionRecord? Revolution,
    FamilySweepRecord? Sweep = null)
{
    /// <summary>The sketches the form is drawn in: its profile, or its path and its profile.</summary>
    public IReadOnlyList<int> Sketches => Sweep is { } sweep ? [sweep.PathSketchId, sweep.ProfileSketchId]
        : [Extrusion?.SketchId ?? Revolution!.SketchId];
}
