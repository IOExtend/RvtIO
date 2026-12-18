using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static Dictionary<int, IReadOnlyDictionary<string, uint>> BuildViewRoomColors(RevitFileInfo info,
        ParsingState state)
    {
        var result = new Dictionary<int, IReadOnlyDictionary<string, uint>>();
        foreach (var (viewId, view) in state.NativeParams.Having(NativeParameterStore.Features.RoomColorScheme))
        {
            if (!view.Fields.TryGetValue("693:m_roomColorScheme", out int schemeId)) continue;
            if (schemeId == -1)
            {
                result.Add((int)viewId, System.Collections.ObjectModel.ReadOnlyDictionary<string, uint>.Empty);
                continue;
            }
            if (info.FillPatterns == null || schemeId <= 0
                || view.Fields.GetValueOrDefault("693:m_bBackground") != 1
                || !state.NativeParams.TryGetValue((uint)schemeId, out var scheme)
                || scheme.RoomColors is not { Count: > 0 } entries
                || scheme.Fields.GetValueOrDefault("690:m_categoryId") != (int)BuiltInCategory.OST_Rooms
                || scheme.Fields.GetValueOrDefault("690:m_paramId") != (int)BuiltInParameter.ROOM_NAME
                || scheme.Fields.GetValueOrDefault("690:m_bByRange", -1) != 0) continue;
            var colors = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var entry in entries)
                if (info.FillPatterns.TryGetValue(entry.PatternId, out var pattern) && pattern.Grids.Count == 0)
                    colors.TryAdd(entry.Name, entry.Color);
            if (colors.Count > 0) result.Add((int)viewId, colors);
        }
        return result;
    }
}
