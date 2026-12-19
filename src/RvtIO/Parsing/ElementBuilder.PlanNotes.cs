using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static Dictionary<int, List<RevitFileInfo.PlanNote>> ReadPlanNotes(ParsingState state)
    {
        var byView = new Dictionary<int, List<RevitFileInfo.PlanNote>>();
        foreach (var (id, note) in state.NativeParams.Having(NativeParameterStore.Features.PlanNote))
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
            string? viewClass = state.NativeRootClassNames.GetValueOrDefault((uint)view)
                ?? TfClassNames.NameOf(state.ElemClassIdx.GetValueOrDefault((uint)view));
            RevitFileInfo.SpatialNoteLayout? spatialLayout = null;
            RevitFileInfo.DraftingNoteAnchor? draftingAnchor = null;
            bool horizontal = (bx, by, ux, uy) == (1d, 0d, 0d, 1d);
            int fontId = style.Fields.GetValueOrDefault("625:m_fontId");
            bool regularArialFont = style.Fields.GetValueOrDefault("625:m_bBold") == 0
                && style.Fields.GetValueOrDefault("625:m_bItalic") == 0
                && fontId > 0 && state.NativeParams.TryGetValue((uint)fontId, out var font)
                && string.Equals(font.StringFields.GetValueOrDefault("1923:m_name"), "Arial",
                    StringComparison.OrdinalIgnoreCase);
            bool regularArial = horizontal && regularArialFont;
            (double Angle, bool Centered, bool Bottom)? draftingLayout = null;
            RevitFileInfo.NoteAnchor? anchor = null;
            bool centered = false, bold = false;
            if (viewClass is "DBView3d" or "DBViewSection")
            {
                // The two saved top-anchor note layouts use left and right alignment, respectively.
                if (flags is not (0x2240 or 0x2302)
                    || style.Fields.GetValueOrDefault("625:m_bBold") != 0
                    || style.Fields.GetValueOrDefault("625:m_bItalic") != 0
                    || style.Fields.GetValueOrDefault("625:m_bUnderline") != 0 || note.PlanNoteUnderlined
                    || style.Fields.GetValueOrDefault("3931:m_textBoxVisibility") != 0
                    || StoredVector("m_orig") is not { } origin || StoredVector("m_baseVec") is not { } @base
                    || StoredVector("m_upVec") is not { } up)
                    continue;
                spatialLayout = new(origin, @base, up, flags == 0x2302, regularArialFont);
            }
            else if (flags != 0x2240 || !horizontal)
            {
                if (viewClass == "DBViewDrafting" && horizontal && flags == 0x2281
                    && style.Fields.GetValueOrDefault("625:m_bItalic") == 0
                    && style.Fields.GetValueOrDefault("625:m_bUnderline") == 0)
                {
                    centered = true;
                    bold = style.Fields.GetValueOrDefault("625:m_bBold") == 1;
                }
                else if (viewClass == "DBViewAnonDrafting" && horizontal && flags is 0x840 or 0x440 or 0x502
                    && style.Fields.GetValueOrDefault("625:m_bBold") == 0
                    && style.Fields.GetValueOrDefault("625:m_bItalic") == 0
                    && style.Fields.GetValueOrDefault("3931:m_textBoxVisibility") == 0)
                {
                    int pen = style.Ints.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LINE_PEN).Value;
                    draftingAnchor = new(flags == 0x840, flags == 0x502, regularArial, pen);
                }
                else if (viewClass is not ("DBViewAnonDrafting" or "DBViewLegend")
                    || fields.GetValueOrDefault("3928:m_bNoWrapping") != 1 || note.PlanNoteLeaders is { Count: > 0 }
                    || style.Fields.GetValueOrDefault("3931:m_textBoxVisibility") != 0
                    || style.Fields.GetValueOrDefault("625:m_bBold") != 0
                    || style.Fields.GetValueOrDefault("625:m_bItalic") != 0
                    || style.Fields.GetValueOrDefault("625:m_bUnderline") != 0)
                {
                    if (!TryAnchor()) continue;
                }
                else
                {
                    int background = style.Fields.GetValueOrDefault("625:m_background", -1);
                    if (viewClass == "DBViewLegend" && horizontal && background is 0 or 1 && flags is 0x240 or 0x840 or 0x881)
                    {
                        // The horizontal legend formats anchor at top left, bottom left or bottom centre.
                        if (flags != 0x240)
                        {
                            if (!text.Text.Contains('\n')) draftingLayout = (0, flags == 0x881, true);
                            else if (!TryAnchor()) continue;
                        }
                    }
                    // The unwrapped drafting formats anchor at top left or at the centre.
                    else if (flags is 0x240 or 0x481 && background == 1 && !text.Text.Contains('\n')
                        && Math.Abs(bx * bx + by * by - 1) < 1e-8 && Math.Abs(ux + by) < 1e-8 && Math.Abs(uy - bx) < 1e-8)
                        draftingLayout = (Math.Atan2(by, bx), flags == 0x481, false);
                    else if (!TryAnchor()) continue;
                }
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
            bool arrowFilled = false;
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
                    arrowFilled = arrow.Fields.GetValueOrDefault("2295:m_arrowFilled") == 1;
                }
            }
            if (!byView.TryGetValue(view, out var notes)) byView.Add(view, notes = new());
            notes.Add(new(text.Text, text.FontSizePoints!.Value, x, y, width, height,
                fields.GetValueOrDefault("3928:m_bNoWrapping") == 0,
                style.Fields.GetValueOrDefault("3931:m_textBoxVisibility") == 1,
                style.Fields.GetValueOrDefault("625:m_background", -1) == 0, padding, category,
                fields.GetValueOrDefault("3971:m_bArcLeaders") == 1, note.PlanNoteLeaders ?? [],
                arrowSize, arrowAngle, (int)id, draftingLayout, centered, bold, note.PlanNoteUnderlined)
            {
                SpatialLayout = spatialLayout, DraftingAnchor = draftingAnchor, RegularArial = regularArial,
                ArrowFilled = arrowFilled, Anchor = anchor,
            });

            // A horizontal note of any other saved format is placed from its flags: which side and which level of its
            // box sit on the saved point (0x40, 0x80, 0x100 and 0x200, 0x400, 0x800), and how its lines align (1 centre,
            // 2 right). The lines are left aligned or aligned like the side. 0x2000 does not move the text.
            bool TryAnchor()
            {
                int side = (flags & 0x1C0) switch { 0x40 => 0, 0x80 => 1, 0x100 => 2, _ => -1 };
                int level = (flags & 0xE00) switch { 0x200 => 0, 0x400 => 1, 0x800 => 2, _ => -1 };
                int align = flags & 3;
                if (!horizontal || side < 0 || level < 0 || (flags & ~0x2FC3) != 0 || align != 0 && align != side
                    || viewClass is not ("DBViewPlan" or "DBViewDrafting" or "DBViewAnonDrafting" or "DBViewLegend")
                    || style.Fields.GetValueOrDefault("625:m_bItalic") != 0)
                    return false;
                anchor = new(side / 2d, level / 2d, align / 2d);
                bold = style.Fields.GetValueOrDefault("625:m_bBold") == 1;
                return true;
            }

            double[]? StoredVector(string name)
            {
                double[] values = Enumerable.Range(0, 3)
                    .Select(i => numbers.GetValueOrDefault($"3928:{name}@{i}", double.NaN)).ToArray();
                return values.All(v => Math.Abs(v) < 1_000_000) ? values : null;
            }
        }
        return byView;
    }
}
