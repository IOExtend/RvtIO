using RvtIO.Internal;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>Reads the graphics of the records that legend components place. Their class is known once the walk
    /// has read the classes of all elements, so this runs after it, over the geometry records the walk met.</summary>
    private static void ReadLegendHolders(ParsingState state,
        List<(byte[] Data, int Start, uint Size, ushort Cls, uint Owner)> candidates)
    {
        foreach (var (data, start, size, _, owner) in candidates)
            if (!state.LegendHolderGraphics.ContainsKey(owner)
                && (state.NativeRootClassNames.GetValueOrDefault(owner)
                    ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(owner))) == "LegendComponentGRepHolder"
                && GRepParserV2.ReadLegendHolderGraphics(data, start, size) is { } graphics)
                state.LegendHolderGraphics.Add(owner, graphics);
    }
}
