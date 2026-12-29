using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>The wall stores one type, and the own record of that type is a curtain wall type.</summary>
    internal static bool IsCurtainWall(uint id, ParsingState state) =>
        state.SystemOccurrenceTypeIds.TryGetValue(id, out var wall) && wall is { BlockCount: 1, TypeId: > 0 }
        && state.SystemTypeRoots.TryGetValue((uint)wall.TypeId.Value, out var type) && type is { BlockCount: 1, ClassId: 2559 };

    /// <summary>The grids of a curtain wall type: the horizontal one from the U line spec, the vertical one from the V line spec.
    /// A null line spec is the layout None and stores no spacing. The rules that exist are numbered in that order; null when
    /// they were not all read.</summary>
    internal static List<(bool Horizontal, int Layout, double? Spacing, int Adjust)>? CurtainTypeGrids(TfBlockDeserializer.NativeParams np)
    {
        if (!np.Fields.TryGetValue("513:m_oULineSpec", out int u) || !np.Fields.TryGetValue("513:m_oVLineSpec", out int v))
            return null;
        var grids = new List<(bool, int, double?, int)>();
        int rule = 0;
        foreach (var (horizontal, pointer) in new[] { (true, u), (false, v) })
        {
            if (pointer == 0)
            {
                grids.Add((horizontal, 0, null, 0));
                continue;
            }
            string prefix = "1169#" + (rule++).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
            if (!np.Fields.TryGetValue(prefix + "m_layoutType", out int layout)
                || !np.Fields.TryGetValue(prefix + "m_adjustBorder", out int adjust)
                || np.CapturedDoubleFields?.TryGetValue(prefix + "m_spacing", out double spacing) != true)
                return null;
            grids.Add((horizontal, layout, spacing, adjust));
        }
        return np.Fields.ContainsKey("1169#" + rule.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":m_layoutType")
            ? null : grids;
    }
}
