using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static void ReadPlanDimensions(RevitFileInfo info, ParsingState state)
    {
        const int equalityTextFlag = 0x80;
        var byView = new Dictionary<int, List<RevitFileInfo.PlanDimension>>();
        var styles = new Dictionary<int, RevitFileInfo.PlanDimensionStyle>();
        foreach (var (id, saved) in state.NativeParams.Having(NativeParameterStore.Features.PlanDimension))
        {
            if (saved is not { DimensionLine: { } line, DimensionReferences: { Count: >= 2 } references,
                    DimensionValues: { } values }
                || saved.Fields.GetValueOrDefault("m_id") != (int)id
                || saved.Fields.GetValueOrDefault("m_ownerDBViewId") is not > 0
                || saved.Fields.GetValueOrDefault("m_styleSymbolId") is not > 0
                || saved.Fields.GetValueOrDefault("160:m_useEqualityFormula") != 0
                || saved.Fields.GetValueOrDefault("160:m_showLabelGP") != 0
                || saved.Fields.GetValueOrDefault("159:m_multiReferenceAnnotationId") > 0
                || saved.CellClasses is { Length: > 0 }
                || values.Count != references.Count - 1 || values.Any(value => !(value > 0 && double.IsFinite(value)))
                || !line.Origin.All(value => Math.Abs(value) < 1_000_000) || !line.Direction.All(double.IsFinite)
                || references.Any(point => point.Any(value => !(Math.Abs(value) < 1_000_000)))) continue;
            int flags = saved.Fields.GetValueOrDefault("160:m_flags");
            if ((flags & ~equalityTextFlag) is not (8 or 12)) continue;
            int view = saved.Fields["m_ownerDBViewId"], style = saved.Fields["m_styleSymbolId"];
            if (!state.NativeParams.TryGetValue((uint)style, out var nativeStyle)) continue;
            string? equalityText = null;
            if ((flags & equalityTextFlag) != 0)
            {
                equalityText = nativeStyle.StringFields.GetValueOrDefault("174:m_equalityText");
                if (references.Count < 3 || string.IsNullOrWhiteSpace(equalityText) || equalityText.Contains('\n') || equalityText.Contains('\r')
                    || nativeStyle.Fields.GetValueOrDefault("174:m_equalityWitnessDisplay", -1) != 0) continue;
            }

            if (!styles.TryGetValue(style, out var decoded)) decoded = ReadStyle(nativeStyle);
            if (decoded == null) continue;
            if (equalityText == null && nativeStyle.Fields.GetValueOrDefault("174:m_alternateUnits", -1) != 0
                && (decoded.AlternateFormatBelow == null
                    || saved.DimensionLabels?.Values.Any(label => !string.IsNullOrEmpty(label.Below)) == true)) continue;
            styles.TryAdd(style, decoded);

            if (!byView.TryGetValue(view, out var dimensions)) byView.Add(view, dimensions = new());
            dimensions.Add(new((int)id, style, line.Origin, line.Direction, references, values)
            {
                Labels = saved.DimensionLabels,
                WitnessGaps = saved.DimensionWitnessGaps,
                LeaderEnabled = (flags & 4) != 0,
                EqualityText = equalityText,
            });
        }
        info.PlanDimensions = byView;
        info.PlanDimensionStyles = styles;

        RevitFileInfo.PlanDimensionStyle? ReadStyle(TfBlockDeserializer.NativeParams style)
        {
            var fields = style.Fields;
            int fontId = fields.GetValueOrDefault("625:m_fontId");
            int tickId = fields.GetValueOrDefault("174:m_arrowHeadStyleId");
            int category = fields.GetValueOrDefault("625:m_categoryId");
            int tickCategory = fields.GetValueOrDefault("174:m_tickCategoryId");
            // Continuous dimensions with the project length format and either one diagonal tick or open arrows.
            if (fields.GetValueOrDefault("174:m_dimensionStyleType", -1) != 0
                || fields.GetValueOrDefault("174:m_linearDimType") != 1
                || fields.GetValueOrDefault("174:m_textAlignment") != 1
                || fields.GetValueOrDefault("174:m_textLoc", -1) != 0
                || fields.GetValueOrDefault("174:m_dimWitnCntrlExtBelow", -1) != 0
                || fields.GetValueOrDefault("174:linearFormatUsesDefault") != 1
                || !string.IsNullOrEmpty(style.StringFields.GetValueOrDefault("174:m_prefix"))
                || !string.IsNullOrEmpty(style.StringFields.GetValueOrDefault("174:m_suffix"))
                || category <= 0 || tickCategory <= 0 || fontId <= 0 || tickId <= 0
                || !state.NativeParams.TryGetValue((uint)fontId, out var font)
                || !state.NativeParams.TryGetValue((uint)tickId, out var tick)) return null;
            int tickType = tick.Fields.GetValueOrDefault("2295:m_tickType", -1);
            double arrowAngle = 0;
            if (tickType == 8 && tick.Fields.GetValueOrDefault("2295:m_arrowFilled", -1) == 0
                && tick.Fields.GetValueOrDefault("2295:m_arrowClosed", -1) == 0)
            {
                // The interior tick of an arrow style stands in only where the arrows do not fit.
                arrowAngle = PlanAnnotationDouble(tick, BuiltInParameter.LEADER_ARROW_WIDTH);
                if (!(arrowAngle is > 0 and < 2)) return null;
            }
            else if (tickType != 0 || fields.GetValueOrDefault("174:m_interiorTickMarkStyleId") != tickId)
                return null;
            double height = font.DoubleFields.GetValueOrDefault("1923:m_size");
            double size = PlanAnnotationDouble(tick, BuiltInParameter.ARROW_SIZE);
            double extension = PlanAnnotationDouble(style, BuiltInParameter.DIM_LINE_EXTENSION);
            double witness = PlanAnnotationDouble(style, BuiltInParameter.WITNS_LINE_EXTENSION);
            double gap = PlanAnnotationDouble(style, BuiltInParameter.WITNS_LINE_GAP_TO_ELT);
            double textGap = PlanAnnotationDouble(style, BuiltInParameter.TEXT_DIST_TO_LINE);
            return height is > 0 and < 1 && size is > 0 and < 1 && extension is >= 0 and < 1
                    && witness is >= 0 and < 1 && gap is >= 0 and < 1 && textGap is >= 0 and < 1
                ? new(height, category, tickCategory, extension, witness, gap, textGap, size)
                {
                    AlternateFormatBelow = fields.GetValueOrDefault("174:m_alternateUnits") == 2
                        && style.DimensionAlternateFormat is { UseDefault: 0, Unit.Length: > 0, Accuracy: > 0 and < double.PositiveInfinity } alternate
                        && string.IsNullOrEmpty(style.StringFields.GetValueOrDefault("174:m_alternateUnitsPrefix"))
                        && string.IsNullOrEmpty(style.StringFields.GetValueOrDefault("174:m_alternateUnitsSuffix"))
                        ? alternate : null,
                    CurvedLeaderForMovedText = fields.GetValueOrDefault("174:m_leaderType") == 1
                        && fields.GetValueOrDefault("174:m_leaderDisplayCondition") == 1
                        && fields.GetValueOrDefault("174:m_leaderTextLocation", -1) == 0,
                    ArrowAngle = arrowAngle,
                    OpaqueText = fields.GetValueOrDefault("625:m_background", -1) == 0,
                } : null;
        }
    }

    private static double PlanAnnotationDouble(TfBlockDeserializer.NativeParams item, BuiltInParameter parameter)
    {
        foreach (var (id, value) in item.Doubles)
            if (id == (int)parameter) return value;
        return double.NaN;
    }
}
