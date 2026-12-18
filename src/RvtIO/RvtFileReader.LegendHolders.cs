using RvtIO.Internal;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>The graphics of the legend components' geometry holders, from the geometry blocks the walk met (the ones the
    /// recovery keeps as locations); the class of an element is known once the walk has read them all.</summary>
    private static void ReadLegendHolders(ParsingState state, List<OwnWallGRep> candidates)
    {
        foreach (var candidate in candidates)
        {
            if (state.LegendHolderGraphics.ContainsKey(candidate.Owner)
                || (state.NativeRootClassNames.GetValueOrDefault(candidate.Owner)
                    ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(candidate.Owner))) != "LegendComponentGRepHolder") continue;
            var (data, start) = candidate.Block.Read();
            if (GRepParserV2.ReadLegendHolderGraphics(data, start, candidate.Size) is { } graphics)
                state.LegendHolderGraphics.Add(candidate.Owner, graphics);
        }
    }
}