using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>The wall stores one type, and the own record of that type is a curtain wall type.</summary>
    internal static bool IsCurtainWall(uint id, ParsingState state) =>
        state.SystemOccurrenceTypeIds.TryGetValue(id, out var wall) && wall is { BlockCount: 1, TypeId: > 0 }
        && state.SystemTypeRoots.TryGetValue((uint)wall.TypeId.Value, out var type) && type is { BlockCount: 1, ClassId: 2559 };

    /// <summary>The grids of a curtain wall type: the horizontal one from the U line spec, the vertical one from the V line spec.
    /// A null line spec is the layout None and stores no spacing. The rules that exist are numbered in that order. A value that was
    /// not read is null, and a grid whose rule cannot be told is left out; no grid when more rules were read than the line specs
    /// name.</summary>
    internal static List<(bool Horizontal, int? Layout, double? Spacing, int? Adjust)> CurtainTypeGrids(TfBlockDeserializer.NativeParams np)
    {
        var grids = new List<(bool, int?, double?, int?)>();
        // The number of the next rule; not known behind a line spec that was not read.
        int? rule = 0;
        foreach (var (horizontal, spec) in new[] { (true, "513:m_oULineSpec"), (false, "513:m_oVLineSpec") })
        {
            if (!np.Fields.TryGetValue(spec, out int pointer)) rule = null;
            else if (pointer == 0) grids.Add((horizontal, 0, null, null));
            else if (rule is int number)
            {
                string prefix = Prefix(number);
                grids.Add((horizontal, Stored(prefix + "m_layoutType"), Real(prefix + "m_spacing"), Stored(prefix + "m_adjustBorder")));
                rule = number + 1;
            }
        }
        if (rule is int count)
        {
            string extra = Prefix(count);
            if (Stored(extra + "m_layoutType") != null || Real(extra + "m_spacing") != null || Stored(extra + "m_adjustBorder") != null)
                return [];
        }
        return grids;

        static string Prefix(int number) => "1169#" + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
        int? Stored(string key) => np.Fields.TryGetValue(key, out int value) ? value : null;
        double? Real(string key) => np.CapturedDoubleFields?.TryGetValue(key, out double value) == true ? value : null;
    }
}
