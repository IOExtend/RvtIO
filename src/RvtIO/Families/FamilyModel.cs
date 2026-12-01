namespace RvtIO.Families;

/// <summary>A coordinate of the family along one axis, in feet; an anchored one keeps its stored value.</summary>
internal readonly record struct FamilyVariable(double Stored, bool Anchored);

internal readonly record struct FamilyTerm(int Variable, int Coefficient);

/// <summary>
/// Σ Coefficient·variable = <c>Sign</c>·the value of <c>ParameterId</c> when it is set, otherwise <c>Constant</c>.
/// <c>SourceElementId</c> is the record of the family the relation comes from. A weak relation, from an unlocked dimension,
/// holds only what the others leave free. An offset relation places an end of an extrusion from its sketch plane: its
/// parameter may be zero or below, where a labelled dimension has to be above zero.
/// </summary>
internal sealed record FamilyEquation(IReadOnlyList<FamilyTerm> Terms, long? ParameterId, int Sign, double Constant,
    int SourceElementId, bool IsWeak = false, bool IsOffset = false);

/// <summary>The variables of a profile vertex; the component along the axis of its extrusion is not used.</summary>
internal readonly record struct FamilyVertex(int X, int Y, int Z);

internal enum FamilyFaceKind { StartCap, EndCap, Side }

internal readonly record struct FamilyFaceKey(FamilyFaceKind Kind, int Loop = -1, int Segment = -1);

/// <summary>
/// An extrusion of closed loops along <c>Axis</c> (0, 1 or 2 for X, Y or Z), from the variable <c>Start</c> to the
/// variable <c>End</c>.
/// </summary>
internal sealed record FamilyExtrusion(int ElementId, IReadOnlyList<IReadOnlyList<FamilyVertex>> Loops, int Axis, int Start,
    int End, IReadOnlyDictionary<FamilyFaceKey, int> Materials, long? MaterialParameterId, long? VisibilityParameterId);

/// <summary>The forms of a family and the relations that place them.</summary>
internal sealed record FamilyModel(IReadOnlyList<FamilyVariable> Variables, IReadOnlyList<FamilyEquation> Equations,
    IReadOnlyList<FamilyExtrusion> Extrusions);

/// <summary>The value of every variable for one type, or why there is none.</summary>
internal sealed record FamilySolution(double[]? Positions, RvtFamilyRefusal? Refusal);
