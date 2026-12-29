using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Geometry;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal static void DrawStructuralSectionTags(PdfPage page, RvtDocument document, Element view,
        ViewCropFrame crop, double scale, double originX, double originY, double minX, double minY)
    {
        if (page.Owner.Font is not { } font
            || document.RawData.StructuralSectionTags?.GetValueOrDefault(view.Id) is not { Count: > 0 } tags
            || document.RawData.StructuralSectionTagStyles is not { Count: > 0 } styles) return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var categories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        double ToX(double x) => originX + (x - minX) / scale;
        double ToY(double y) => originY + (y - minY) / scale;
        Point OnSheet(double[] p) => (ToX(Project(p, crop.Right)), ToY(Project(p, crop.Up)));
        var clip = SheetComposer.ViewportAnnotationRect(view, crop, ToX, ToY);
        bool? clipped = null;
        foreach (var tag in tags)
        {
            if (hidden?.Contains(tag.TagId) == true || hidden?.Contains(tag.TargetId) == true
                || categories?.Contains(tag.CategoryId) == true || !styles.TryGetValue(tag.SymbolId, out var style)
                || document.GetElement(tag.TargetId) is not { CategoryId: int category } target
                || categories?.Contains(category) == true
                || StructuralTagText(style.Label, target, document.GetElement(target.TypeId)) is not { Length: > 0 } text)
                continue;

            Point head = OnSheet(tag.Head);
            var label = style.Label;
            Point center = InSymbol(label.Ox * FeetToMillimetres, label.Oy * FeetToMillimetres, head);
            double size = style.FontPoints * 25.4 / 72;
            double ascent = size * font.Ascent / font.UnitsPerEm;
            double pitch = size * (font.Ascent - font.Descent + Math.Max(0, font.LineGap)) / font.UnitsPerEm;
            double width = label.Width * FeetToMillimetres;
            bool arial = false;
            if (style.RegularArial && font.HasArialMetrics
                && ArialLayout.TryMeasureAtSize(font, " ", size, out _, out double nativeAscent, out double nativePitch))
            {
                arial = true;
                ascent = nativeAscent;
                pitch = nativePitch;
                width = ArialLayout.SnapWidth(width);
            }
            var lines = label.Wrap ? PlanPrinter.WrapDraftingNoteText(text, width, Measure) : text.Split('\n');
            var widths = lines.Select(Measure).ToArray();
            double textWidth = widths.Max();
            double textHeight = lines.Count * pitch;
            if (clip is { } rect)
            {
                double halfX = (tag.Vertical ? textHeight : textWidth) / 2;
                double halfY = (tag.Vertical ? textWidth : textHeight) / 2;
                if (center.X - halfX < rect.X0 || center.X + halfX > rect.X1
                    || center.Y - halfY < rect.Y0 || center.Y + halfY > rect.Y1) continue;
            }
            clipped ??= SheetComposer.BeginViewportAnnotationClip(page, view, crop, ToX, ToY);

            if (tag.StraightVerticalOffset is double along)
                DrawLeader((center.X, head.Y - along * FeetToMillimetres / scale), null, textWidth);
            else if (tag.ElbowOffset is { } offset)
            {
                var bend = OnSheet([tag.Head[0] + offset[0], tag.Head[1] + offset[1], tag.Head[2] + offset[2]]);
                var attachment = tag.BoxAttachment is { } boxCenter
                    ? BoxTagLeaderEnd(target.BoundingBox, boxCenter, bend, crop, OnSheet, scale)
                    : target.Geometry?.Faces is { Count: > 0 } faces ? ClosestTagOutlinePoint(faces, OnSheet, bend) : null;
                if (attachment is { } end)
                    DrawLeader(end, bend, textWidth);
            }
            for (int i = 0; i < lines.Count; i++)
            {
                var baseline = InSymbol(-widths[i] / 2, (lines.Count * 0.5 - i) * pitch - ascent, center);
                page.DrawTextRotated(lines[i], baseline.X, baseline.Y, size, tag.Vertical ? 90 : 0);
            }

            Point InSymbol(double x, double y, Point origin) =>
                tag.Vertical ? (origin.X - y, origin.Y + x) : (origin.X + x, origin.Y + y);
            double Measure(string line) => arial && ArialLayout.TryMeasureAtSize(font, line, size, out double measured, out _)
                ? measured : page.MeasureText(line, size);
            void DrawLeader(Point end, Point? bend, double textWidth)
            {
                Point turn = bend ?? end;
                double along = tag.Vertical ? turn.Y - center.Y : turn.X - center.X;
                double offset = Math.CopySign(textWidth / 2 + style.LeaderGap * FeetToMillimetres, along);
                if (Math.Abs(along) <= Math.Abs(offset)) return;
                Point start = InSymbol(offset, 0, center);
                double pen = PlanPrinter.PlanAnnotationWidth(document, tag.CategoryId, 0.1);
                page.DrawLine(start.X, start.Y, turn.X, turn.Y, pen);
                if (bend.HasValue) page.DrawLine(turn.X, turn.Y, end.X, end.Y, pen);
                double dx = turn.X - end.X, dy = turn.Y - end.Y;
                if (!bend.HasValue) dy = center.Y - end.Y;
                double length = double.Hypot(dx, dy);
                if (!(length > 0) || style.ArrowSize <= 0 || style.ArrowAngle <= 0) return;
                double arrowLength = style.ArrowSize * FeetToMillimetres;
                double wing = arrowLength * Math.Tan(style.ArrowAngle / 2);
                double x = end.X + arrowLength * dx / length, y = end.Y + arrowLength * dy / length;
                page.DrawPolyline([end, (x - wing * dy / length, y + wing * dx / length),
                    (x + wing * dy / length, y - wing * dx / length)], 0, true, new PdfColor(0, 0, 0));
            }
        }
        if (clipped == true) page.EndClip();
    }

    private static Point? BoxTagLeaderEnd(double[]? bounds, double[] boxCenter, Point bend,
        ViewCropFrame crop, Func<double[], Point> project, double scale)
    {
        if (bounds is not { Length: 6 } || !GeometryValidation.BoundsAreValid(bounds)) return null;
        double[] halfSize = [(bounds[3] - bounds[0]) / 2, (bounds[4] - bounds[1]) / 2, (bounds[5] - bounds[2]) / 2];
        // This mode stores the head relative to the center of the target's bounding box.
        for (int i = 0; i < 3; i++)
            if (Math.Abs(boxCenter[i] - (bounds[i] + halfSize[i])) > 1e-5) return null;

        Point center = project(boxCenter);
        double dx = bend.X - center.X, dy = bend.Y - center.Y;
        return Math.Abs(dx) > Math.Abs(dy)
            ? (center.X + Math.CopySign(HalfExtent(crop.Right), dx), center.Y)
            : (center.X, center.Y + Math.CopySign(HalfExtent(crop.Up), dy));

        double HalfExtent(double[] axis) =>
            (halfSize[0] * Math.Abs(axis[0]) + halfSize[1] * Math.Abs(axis[1]) + halfSize[2] * Math.Abs(axis[2]))
            * FeetToMillimetres / scale;
    }

    internal static string? StructuralTagText(TfBlockDeserializer.TitleBlockLabel label, Element target, Element? type)
    {
        if (label.Parameters is not { } parts)
            return Value(label.ParamId) is { Length: > 0 } single ? label.Prefix + single + label.Suffix : null;
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            if (part.SecondarySource || part.LeadingSpaces is < 0 or > 100
                || Value(part.ParamId) is not { Length: > 0 } value) return null;
            if (text.Length > 0)
            {
                if (part.LeadingLineBreak) text.Append('\n');
                text.Append(' ', part.LeadingSpaces);
            }
            text.Append(part.Prefix).Append(value).Append(part.Suffix);
        }
        return text.ToString();

        string? Value(int parameter) => (BuiltInParameter)parameter switch
        {
            BuiltInParameter.ALL_MODEL_TYPE_NAME => type?.LookupParameter(BuiltInParameter.ALL_MODEL_TYPE_NAME)?.AsString(),
            BuiltInParameter.ALL_MODEL_FAMILY_NAME => target.FamilyName,
            _ => null,
        };
    }

    private static Point? ClosestTagOutlinePoint(IReadOnlyList<GeoFace> faces, Func<double[], Point> project, Point from)
    {
        Point? closest = null;
        double best = double.PositiveInfinity;
        foreach (var face in faces)
        {
            if (face.OuterVertices is not { Count: >= 3 } ring) continue;
            var a = project(ring[^1]);
            foreach (var vertex in ring)
            {
                var b = project(vertex);
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double span = dx * dx + dy * dy;
                if (span > 0)
                {
                    double t = Math.Clamp(((from.X - a.X) * dx + (from.Y - a.Y) * dy) / span, 0, 1);
                    Point p = (a.X + t * dx, a.Y + t * dy);
                    double distance = double.Hypot(p.X - from.X, p.Y - from.Y);
                    if (distance < best) (best, closest) = (distance, p);
                }
                a = b;
            }
        }
        return closest;
    }
}
