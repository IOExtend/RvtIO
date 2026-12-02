using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static Dictionary<int, List<RevitFileInfo.PlanNote>> ReadPlanNotes(ParsingState state)
    {
        var byView = new Dictionary<int, List<RevitFileInfo.PlanNote>>();
        foreach (var (id, note) in state.NativeParams)
        {
            var fields = note.Fields;
            var numbers = note.DoubleFields;
            int flags = fields.GetValueOrDefault("3928:m_flags");
            int view = fields.GetValueOrDefault("m_ownerDBViewId");
            double bx = numbers.GetValueOrDefault("3928:m_baseVec@0");
            double by = numbers.GetValueOrDefault("3928:m_baseVec@1");
            double ux = numbers.GetValueOrDefault("3928:m_upVec@0");
            double uy = numbers.GetValueOrDefault("3928:m_upVec@1");
            if (note.PlanNoteText is not { Text.Length: > 0, FontSizePoints: > 0 and <= 200 } text
                || fields.GetValueOrDefault("m_id") != (int)id
                || view <= 0
                || fields.GetValueOrDefault("3928:m_attrId") is not > 0
                || !state.NativeParams.TryGetValue((uint)fields["3928:m_attrId"], out var style)) continue;
            (double Angle, bool Centered)? draftingLayout = null;
            if (flags != 8768 || (bx, by, ux, uy) != (1d, 0d, 0d, 1d))
            {
                // The unwrapped drafting formats anchor at top left (0x240) or at the centre (0x481).
                if (flags is not (0x240 or 0x481) || !IsDraftingView((uint)view)
                    || fields.GetValueOrDefault("3928:m_bNoWrapping") != 1 || text.Text.Contains('\n')
                    || note.PlanNoteLeaders is { Count: > 0 }
                    || style.Fields.GetValueOrDefault("625:m_background", -1) != 1
                    || style.Fields.GetValueOrDefault("3931:m_textBoxVisibility") != 0
                    || style.Fields.GetValueOrDefault("625:m_bBold") != 0
                    || style.Fields.GetValueOrDefault("625:m_bItalic") != 0
                    || style.Fields.GetValueOrDefault("625:m_bUnderline") != 0
                    || !(Math.Abs(bx * bx + by * by - 1) < 1e-8 && Math.Abs(ux + by) < 1e-8 && Math.Abs(uy - bx) < 1e-8))
                    continue;
                draftingLayout = (Math.Atan2(by, bx), flags == 0x481);
            }
            double x = numbers.GetValueOrDefault("3928:m_orig@0", double.NaN);
            double y = numbers.GetValueOrDefault("3928:m_orig@1", double.NaN);
            double width = numbers.GetValueOrDefault("3928:m_lineWidth");
            double height = numbers.GetValueOrDefault("3928:m_height");
            double padding = style.DoubleFields.GetValueOrDefault("3931:m_leaderOffsetSheet", double.NaN);
            int category = style.Fields.GetValueOrDefault("625:m_categoryId");
            if (!(Math.Abs(x) < 1_000_000 && Math.Abs(y) < 1_000_000) || !(width is > 0 and < 20)
                || !(height is > 0 and < 20) || !(padding is >= 0 and < 1) || category <= 0) continue;
            double arrowSize = 0, arrowAngle = 0;
            var arrowId = style.ElementIds.FirstOrDefault(entry => entry.ParamId == (int)BuiltInParameter.LEADER_ARROWHEAD).Value;
            if (arrowId > 0 && state.NativeParams.TryGetValue((uint)arrowId, out var arrow)
                && arrow.Fields.GetValueOrDefault("2295:m_tickType") == 8)
            {
                double size = PlanAnnotationDouble(arrow, BuiltInParameter.ARROW_SIZE);
                double angle = PlanAnnotationDouble(arrow, BuiltInParameter.LEADER_ARROW_WIDTH);
                if (size is > 0 and < 1 && angle is > 0 and < Math.PI)
                {
                    arrowSize = size;
                    arrowAngle = angle;
                }
            }
            if (!byView.TryGetValue(view, out var notes)) byView.Add(view, notes = new());
            notes.Add(new(text.Text, text.FontSizePoints!.Value, x, y, width, height,
                fields.GetValueOrDefault("3928:m_bNoWrapping") == 0,
                style.Fields.GetValueOrDefault("3931:m_textBoxVisibility") == 1,
                style.Fields.GetValueOrDefault("625:m_background", -1) == 0, padding, category,
                fields.GetValueOrDefault("3971:m_bArcLeaders") == 1, note.PlanNoteLeaders ?? [],
                arrowSize, arrowAngle, (int)id, draftingLayout));
        }
        return byView;

        bool IsDraftingView(uint id) =>
            (state.NativeRootClassNames.GetValueOrDefault(id)
                ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault(id))) == "DBViewAnonDrafting";
    }
}
