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

/// <summary>A curve element: a line of a sketch, or one in no sketch (<c>SketchId</c> 0).</summary>
internal sealed record FamilySketchLine(int Id, int SketchId, bool IsStraight, double[] Start, double[] End);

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
/// edges by their geometry tags. <c>FaceMaterials</c> gives the stored material of each face tag.</summary>
internal sealed record FamilyExtrusionRecord(int Id, int SketchId, double Start, double End, double[] PlaneOrigin,
    double[] PlaneNormal, FamilyReference? PlaneHost, IReadOnlyList<IReadOnlyList<int>> Loops,
    IReadOnlyDictionary<int, FamilyProfileCurve> ProfileCurves, IReadOnlyDictionary<int, int[]> FaceHistory,
    IReadOnlyDictionary<int, int[]> EdgeHistory, IReadOnlyDictionary<int, int> FaceMaterials);

/// <summary>A field of a record of the family that refers to another element.</summary>
internal sealed record FamilyReferrer(int RecordId, string ClassName, string Field, int TargetId);

/// <summary>A property of an element that a family parameter drives.</summary>
internal sealed record FamilyAssociation(int ElementId, long ElementPropertyId, long FamilyParameterId);

/// <summary>What the records of a family say about the placing of its forms, as plain values.
/// <c>UnsupportedContent</c> names what is shown and cannot be recomputed.</summary>
internal sealed record FamilyRecords(IReadOnlyList<FamilyDimensionRecord> Dimensions,
    IReadOnlyList<FamilySketchLine> Lines, IReadOnlyList<FamilySketchJoint> Joints,
    IReadOnlyList<FamilySketchConstraint> Constraints, IReadOnlyList<FamilyPlaneRecord> Planes,
    IReadOnlyList<FamilyExtrusionRecord> Extrusions, IReadOnlyList<FamilyReferrer> Referrers,
    IReadOnlyList<FamilyAssociation> Associations, IReadOnlySet<long> FormulaParameterIds,
    IReadOnlyList<string> UnsupportedContent);
