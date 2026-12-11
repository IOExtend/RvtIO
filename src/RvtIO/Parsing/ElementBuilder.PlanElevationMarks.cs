using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static List<RevitFileInfo.PlanElevationMark> ReadPlanElevationMarks(ParsingState state)
    {
        var result = new List<RevitFileInfo.PlanElevationMark>();
        foreach (var (markerId, marker) in state.NativeParams.Having(NativeParameterStore.Features.ElevationMarker))
        {
            if (state.ElemClassIdx.GetValueOrDefault(markerId) != 2247
                || !marker.DoubleFields.TryGetValue("2247:m_pos@0", out double x) || !double.IsFinite(x)
                || !marker.DoubleFields.TryGetValue("2247:m_pos@1", out double y) || !double.IsFinite(y)
                || !state.NativeParams.TryGetValue((uint)marker.Fields.GetValueOrDefault("2247:m_symbolId"), out var type)
                || !state.NativeParams.TryGetValue((uint)type.Fields.GetValueOrDefault("1020:m_elevatnAttrId"), out var style)
                || style.Fields.GetValueOrDefault("2251:m_shape") != 1
                || style.DoubleFields.GetValueOrDefault("2251:m_ahAngleDouble") is not (> 0 and < Math.PI / 2 and var angle)
                || style.Fields.GetValueOrDefault("2251:m_elevationSymbolId") is not (> 0 and var bodyId)
                || !state.NativeParams.TryGetValue((uint)bodyId, out var body))
                continue;

            // The marker has four slots, an empty one holding no id. A marker with a pointer that is not understood
            // is left out as a whole; one whose slots are all empty is a bare circle.
            var arrows = new List<RevitFileInfo.PlanElevationArrow>();
            bool understood = true;
            for (int index = 0; index < 4 && understood; index++)
            {
                understood = marker.Fields.TryGetValue($"2247:m_arrowIds@{index}", out int arrowId);
                if (!understood || arrowId <= 0) continue;
                if (state.NativeParams.TryGetValue((uint)arrowId, out var arrow)
                    && arrow.Fields.GetValueOrDefault("2248:m_parentId") == (int)markerId
                    && arrow.Fields.GetValueOrDefault("621:m_dbViewId") is > 0 and var viewId
                    && arrow.DoubleFields.TryGetValue("2249:m_coarserScale", out double coarserScale)
                    && coarserScale is >= 0 and <= 1
                    && style.Fields.TryGetValue($"2251:m_orderedSubIndices@{index}", out int child)
                    && body.Fields.GetValueOrDefault($"1829:m_subInstData@{child}") is > 0 and var symbolId)
                    arrows.Add(new(index, arrowId, viewId, symbolId, coarserScale));
                else
                    understood = false;
            }
            if (!understood) continue;
            result.Add(new((int)markerId, x, y, bodyId, angle, style.Fields.GetValueOrDefault("2251:m_ahFilled") == 1,
                arrows));
        }
        return result;
    }
}
