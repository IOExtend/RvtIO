using RvtIO.Model;
using RvtIO.BuiltIns;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private static bool DrawPlanOpeningTags(PdfPage page, RvtDocument? document, int? viewId,
        Func<double, double> toX, Func<double, double> toY)
    {
        if (document == null || viewId is not int view || page.Owner.Font == null
            || document.RawData.PlanOpeningTags?.GetValueOrDefault(view) is not { Count: > 0 } tags
            || document.RawData.PlanOpeningTagStyles is not { Count: > 0 } styles) return false;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view);
        bool ownTags = false;
        foreach (var tag in tags)
        {
            var element = document.GetElement(tag.ElementId);
            if (element == null) continue;
            // A wall tag says nothing about the marks of the doors and windows.
            bool wallTag = element.CategoryId == (int)BuiltInCategory.OST_Walls;
            if (wallTag && hiddenCategories?.Contains((int)BuiltInCategory.OST_WallTags) == true) continue;
            // The tag of a hidden host stays unprinted and still stands for the view's own tags: the generated marks
            // are for a view that has none, not for the openings that remain untagged.
            if (hidden?.Contains(element.Id) == true
                || element.CategoryId is int category && hiddenCategories?.Contains(category) == true)
            {
                ownTags |= !wallTag;
                continue;
            }
            if (!styles.TryGetValue(tag.SymbolId, out var style)) continue;
            var label = style.Label;
            var owner = label.ParamId == (int)BuiltInParameter.ALL_MODEL_TYPE_MARK
                ? document.GetElement(element.TypeId) : element;
            if (owner?.LookupParameter((BuiltInParameter)label.ParamId)?.Value is not string { Length: > 0 } value)
                continue;
            (double X, double Y)? leaderEnd = null;
            if (tag.LeaderOffset is double offset)
            {
                leaderEnd = WallLeaderEnd(element, tag.X, tag.Y, offset);
                if (leaderEnd == null) continue;
            }
            double x = toX(tag.X * FeetToMillimetres), y = toY(tag.Y * FeetToMillimetres);
            double pen = PlanAnnotationWidth(document, wallTag ? (int)BuiltInCategory.OST_WallTags
                : element.CategoryId == (int)BuiltInCategory.OST_Windows
                    ? (int)BuiltInCategory.OST_WindowTags : (int)BuiltInCategory.OST_DoorTags, 0.1);
            DrawTagSymbol(page, document, style, value, x, y, pen);
            if (leaderEnd is { } end)
                DrawTagLeader(page, style, x, y, toX(end.X * FeetToMillimetres), toY(end.Y * FeetToMillimetres), pen);
            ownTags |= !wallTag;
        }
        return ownTags;
    }

    /// <summary>Where the straight leader of a wall tag meets its wall, in feet: the foot of the tag head on the wall
    /// line. Only for a wall that runs along a model axis, whose leader leaves the middle of a side of the tag.</summary>
    internal static (double X, double Y)? WallLeaderEnd(Element wall, double x, double y, double offset)
    {
        if (wall.Location is not { CurveType: "Line", StartPoint: { Length: 3 } from, EndPoint: { Length: 3 } to })
            return null;
        double dx = to[0] - from[0], dy = to[1] - from[1], length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0) || Math.Abs(dx) > 1e-9 && Math.Abs(dy) > 1e-9) return null;
        double nx = -dy / length, ny = dx / length;
        // The file saves the same distance; a disagreement means the leader does not run to this line.
        return Math.Abs((x - from[0]) * nx + (y - from[1]) * ny - offset) <= 1e-6
            ? (x - offset * nx, y - offset * ny) : null;
    }

    private static void DrawTagLeader(PdfPage page, Model.RevitFileInfo.PlanOpeningTagStyle style, double x, double y,
        double endX, double endY, double pen)
    {
        var corners = style.Lines.SelectMany(line => new[] { (X: line.X0, Y: line.Y0), (X: line.X1, Y: line.Y1) })
            .Concat(style.Arcs.SelectMany(arc => new[]
                { (X: arc.X - arc.Radius, Y: arc.Y - arc.Radius), (X: arc.X + arc.Radius, Y: arc.Y + arc.Radius) }))
            .ToList();
        if (corners.Count == 0) return;
        double startX = x, startY = y;
        if (Math.Abs(endX - x) > Math.Abs(endY - y))
            startX += (endX > x ? corners.Max(p => p.X) : corners.Min(p => p.X)) * FeetToMillimetres;
        else
            startY += (endY > y ? corners.Max(p => p.Y) : corners.Min(p => p.Y)) * FeetToMillimetres;
        // A head that stands on its wall has no leader left to draw.
        if ((endX - startX) * (endX - x) + (endY - startY) * (endY - y) > 0)
            page.DrawLine(startX, startY, endX, endY, pen);
    }

    internal static void DrawTagSymbol(PdfPage page, RvtDocument? document, Model.RevitFileInfo.PlanOpeningTagStyle style,
        string value, double x, double y, double pen)
    {
        if (page.Owner.Font is not { } font) return;
        var label = style.Label;
        var (labelX, _, baseline, size, alignment) = AnnotationLabelLayout(font, label, style.FontPoints, x, y);
        foreach (var line in style.Lines)
            page.DrawLine(x + line.X0 * FeetToMillimetres, y + line.Y0 * FeetToMillimetres,
                x + line.X1 * FeetToMillimetres, y + line.Y1 * FeetToMillimetres, pen);
        foreach (var arc in style.Arcs)
            page.DrawArc(x + arc.X * FeetToMillimetres, y + arc.Y * FeetToMillimetres,
                arc.Radius * FeetToMillimetres, arc.Start, arc.End, pen);
        DrawAnnotationLabel(page, document, label, label.Prefix + value + label.Suffix, x, y, labelX, baseline, size,
            alignment);
    }
}
