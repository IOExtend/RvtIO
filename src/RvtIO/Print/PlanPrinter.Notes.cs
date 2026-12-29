using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static void DrawPlanNotes(PdfPage page, RvtDocument document, int viewId, ViewCropFrame crop,
        PlanContent content, double scale, double originX, double originY)
    {
        if (page.Owner.Font == null || !crop.Right.SequenceEqual(new double[] { 1, 0, 0 })
            || !crop.Up.SequenceEqual(new double[] { 0, 1, 0 })
            || document.RawData.PlanNotes?.GetValueOrDefault(viewId) is not { Count: > 0 } notes) return;

        double X(double feet) => (feet * FeetToMillimetres - content.MinX) / scale + originX;
        double Y(double feet) => (feet * FeetToMillimetres - content.MinY) / scale + originY;

        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        if (hiddenCategories?.Contains((int)BuiltInCategory.OST_TextNotes) == true) return;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        foreach (var note in notes)
            if (hidden?.Contains(note.ElementId) != true && hiddenCategories?.Contains(note.CategoryId) != true)
                DrawTextNote(page, document, note, X, Y);
    }

    internal static bool DrawTextNote(PdfPage page, RvtDocument document, RevitFileInfo.PlanNote note,
        Func<double, double> toX, Func<double, double> toY, bool useSheetFontMetrics = false)
    {
        if (page.Owner.Font is not { } font) return false;
        if (note.DraftingAnchor is { } anchor)
        {
            DrawHorizontalDraftingNote(page, document, note, anchor, font, toX, toY);
            return true;
        }
        if (note.Anchor is { } placed)
        {
            DrawAnchoredNote(page, document, note, placed, font, toX, toY);
            return true;
        }
        (double X, double Y) Point(double[] feet) => (toX(feet[0]), toY(feet[1]));
        double width = note.WidthFeet * FeetToMillimetres, height = note.HeightFeet * FeetToMillimetres;
        double padding = note.PaddingFeet * FeetToMillimetres;
        double x = toX(note.X), y = toY(note.Y);
        double left = note.Centered ? x - width / 2 : x;
        double pen = PlanAnnotationWidth(document, note.CategoryId, 0.1);
        foreach (var leader in note.Leaders)
            DrawPlanNoteLeader(page, Point(leader.End), Point(leader.Elbow), Point(leader.Anchor),
                note.ArcLeaders, note.ArrowSizeFeet * FeetToMillimetres, note.ArrowAngle, note.ArrowFilled, pen);
        if (note.Opaque && !note.Centered)
            page.DrawRectangle(left, y - height, width, height, 0, 1);

        double size = note.FontPoints * 25.4 / 72;
        if (note.Bold) page.Owner.BoldFont ??= PdfFonts.TryFindNamed("Arial", bold: true);
        var lines = WrapPlanNoteText(page, note.Text, size, width, note.Wrap, note.Bold);
        var textFont = (note.Bold ? page.Owner.BoldFont : null) ?? font;
        double ascent = size * textFont.Ascent / textFont.UnitsPerEm;
        var alignment = note.Centered ? PdfTextAlignment.Center : PdfTextAlignment.Left;
        double linePitch = height / lines.Count;
        if (useSheetFontMetrics && note.RegularArial && !note.Centered && !note.Bold
            && textFont.HasArialMetrics
            && ArialLayout.TryMeasureAtSize(textFont, " ", size, out _, out double sheetAscent, out double sheetPitch))
            (ascent, linePitch) = (sheetAscent, sheetPitch);
        double baseline = y - ascent;
        if (note.Centered)
        {
            // A centered note's drawn background follows the laid-out text, even when its saved
            // frame still has room for a wrapped line.
            double fontPitch = size * (textFont.Ascent - textFont.Descent + Math.Max(0, textFont.LineGap)) / textFont.UnitsPerEm;
            if (fontPitch > 0) linePitch = Math.Min(linePitch, fontPitch);
            if (note.Opaque)
                for (int i = 0; i < lines.Count; i++)
                {
                    double lineWidth = page.MeasureText(lines[i], size, note.Bold);
                    page.DrawRectangle(x - lineWidth / 2, y - (i + 1) * linePitch, lineWidth, linePitch, 0, 1);
                }
        }
        if (note.HasBorder)
            page.DrawRectangle(left - padding, y - height - padding, width + 2 * padding, height + 2 * padding, pen);
        for (int i = 0; i < lines.Count; i++)
        {
            double lineY = baseline - i * linePitch;
            page.DrawStyledText(lines[i], x, lineY, size, alignment, 0, note.Bold);
            if (note.Underlined) page.DrawTextUnderline(lines[i], x, lineY, size, alignment, note.Bold);
        }
        return true;
    }

    private static void DrawAnchoredNote(PdfPage page, RvtDocument document, RevitFileInfo.PlanNote note,
        RevitFileInfo.NoteAnchor anchor, PdfTrueTypeFont font, Func<double, double> toX, Func<double, double> toY)
    {
        double size = note.FontPoints * 25.4 / 72;
        double width = note.WidthFeet * FeetToMillimetres, height = note.HeightFeet * FeetToMillimetres;
        if (note.Bold) page.Owner.BoldFont ??= PdfFonts.TryFindNamed("Arial", bold: true);
        var textFont = (note.Bold ? page.Owner.BoldFont : null) ?? font;
        double ascent = size * textFont.Ascent / textFont.UnitsPerEm;
        var lines = WrapPlanNoteText(page, note.Text, size, width, note.Wrap, note.Bold);
        double pitch = height / lines.Count;
        // The saved box may still have room for a wrapped line.
        double fontPitch = size * (textFont.Ascent - textFont.Descent + Math.Max(0, textFont.LineGap)) / textFont.UnitsPerEm;
        if (fontPitch > 0) pitch = Math.Min(pitch, fontPitch);
        double left = toX(note.X) - anchor.Side * width, top = toY(note.Y) + anchor.Level * height;

        double pen = PlanAnnotationWidth(document, note.CategoryId, 0.1);
        foreach (var leader in note.Leaders)
            DrawPlanNoteLeader(page, Point(leader.End), Point(leader.Elbow), Point(leader.Anchor),
                note.ArcLeaders, note.ArrowSizeFeet * FeetToMillimetres, note.ArrowAngle, note.ArrowFilled, pen);
        if (note.HasBorder)
        {
            double padding = note.PaddingFeet * FeetToMillimetres;
            page.DrawRectangle(left - padding, top - height - padding, width + 2 * padding, height + 2 * padding, pen);
        }
        for (int i = 0; i < lines.Count; i++)
        {
            double lineWidth = page.MeasureText(lines[i], size, note.Bold);
            double x = left + anchor.Alignment * (width - lineWidth), lineTop = top - i * pitch;
            if (note.Opaque && lineWidth > 0) page.DrawRectangle(x, lineTop - pitch, lineWidth, pitch, 0, 1);
            page.DrawStyledText(lines[i], x, lineTop - ascent, size, PdfTextAlignment.Left, 0, note.Bold);
            if (note.Underlined)
                page.DrawTextUnderline(lines[i], x, lineTop - ascent, size, PdfTextAlignment.Left, note.Bold);
        }

        (double X, double Y) Point(double[] feet) => (toX(feet[0]), toY(feet[1]));
    }

    private static void DrawHorizontalDraftingNote(PdfPage page, RvtDocument document,
        RevitFileInfo.PlanNote note, RevitFileInfo.DraftingNoteAnchor anchor, PdfTrueTypeFont font,
        Func<double, double> toX, Func<double, double> toY)
    {
        double size = note.FontPoints * 25.4 / 72;
        double width = note.WidthFeet * FeetToMillimetres;
        double height = note.HeightFeet * FeetToMillimetres;
        double ascent = size * font.Ascent / font.UnitsPerEm;
        bool arial = false;
        if (anchor.RegularArial && font.HasArialMetrics
            && ArialLayout.TryMeasureAtSize(font, " ", size, out _, out double arialAscent))
        {
            arial = true;
            ascent = arialAscent;
            width = ArialLayout.SnapWidth(width);
        }

        double pen = PenWidths.TryAnnotationWidth(document, anchor.PenNumber, out double savedPen)
            ? savedPen : PlanAnnotationWidth(document, note.CategoryId, 0.1);
        foreach (var leader in note.Leaders)
            DrawPlanNoteLeader(page, Point(leader.End), Point(leader.Elbow), Point(leader.Anchor),
                note.ArcLeaders, note.ArrowSizeFeet * FeetToMillimetres, note.ArrowAngle, note.ArrowFilled, pen);

        double x = toX(note.X), top = toY(note.Y) + height * (anchor.Bottom ? 1 : 0.5);
        var lines = note.Wrap ? WrapDraftingNoteText(note.Text, width, Measure) : note.Text.Split('\n');
        double pitch = height / lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            double lineWidth = Measure(line);
            double left = anchor.RightAligned ? x - lineWidth : x;
            double lineTop = top - i * pitch;
            if (note.Opaque && lineWidth > 0)
                page.DrawRectangle(left, lineTop - pitch, lineWidth, pitch, 0, 1);
            page.DrawText(line, left, lineTop - ascent, size);
            if (note.Underlined)
                page.DrawTextUnderline(line, left, lineTop - ascent, size, PdfTextAlignment.Left);
        }

        (double X, double Y) Point(double[] feet) => (toX(feet[0]), toY(feet[1]));
        double Measure(string text) => arial && ArialLayout.TryMeasureAtSize(font, text, size, out double measured, out _)
            ? measured : page.MeasureText(text, size);
    }

    internal static IReadOnlyList<string> WrapDraftingNoteText(string text, double width, Func<string, double> measure)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n'))
        {
            int start = 0, end = 0;
            foreach (Match word in Regex.Matches(paragraph, @"[^ \t]+"))
            {
                int next = word.Index + word.Length;
                if (end > start && measure(paragraph[start..next]) > width)
                {
                    lines.Add(paragraph[start..end]);
                    start = word.Index;
                }
                end = next;
            }
            lines.Add(paragraph[start..end]);
        }
        return lines;
    }

    internal static IReadOnlyList<string> WrapPlanNoteText(PdfPage page, string text, double size, double width, bool wrap,
        bool useBold = false, bool breakLongWords = false)
    {
        var paragraphs = text.Split('\n');
        if (!wrap) return paragraphs;

        var lines = new List<string>();
        foreach (string paragraph in paragraphs)
        {
            if (page.MeasureText(paragraph, size, useBold) <= width)
            {
                lines.Add(paragraph);
                continue;
            }
            // The spaces a paragraph starts with take up room on its first line. Callers that split long words keep
            // them out, so that the indent never cuts the first word.
            string line = breakLongWords ? "" : paragraph[..(paragraph.Length - paragraph.TrimStart(' ').Length)];
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                // The space after a word counts toward the saved wrapping width.
                string token = i == words.Length - 1 ? words[i] : words[i] + " ";
                if (!string.IsNullOrWhiteSpace(line) && page.MeasureText(line + token, size, useBold) > width)
                {
                    lines.Add(line.TrimEnd());
                    line = token;
                }
                else line += token;
                if (breakLongWords && page.MeasureText(line, size, useBold) > width)
                {
                    int[] offsets = StringInfo.ParseCombiningCharacters(line);
                    int start = 0;
                    while (start < offsets.Length - 1 && page.MeasureText(line[offsets[start]..], size, useBold) > width)
                    {
                        int end = start + 1;
                        while (end < offsets.Length - 1
                            && page.MeasureText(line[offsets[start]..offsets[end + 1]], size, useBold) <= width)
                            end++;
                        lines.Add(line[offsets[start]..offsets[end]].TrimEnd());
                        start = end;
                    }
                    line = line[offsets[start]..];
                }
            }
            lines.Add(line.TrimEnd());
        }
        return lines;
    }

    private static void DrawPlanNoteLeader(PdfPage page, (double X, double Y) end, (double X, double Y) elbow,
        (double X, double Y) anchor, bool arc, double arrowSize, double arrowAngle, bool arrowFilled, double pen)
    {
        double ux = elbow.X - end.X, uy = elbow.Y - end.Y;
        double vx = anchor.X - end.X, vy = anchor.Y - end.Y;
        double det = 2 * (ux * vy - uy * vx);
        double direction = Math.Atan2(uy, ux);
        if (arc && Math.Abs(det) > 1e-8)
        {
            double u = ux * ux + uy * uy, v = vx * vx + vy * vy;
            double cx = (u * vy - v * uy) / det, cy = (ux * v - vx * u) / det;
            double radius = Math.Sqrt(cx * cx + cy * cy);
            double start = Math.Atan2(-cy, -cx), through = Math.Atan2(uy - cy, ux - cx);
            double finish = Math.Atan2(vy - cy, vx - cx);
            double sweep = (finish - start + 2 * Math.PI) % (2 * Math.PI);
            if ((through - start + 2 * Math.PI) % (2 * Math.PI) > sweep) sweep -= 2 * Math.PI;
            page.DrawArc(end.X + cx, end.Y + cy, radius, start * 180 / Math.PI, (start + sweep) * 180 / Math.PI, pen);
            direction = start + Math.CopySign(Math.PI / 2, sweep);
        }
        else
        {
            page.DrawLine(end.X, end.Y, elbow.X, elbow.Y, pen);
            page.DrawLine(elbow.X, elbow.Y, anchor.X, anchor.Y, pen);
        }

        if (arrowSize <= 0) return;
        if (arrowFilled)
        {
            // The size of a filled arrowhead runs along the leader, and the width angle sets the base across it.
            double wing = arrowSize * Math.Tan(arrowAngle / 2);
            double cos = Math.Cos(direction), sin = Math.Sin(direction);
            double x = end.X + arrowSize * cos, y = end.Y + arrowSize * sin;
            page.DrawPolyline([end, (x - wing * sin, y + wing * cos), (x + wing * sin, y - wing * cos)], pen, true, 0);
            return;
        }
        double a = direction - arrowAngle / 2, b = direction + arrowAngle / 2;
        page.DrawLine(end.X, end.Y, end.X + arrowSize * Math.Cos(a), end.Y + arrowSize * Math.Sin(a), pen);
        page.DrawLine(end.X, end.Y, end.X + arrowSize * Math.Cos(b), end.Y + arrowSize * Math.Sin(b), pen);
    }
}
