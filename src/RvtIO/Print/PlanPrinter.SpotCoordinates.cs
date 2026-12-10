using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    /// <summary>Draws the spot coordinates of a plan view as Revit prints them: the symbol of the type at the end of the
    /// shoulder, turned so that its long arm runs back under the text; the leader from the bend to the marked point
    /// with a filled arrowhead there; and the north value over the east value, each after its indicator, as one block
    /// left aligned whose middle stands the type's text offset back from the end of the shoulder, its gap above it.
    /// The text hides what is under it when the type says so.</summary>
    internal static void DrawSpotCoordinates(PdfPage page, RvtDocument document, int viewId, ViewCropFrame crop,
        PlanContent content, double scale, double originX, double originY)
    {
        var data = document.RawData;
        if (crop.Right is not [1, 0, 0] || crop.Up is not [0, 1, 0]
            || data.SpotCoordinates?.GetValueOrDefault(viewId) is not { Count: > 0 } spots
            || data.SerializedFormatSettings is not { } formatting || page.Owner.Font is not { } font)
            return;
        var hiddenCategories = data.ViewHiddenCategories?.GetValueOrDefault(viewId);
        // The reader gives every spot dimension the category of spot elevations; a coordinate type makes it a spot
        // coordinate, which the view hides with its own category.
        if (hiddenCategories?.Contains((int)BuiltInCategory.OST_SpotCoordinates) == true) return;
        var styles = data.GraphicsStylePens;
        double modelToPaper = FeetToMillimetres / scale;
        double X(double feet) => feet * modelToPaper - content.MinX / scale + originX;
        double Y(double feet) => feet * modelToPaper - content.MinY / scale + originY;
        foreach (var spot in spots)
        {
            var style = spot.Style;
            double size = SheetComposer.SymbolLabelTextSize(font, 0, style.TextHeightFeet);
            if (!(size > 0) || ViewPhaseVisibility.Hides(data, viewId, spot.ElementId)
                || CompactValueFormatter.Format(spot.North, ProjectLengthUnits.LengthSpecName, formatting)
                    is not { Length: > 0 } north
                || CompactValueFormatter.Format(spot.East, ProjectLengthUnits.LengthSpecName, formatting)
                    is not { Length: > 0 } east)
                continue;
            (double X, double Y) point = (X(spot.Point[0]), Y(spot.Point[1]));
            (double X, double Y) bend = (X(spot.Bend[0]), Y(spot.Bend[1]));
            (double X, double Y) end = (bend.X + spot.ShoulderLength * modelToPaper, bend.Y);

            // The symbol's own x axis runs back along the shoulder; its y axis stays up.
            (double X, double Y) Symbol(double[] p) => (end.X - p[0] * FeetToMillimetres, end.Y + p[1] * FeetToMillimetres);
            foreach (var curve in style.SymbolCurves)
            {
                if (styles == null || !styles.TryGetValue(curve.StyleId, out var stroke)
                    || stroke.CategoryId == (int)BuiltInCategory.OST_InvisibleLines
                    || hiddenCategories?.Contains(stroke.CategoryId) == true
                    || stroke.LinePatternId is not (-3000010 or -1) || stroke.Color is < 0 or > 0xffffff) continue;
                double width = PenWidths.TryAnnotationWidth(document, stroke.PenNumber > 0 ? stroke.PenNumber : 1,
                    out double pen) ? pen : 0.1;
                page.DrawPolyline(curve.Points.Select(Symbol).ToArray(), width, false, null, Rgb(stroke.Color));
            }
            foreach (var fill in style.SymbolFills)
            {
                int rgb = (int)fill.Color;
                var fillStyle = default((int CategoryId, int OwnerId, int GStyleType, int PenNumber, int Color, int LinePatternId));
                bool styled = styles != null && styles.TryGetValue(fill.StyleId, out fillStyle);
                if (fill.Color == Parsing.GRepParserV2.DetailColorFromStyle) rgb = styled ? fillStyle.Color : -1;
                if (rgb is < 0 or > 0xffffff || styled && hiddenCategories?.Contains(fillStyle.CategoryId) == true
                    || data.FillPatterns?.GetValueOrDefault(fill.PatternId) is not { Grids.Count: 0 }) continue;
                page.FillPolygons(fill.Rings.Select(ring => (IReadOnlyList<(double X, double Y)>)ring.Select(Symbol).ToArray()),
                    Rgb(rgb), evenOdd: true);
            }

            double leaderPen = PlanAnnotationWidth(document, style.LineCategory, 0.1);
            DrawPlanNoteLeader(page, point, bend, end, false, style.ArrowSizeFeet * FeetToMillimetres, style.ArrowAngle,
                true, leaderPen);

            string[] lines = [$"{style.NorthIndicator} {north}", $"{style.EastIndicator} {east}"];
            // Revit lays regular Arial out with the system's metrics at 384 dpi: line pitch, ascent and widths as it
            // measures them.
            double ascent = size * font.Ascent / font.UnitsPerEm;
            double pitch = size * (font.Ascent - font.Descent + Math.Max(0, font.LineGap)) / font.UnitsPerEm;
            double below = -size * font.Descent / font.UnitsPerEm;
            var widths = lines.Select(line => page.MeasureText(line, size)).ToArray();
            if (style.RegularArial && string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
                && WindowsArialLayout.TryMeasureAtSize(lines[0], size, out double topWidth, out double arialAscent,
                    out double arialPitch)
                && WindowsArialLayout.TryMeasureAtSize(lines[1], size, out double bottomWidth, out _))
            {
                (ascent, pitch, below) = (arialAscent, arialPitch, arialPitch - arialAscent);
                widths = [topWidth, bottomWidth];
            }
            double left = end.X - style.TextOffsetFeet * FeetToMillimetres - widths.Max() / 2;
            double bottom = end.Y + style.TextGapFeet * FeetToMillimetres;
            for (int i = 0; i < lines.Length; i++)
            {
                double baseline = bottom + below + (lines.Length - 1 - i) * pitch;
                if (style.OpaqueText)
                    page.FillPolygons([[(left, baseline - below), (left + widths[i], baseline - below),
                        (left + widths[i], baseline + ascent), (left, baseline + ascent)]], new PdfColor(1, 1, 1));
            }
            for (int i = 0; i < lines.Length; i++)
                page.DrawText(lines[i], left, bottom + below + (lines.Length - 1 - i) * pitch, size);
        }

        static PdfColor Rgb(int rgb) => new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
    }
}
