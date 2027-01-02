namespace RvtIO.Parsing;

/// <summary>What the record of a bar instance (RebarInstBase) holds about its set, as Revit's properties show it. A null field is
/// one the record does not have or does not hold. <see cref="Dimensions"/> are the shape parameters of the instance (feet or
/// radians, by parameter id). <see cref="Whole"/> is false where the record does not stand for all bars of the element (an area
/// reinforcement of several bar elements, or one its host cut): then the counts, lengths and dimensions are not the element's.
/// The names and the shape's style are those of the referenced elements, attached once every element was read.</summary>
internal sealed record RebarSetValues(int? Quantity, int? LayoutRule, double? MaxSpacing, double? BarLength, bool Uniform,
    int ShapeId, int? HookId0, int? HookId1, bool Unrotated0, bool Unrotated1, bool NoTreatment0, bool NoTreatment1,
    IReadOnlyList<(int Id, double Value)> Dimensions, bool Whole = true)
{
    /// <summary>The bars are of varying length and all store the shape parameters of the instance.</summary>
    internal bool BarsAlike { get; init; }
    /// <summary>The stored length of each included bar of a set of varying lengths, feet; null where a bar stores none.</summary>
    internal IReadOnlyList<double>? IncludedLengths { get; init; }
    internal string? ShapeName { get; init; }
    internal int? ShapeStyle { get; init; }
    internal int? StirrupAttachment { get; init; }
    internal string? HookName0 { get; init; }
    internal string? HookName1 { get; init; }
    /// <summary>The element or its bar type holds rounding of its own, which is not read.</summary>
    internal bool OwnRounding { get; init; }
}

internal static partial class RebarReader
{
    /// <summary>The storage type of a shape parameter whose value is one of the doubles (ParamVectorIterator.m_ste).</summary>
    private const long DoubleStorage = 2;

    internal static RebarSetValues ReadSetValues(List<WideBlockWalker.Capture> caps)
    {
        var ids = new List<long>();
        var storage = new List<long>();
        var indexes = new List<long>();
        var doubles = new List<double>();
        foreach (var c in caps)
        {
            if (c.Key == "std::pair< ElementId, ParamVectorIterator >.first") ids.Add(c.Integer);
            else if (c.Key == "ParamVectorIterator.m_ste") storage.Add(c.Integer);
            else if (c.Key == "ParamVectorIterator.m_index") indexes.Add(c.Integer);
            else if (c.Key.StartsWith(WideBlockWalker.AllItemsKeyPrefix + "ParamVectorValues.m_doubles@", StringComparison.Ordinal)
                && c.Kind == WideBlockWalker.CaptureKind.Real) doubles.Add(c.Real);
        }
        var dimensions = new List<(int, double)>();
        if (ids.Count == indexes.Count && ids.Count == storage.Count)
            for (int i = 0; i < ids.Count; i++)
                if (storage[i] == DoubleStorage && ids[i] is > 0 and <= int.MaxValue && indexes[i] >= 0 && indexes[i] < doubles.Count)
                    dimensions.Add(((int)ids[i], doubles[(int)indexes[i]]));
        var included = IncludedFlags(caps);
        // without a flag for every position the excluded bars are not known
        int? quantity = IntegerOf(caps, "RebarInstBase.m_numberOfBarPositions") is long count && count > 0 && included.Count == count
            ? included.Count(flag => flag != 0) : null;
        int? Id(string key) => IntegerOf(caps, key) is long id and >= -1 and <= int.MaxValue ? (int)id : null;
        return new RebarSetValues(quantity, Id("RebarInstBase.m_layoutRule"), RealOf(caps, "RebarInstBase.m_maxSpacing"),
            RealOf(caps, "RebarInstBase.m_barLength"), IntegerOf(caps, "RebarInstBase.m_distributionType") == 0,
            Id("RebarInstBase.m_shapeId") ?? -1, Id("RebarInstBase.m_hookTypeId0"), Id("RebarInstBase.m_hookTypeId1"),
            RealOf(caps, "RebarInstBase.m_orientationAngleAtStart") == 0, RealOf(caps, "RebarInstBase.m_orientationAngleAtEnd") == 0,
            IntegerOf(caps, "RebarInstBase.m_endTreatmentTypeId0") == -1, IntegerOf(caps, "RebarInstBase.m_endTreatmentTypeId1") == -1,
            dimensions);
    }

    /// <summary>True when the walk queued rounding settings (ReinforcementRoundingData items).</summary>
    internal static bool HoldsRounding(WideBlockWalker walker, WideBlockWalker.Walk walk) =>
        walk.Queue.Any(cls => walker.Class(cls)?.Name == "RebarRoundingDataItem");
}
