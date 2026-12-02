namespace RvtIO.Families;

/// <summary>What a dimension or an alignment measures: an element, a tag of its geometry and a sub tag. The sub tag is -1
/// for a whole face, edge or line, and 0 or 1 for an end of a line or an edge.</summary>
internal readonly record struct FamilyReference(int ElementId, int GeometryTag, int SubTag);

/// <summary>A linear dimension or an alignment. Segment i lies between references i and i + 1 along <c>Axis</c>.
/// <c>ParameterIds</c> holds -1 for a segment without a label; <c>DrivenSegments</c> are those the family's dimension
/// manager computes from others.</summary>
internal sealed record FamilyDimensionRecord(int Id, bool IsAlignment, double[] Axis, long Flags,
    IReadOnlyList<long> SegmentFlags, IReadOnlyList<FamilyReference> References, IReadOnlyList<long> ParameterIds,
    IReadOnlyList<double> SegmentValues, IReadOnlySet<int> DrivenSegments);

/// <summary>The circle or arc a curve is: its centre, the unit axes of its plane, its radius, and the angles of its ends
/// (a point of it is the centre plus the radius times the cosine of the angle along <c>XAxis</c> and the sine along
/// <c>YAxis</c>).</summary>
internal sealed record FamilyArc(double[] Center, double[] XAxis, double[] YAxis, double Radius, double StartAngle,
    double EndAngle);

/// <summary>A radius or diameter dimension of an arc: the arc it measures, its label (-1 for none), the value it holds,
/// its flags and the kind of its dimension style (<c>DimensionStyle.m_dimensionStyleType</c>; -1 when not read).</summary>
internal sealed record FamilyRadialDimension(int Id, FamilyReference Arc, long ParameterId, double Value, long Flags,
    long SegmentFlags, bool Driven, long StyleType);

/// <summary>A constraint of a sketch that holds the end <c>End</c> (0 or 1) of the arc curve <c>ArcLineId</c> at an
/// angle of its own.</summary>
internal sealed record FamilyArcEndAngle(int SketchId, int ArcLineId, int End);

/// <summary>A curve element: a line of a sketch, or one in no sketch (<c>SketchId</c> 0). <c>Arc</c> is set for an arc; its
/// ends are in <c>Start</c> and <c>End</c> as for a line. A circle that is one closed arc of the sketch is two half arcs in
/// the profile of an extrusion; each half is a line of its own, with an id no element has, and <c>CircleId</c> names the
/// closed arc whose centre and radius it shares. <c>IsRevolutionAxis</c> marks the line a revolution turns about
/// (<c>RevolutionCurveData.m_axis</c>), which is no part of its profile.</summary>
internal sealed record FamilySketchLine(int Id, int SketchId, bool IsStraight, double[] Start, double[] End,
    FamilyArc? Arc = null, int? CircleId = null, bool IsRevolutionAxis = false);

/// <summary>End <c>End</c> of a curve joins end <c>OtherEnd</c> of another; <c>OtherEnd</c> -1: it lies on that curve.</summary>
internal sealed record FamilySketchJoint(int LineId, int End, int OtherLineId, int OtherEnd);

/// <summary>The class of a constraint object of the solver of a sketch.</summary>
internal sealed record FamilySketchConstraint(int SketchId, string ClassName);

/// <summary>A reference plane, a level or a host element. A host has no plane of its own: <c>Origin</c> and <c>Normal</c>
/// are empty.</summary>
internal sealed record FamilyPlaneRecord(int ElementId, string ClassName, long ReferenceName, double[] Origin,
    double[] Normal, bool Pinned = false, bool DefinesOrigin = false);

/// <summary>The sketch line a profile curve copies; <c>Reversed</c> when the curve runs from the line's end to its
/// start.</summary>
internal readonly record struct FamilyProfileCurve(int LineId, bool Reversed);

/// <summary>An extrusion: its start and end offsets from the sketch plane along its normal, what the sketch plane follows
/// (null when nothing), its profile loops as keys of <c>ProfileCurves</c> in order, and the history of its faces and
/// edges by their geometry tags. <c>FaceMaterials</c> gives the stored material of each face tag, and <c>FaceFacets</c> how
/// many faces the file stores for it (a curved side is stored as a row of flat ones).</summary>
internal sealed record FamilyExtrusionRecord(int Id, int SketchId, double Start, double End, double[] PlaneOrigin,
    double[] PlaneNormal, FamilyReference? PlaneHost, IReadOnlyList<IReadOnlyList<int>> Loops,
    IReadOnlyDictionary<int, FamilyProfileCurve> ProfileCurves, IReadOnlyDictionary<int, int[]> FaceHistory,
    IReadOnlyDictionary<int, int[]> EdgeHistory, IReadOnlyDictionary<int, int> FaceMaterials,
    IReadOnlyDictionary<int, int>? FaceFacets = null);

/// <summary>A revolution: its start and end angles (from the sketch plane, about the axis), what the sketch plane follows
/// (null when nothing), the closed loops of straight lines that are its profile (each curve a sketch line, with the way it is
/// run) and the sketch line it turns about.</summary>
internal sealed record FamilyRevolutionRecord(int Id, int SketchId, double StartAngle, double EndAngle, double[] PlaneOrigin,
    double[] PlaneNormal, FamilyReference? PlaneHost, IReadOnlyList<IReadOnlyList<FamilyProfileCurve>> Loops, int AxisLineId);

/// <summary>A combination of forms ("Joined Solid Geometry"): the solid forms it joins into one shape.</summary>
internal sealed record FamilyCombinationRecord(int Id, IReadOnlyList<int> Members);

/// <summary>A field of a record of the family that refers to another element.</summary>
internal sealed record FamilyReferrer(int RecordId, string ClassName, string Field, int TargetId);

/// <summary>A property of an element that a family parameter drives.</summary>
internal sealed record FamilyAssociation(int ElementId, long ElementPropertyId, long FamilyParameterId);

/// <summary>What the records of a family say about the placing of its forms, as plain values.
/// <c>UnsupportedContent</c> names what is shown and cannot be recomputed. <c>FormulaParameterIds</c> are the parameters a
/// formula or a measurement sets: the value a type stores for one is the value it has, so it is used as stored.
/// <c>ControlIconIds</c> are the control icons (the arrows that flip an element) of the family.</summary>
internal sealed record FamilyRecords(IReadOnlyList<FamilyDimensionRecord> Dimensions,
    IReadOnlyList<FamilySketchLine> Lines, IReadOnlyList<FamilySketchJoint> Joints,
    IReadOnlyList<FamilySketchConstraint> Constraints, IReadOnlyList<FamilyPlaneRecord> Planes,
    IReadOnlyList<FamilyExtrusionRecord> Extrusions, IReadOnlyList<FamilyReferrer> Referrers,
    IReadOnlyList<FamilyAssociation> Associations, IReadOnlySet<long> FormulaParameterIds,
    IReadOnlyList<string> UnsupportedContent, IReadOnlyList<FamilyRadialDimension>? RadialDimensions = null,
    IReadOnlyList<FamilyArcEndAngle>? ArcEndAngles = null, IReadOnlySet<int>? ControlIconIds = null,
    IReadOnlyList<FamilyRevolutionRecord>? Revolutions = null, IReadOnlyList<FamilyCombinationRecord>? Combinations = null);
