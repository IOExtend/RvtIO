using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class SheetComposer
{
    /// <summary>The size in millimetres at which Revit prints a named font whose text has the given cap height:
    /// the cap height of the regular face of the font sets the size, and the size is rounded to half a point.
    /// A Courier New Bold Italic title of 2.4 mm caps prints at 12 pt, not the 11.5 pt its own caps give.</summary>
    internal static double NamedFontSize(double capMillimetres, int unitsPerEm, int regularCapHeight)
    {
        const double pointToMillimetres = 25.4 / 72;
        double points = capMillimetres * unitsPerEm / regularCapHeight / pointToMillimetres;
        return Math.Round(points * 2) / 2 * pointToMillimetres;
    }

    /// <summary>How far the text box of a label reaches from its baseline on one side, in millimetres: the ascent
    /// or the descent of the font (its sign is ignored) plus half of the line gap, at the given size.</summary>
    internal static double LabelExtent(double sizeMillimetres, int unitsPerEm, int ascentOrDescent, int lineGap) =>
        (Math.Abs(ascentOrDescent) + lineGap / 2.0) * sizeMillimetres / unitsPerEm;

    internal static (double X, double Y, double Width, double Height)? DrawGraphicalColumnSchedule(
        PdfPage page, RvtDocument document, GraphicalColumnSchedule schedule, GraphicalColumnPlacement placement,
        double originX, double originY)
    {
        var levels = new List<(string Name, double Elevation)>(schedule.LevelIds.Length);
        foreach (int id in schedule.LevelIds)
        {
            var element = document.GetElement(id);
            if (element?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is not double elevation
                || !double.IsFinite(elevation)) return null;
            levels.Add((element.Name ?? "", elevation));
        }
        if (levels.Count == 0) return null;

        double scale = schedule.Scale * FeetToMillimetres;
        double cell = schedule.CellWidth * FeetToMillimetres;
        double side = schedule.SideWidth * FeetToMillimetres;
        double below = schedule.HeightBelow * FeetToMillimetres;
        double low = levels.Min(level => level.Elevation) * scale;
        double high = levels.Max(level => level.Elevation) * scale;
        double top = high + schedule.HeightAbove * FeetToMillimetres;
        double bottom = low - below;
        double inset = side / 20;
        const double titleShift = 1.905;
        double levelGap = inset + schedule.LevelText.CapHeight * FeetToMillimetres / 3;
        double pen = PenWidths.TryAnnotationWidth(document, 1, out double annotationPen) ? annotationPen : 0.1;
        const int columnCategory = (int)BuiltInCategory.OST_StructuralColumns;
        int scaleDenominator = (int)Math.Round(1 / schedule.Scale);
        PenWidths.TryGetStyle(document, columnCategory, false, out int projectionPen, out int columnRgb, out int linePattern);
        var categoryStyle = new ProjectionLineStyle(projectionPen, columnRgb, linePattern).WithOverrides(schedule.CategoryProjection);
        var categoryStroke = ResolveColumnStroke(categoryStyle);
        const int stickCategory = (int)BuiltInCategory.OST_StructuralColumnStickSymbols;
        ProjectionLineStyle? stickStyle = PenWidths.TryGetStyle(document, stickCategory, false, out int stickPen,
            out int stickRgb, out int stickPattern)
            ? new ProjectionLineStyle(stickPen, stickRgb, stickPattern).WithOverrides(schedule.StickProjection) : null;
        var tangentStyle = new ProjectionLineStyle(2, 0x7f7f7f, null);
        var tangentStroke = ResolveColumnStroke(tangentStyle, 0.18);
        var levelFont = ResolveFont(schedule.LevelText);
        var locationFont = ResolveFont(schedule.LocationText);
        var titleFont = ResolveFont(schedule.TitleText);
        var tags = document.RawData.GraphicalColumnTags?.GetValueOrDefault(placement.ViewId)?.ToLookup(tag => tag.ColumnId);
        double y = originY;
        (double X, double Y, double Width, double Height)? bounds = null;

        // A GCSViewport stores the origin of the schedule and the rows whose columns it displays.
        // The original grid and headings are laid out across all its rows.
        int row = 1;
        foreach (var positions in schedule.Positions.Chunk(schedule.ColumnsPerRow))
        {
            bool last = row == (schedule.Positions.Length - 1) / schedule.ColumnsPerRow + 1;
            double title = (last ? schedule.LastTitleHeight : schedule.TitleHeight) * scale;
            double bandTop = y + top + title;
            double bandBottom = y + bottom;
            double footer = y + low - below / 2;
            double right = originX + positions.Length * cell + 2 * side;
            double rightLevelRule = right - side + inset / 2;
            bool showColumns = row >= placement.FirstRow && row <= placement.LastRow;
            if (showColumns)
            {
                var frame = bounds;
                bounds = (originX, bandBottom, Math.Max(right - originX, frame?.Width ?? 0),
                    (frame is { } prior ? prior.Y + prior.Height : bandTop) - bandBottom);
            }
            if (bandTop > 0 && bandBottom < page.Size.HeightMillimetres)
            {
                page.DrawRectangle(originX, bandBottom, right - originX, bandTop - bandBottom, pen);
                Horizontal(footer);
                if (title > 0)
                {
                    Horizontal(y + top);
                    // The reference sets the title 1.9 mm right of the band centre, whatever the band width. It hangs
                    // the title from the top rule of its band by the ascent of its font in the system layout, and
                    // otherwise centres the caps in the band.
                    double titleBaseline = TitleAscent(titleFont) is double hang
                        ? y + top + title - hang
                        : y + top + (title - schedule.TitleText.CapHeight * FeetToMillimetres) / 2;
                    Write(schedule.Title, (originX + right) / 2 + titleShift, titleBaseline,
                        titleFont, PdfTextAlignment.Center);
                }
                for (int index = 0; index <= positions.Length; index++)
                {
                    double x = originX + side + index * cell;
                    page.DrawLine(x, bandBottom, x, y + top, pen);
                }
                // The two level columns have a double rule at the boundary with the column cells.
                page.DrawLine(originX + side - inset / 2, bandBottom, originX + side - inset / 2, y + top, pen);
                page.DrawLine(rightLevelRule, bandBottom, rightLevelRule, y + top, pen);
                for (int index = 0; index < levels.Count; index++)
                {
                    if (schedule.HiddenLevels.Contains(schedule.LevelIds[index])) continue;
                    var level = levels[index];
                    double lineY = y + level.Elevation * scale;
                    Horizontal(lineY);
                    string? elevationText = FormatLength(level.Elevation);
                    foreach (double x in new[] { originX + inset, rightLevelRule + inset })
                    {
                        Write(level.Name, x, lineY + Standing(levelFont), levelFont);
                        Write(elevationText, x, lineY - Hanging(levelFont, schedule.LevelText.CapHeight * FeetToMillimetres),
                            levelFont);
                    }
                }
                double locationCap = schedule.LocationText.CapHeight * FeetToMillimetres;
                Write("Column Locations", originX + inset, footer - Hanging(locationFont, locationCap),
                    locationFont);
                for (int index = 0; index < positions.Length; index++)
                {
                    var position = positions[index];
                    var columns = position.ColumnIds.Select(document.GetElement).OfType<Element>().ToArray();
                    double x = originX + side + (index + 0.5) * cell;
                    Write(Location(position, columns), x, (footer + bandBottom - locationCap) / 2,
                        locationFont, PdfTextAlignment.Center);
                    if (!showColumns) continue;
                    foreach (var column in columns)
                    {
                        // The instance box still reaches the nominal level when a join shortens the solid.
                        var box = column.Geometry?.BoundingBox is { } solid && UsableColumnBox(solid)
                            ? solid : column.BoundingBox;
                        if (box != null && UsableColumnBox(box))
                        {
                            double width = (box[3] - box[0]) * scale;
                            double lower = Math.Max(low, box[2] * scale);
                            double upper = Math.Min(high, box[5] * scale);
                            if (width > 0 && upper > lower)
                            {
                                if (stickStyle is { } stick && DrawsAsStick(column))
                                    DrawStick(column, stick, x, y + lower, y + upper);
                                else
                                {
                                    DrawColumn(column, x - width / 2, y + lower, width, upper - lower);
                                    DrawFamilyLines(column, box, x, y, lower, upper);
                                }
                            }
                        }
                        if (tags != null)
                            foreach (var tag in tags[column.Id])
                                DrawTag(column, tag);
                    }
                }
            }
            y -= bandTop - bandBottom + schedule.HeightBetween * FeetToMillimetres;
            row++;

            void Horizontal(double ruleY) => page.DrawLine(originX, ruleY, right, ruleY, pen);
        }
        return bounds;

        static bool UsableColumnBox(double[] box) =>
            box.Length >= 6 && box.All(double.IsFinite) && box[3] > box[0] && box[5] > box[2];

        (double Width, PdfColor Ink, double[] Dashes) ResolveColumnStroke(ProjectionLineStyle style, double? fallbackWidth = null)
        {
            double width = style.PenNumber is int number && document.RawData.PenWidthTable is { } widths
                && PenWidths.TryPenWidth(widths, number, scaleDenominator, out double savedWidth) ? savedWidth : fallbackWidth ?? pen;
            int rgb = style.Color ?? 0;
            var ink = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
            LinePatterns.TryGetPatternDashes(document, style.PatternId ?? 0, out var dashes);
            return (width, ink, dashes);
        }

        void DrawColumn(Element column, double x, double y, double width, double height)
        {
            var elementStyle = schedule.ElementProjections?.GetValueOrDefault(column.Id) ?? default;
            var (columnPen, columnInk, columnDashes) = elementStyle == default
                ? categoryStroke : ResolveColumnStroke(categoryStyle.WithOverrides(elementStyle));
            const double pointsPerMillimetre = 72 / 25.4;
            PdfColor? fill = null;
            if (schedule.FlatColors
                && column.LookupParameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.AsElementId() is > 0 and int material)
            {
                // A solid surface pattern of the material covers its shading colour.
                fill = FillHatch.SolidMaterialPattern(document, material, cut: false);
                if (fill == null && document.GetElement(material)?.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value
                        is int rgb and >= 0 and <= 0xffffff)
                    fill = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb >> 16) / 255d);
            }
            if (columnDashes.Length > 0)
            {
                if (fill != null)
                    page.DrawPolyline([(x, y), (x + width, y), (x + width, y + height), (x, y + height)],
                        0, true, fill, null);
                var horizontal = LinePatterns.FitEndpointDashes(width * pointsPerMillimetre, columnDashes);
                var vertical = LinePatterns.FitEndpointDashes(height * pointsPerMillimetre, columnDashes);
                page.SetDashPoints(horizontal);
                page.DrawLine(x, y, x + width, y, columnPen, columnInk);
                page.DrawLine(x, y + height, x + width, y + height, columnPen, columnInk);
                page.SetDashPoints(vertical);
                page.DrawLine(x, y, x, y + height, columnPen, columnInk);
                page.DrawLine(x + width, y, x + width, y + height, columnPen, columnInk);
                page.ResetDash();
            }
            else if (fill == null && columnInk == default)
                page.DrawRectangle(x, y, width, height, columnPen);
            else
                page.DrawPolyline([(x, y), (x + width, y), (x + width, y + height), (x, y + height)],
                    columnPen, true, fill, columnInk);

            if (!HasCylindricalColumnBody(column.Geometry)) return;
            // Revit overprints the two tangents of a round body. Element overrides apply to both
            // strokes, while category projection settings apply only to the outline.
            var (tangentPen, tangentInk, tangentDashes) = elementStyle == default
                ? tangentStroke : ResolveColumnStroke(tangentStyle.WithOverrides(elementStyle), 0.18);
            if (tangentDashes.Length > 0)
                page.SetDashPoints(LinePatterns.FitEndpointDashes(height * pointsPerMillimetre, tangentDashes));
            page.DrawLine(x, y, x, y + height, tangentPen, tangentInk);
            page.DrawLine(x + width, y, x + width, y + height, tangentPen, tangentInk);
            if (tangentDashes.Length > 0) page.ResetDash();
        }

        // A coarse schedule draws a steel column whose family takes its symbol from the project as one line, with the
        // pen of the Stick Symbols subcategory.
        bool DrawsAsStick(Element column) => schedule.DetailLevel == 1
            && CompactFamilyInstanceFacts.Get("fi:famSymbolicRepType", column, id => document.GetElement(id)) == 1
            && CompactFamilyInstanceFacts.Get("fi:famStructMaterialType", column, id => document.GetElement(id)) == 1;

        void DrawStick(Element column, ProjectionLineStyle style, double x, double lower, double upper)
        {
            if (schedule.HiddenCategories?.Contains(stickCategory) == true) return;
            var elementStyle = schedule.ElementProjections?.GetValueOrDefault(column.Id) ?? default;
            var (width, ink, dashes) = ResolveColumnStroke(style.WithOverrides(elementStyle));
            if (dashes.Length > 0)
                page.SetDashPoints(LinePatterns.FitEndpointDashes((upper - lower) * 72 / 25.4, dashes));
            page.DrawLine(x, lower, x, upper, width, ink);
            if (dashes.Length > 0) page.ResetDash();
        }

        // The family draws lines of its own on the side the schedule looks at, along the model y axis, such as the
        // hidden web. A coarse schedule has no such lines.
        void DrawFamilyLines(Element column, double[] box, double centre, double origin, double lower, double upper)
        {
            if (schedule.DetailLevel < 2) return;
            var lines = (column.Geometry?.ViewFacingLines ?? [])
                .Where(line => line.Axis[1] > 1 - 1e-9
                    && (line.DetailCondition is not { } detail
                        || GRepParserV2.CompareSerializedInteger(schedule.DetailLevel, detail.Comparison, detail.Level))
                    && !(document.RawData.GraphicsStylePens?.TryGetValue(line.StyleId, out var style) == true
                        && schedule.HiddenCategories?.Contains(style.CategoryId) == true))
                .Select(line => (line.Start[0] * FeetToMillimetres, line.Start[2] * FeetToMillimetres,
                    line.End[0] * FeetToMillimetres, line.End[2] * FeetToMillimetres, line.StyleId))
                .ToList();
            if (lines.Count == 0) return;
            double middle = (box[0] + box[3]) / 2;
            PlanPrinter.DrawFixtureLines(page, document, lines, 1 / schedule.Scale, pen,
                model => centre + (model / FeetToMillimetres - middle) * scale,
                model => origin + model / FeetToMillimetres * scale,
                (box[0] * FeetToMillimetres, lower / scale * FeetToMillimetres,
                    box[3] * FeetToMillimetres, upper / scale * FeetToMillimetres));
        }

        void DrawTag(Element column, GraphicalColumnTag tag)
        {
            if (page.Owner.Font is not { } font
                || document.RawData.GraphicalColumnTagStyles?.GetValueOrDefault(tag.SymbolId) is not { FontPoints: > 0 } style
                || document.GetElement(column.TypeId)?.Name is not { Length: > 0 } name) return;
            // A graphical schedule uses the horizontal X axis and the vertical model Z axis.
            // The tag's saved head already includes the offset of its segment in the complete schedule.
            double x = originX + tag.X * scale, y = originY + tag.Z * scale;
            var label = style.Label;
            var position = PlanPrinter.AnnotationLabelLayout(font, label, style.FontPoints, 0, 0);
            string text = label.Prefix + name + label.Suffix;
            double along = position.X;
            var alignment = position.Alignment;
            // Revit centres a text of regular Arial by its width in the system layout, with a half-pixel inset, as it
            // does a title block label.
            if (alignment == PdfTextAlignment.Center && OperatingSystem.IsWindows()
                && string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
                && document.RawData.RegularArialSymbolLabelStyles?.Contains(label.AttrId) == true
                && WindowsArialLayout.TryMeasure(text, position.Size, out double layoutWidth, out _, true))
            {
                along -= layoutWidth / 2 + WindowsArialLayout.HalfPixelMillimetres;
                alignment = PdfTextAlignment.Left;
            }
            if (tag.Vertical)
                page.DrawTextRotated(text, x - position.Baseline, y + along, position.Size, 90, alignment);
            else
                page.DrawText(text, x + along, y + position.Baseline, position.Size, alignment);
        }

        (double Size, bool Bold, PdfTrueTypeFont? Named) ResolveFont(GraphicalColumnSchedule.TextStyle style)
        {
            var named = document.GetElement(style.FontId) is { RootClassName: "FontElem", Name: { Length: > 0 } name }
                ? page.Owner.FindNamedFont(name, style.Bold, style.Italic) : null;
            var font = named ?? (style.Bold ? page.Owner.BoldFont : null) ?? page.Owner.Font;
            if (named == null)
            {
                double factor = font is { CapHeight: > 0 } ? (double)font.UnitsPerEm / font.CapHeight : 1 / 0.7;
                return (style.CapHeight * FeetToMillimetres * factor, style.Bold, null);
            }

            var regular = document.GetElement(style.FontId) is { Name: { Length: > 0 } regularName }
                ? page.Owner.FindNamedFont(regularName) : null;
            var sizing = regular is { CapHeight: > 0 } ? regular : named;
            double capMillimetres = style.CapHeight * FeetToMillimetres;
            return (sizing.CapHeight > 0 ? NamedFontSize(capMillimetres, sizing.UnitsPerEm, sizing.CapHeight)
                : capMillimetres / 0.7, style.Bold, named);
        }

        double? TitleAscent((double Size, bool Bold, PdfTrueTypeFont? Named) font) =>
            font.Named != null && document.GetElement(schedule.TitleText.FontId)?.Name is { Length: > 0 } face
            && WindowsArialLayout.TryMeasureAscent(face, schedule.TitleText.Bold, schedule.TitleText.Italic, font.Size,
                out double ascent) ? ascent : null;

        // The reference sets a label in a box one inset off its rule: a label under the rule hangs from it by
        // the ascent of its font, a label above the rule stands off it by the descent.
        double Hanging((double Size, bool Bold, PdfTrueTypeFont? Named) font, double capMillimetres) =>
            font.Named is { } named
                ? inset + LabelExtent(font.Size, named.UnitsPerEm, named.Ascent, named.LineGap)
                : levelGap + capMillimetres;

        double Standing((double Size, bool Bold, PdfTrueTypeFont? Named) font) =>
            font.Named is { } named
                ? inset + LabelExtent(font.Size, named.UnitsPerEm, named.Descent, named.LineGap)
                : levelGap;

        void Write(string? text, double x, double baseline, (double Size, bool Bold, PdfTrueTypeFont? Named) font,
            PdfTextAlignment alignment = PdfTextAlignment.Left)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (font.Named != null)
                page.DrawTextRotated(text, x, baseline, font.Size, 0, alignment, 0, null, font.Named);
            else if (page.Owner.Font != null || text.All(character => character is >= ' ' and <= '~'))
                page.DrawStyledText(text, x, baseline, font.Size, alignment, 0, font.Bold);
        }

        string? FormatLength(double feet) => document.RawData.SerializedFormatSettings is { } formatting
            ? CompactValueFormatter.Format(feet, ProjectLengthUnits.LengthSpecName, formatting) : null;

        string? Location(GraphicalColumnSchedule.Position position, Element[] columns)
        {
            var saved = columns.Select(column => column.LookupParameter(BuiltInParameter.COLUMN_LOCATION_MARK)?.Value as string)
                .FirstOrDefault(text => !string.IsNullOrEmpty(text));
            if (saved != null) return saved;
            string? first = GridLabel(position.Grid1Id, position.Offset1);
            string? second = GridLabel(position.Grid0Id, position.Offset0);
            if (first == null || second == null) return first ?? second;
            // At an intersection with a lettered and a numbered datum, the lettered datum leads the mark.
            return char.IsDigit(first[0]) && char.IsLetter(second[0]) ? second + "-" + first : first + "-" + second;
        }

        string? GridLabel(int id, double offset)
        {
            string? name = document.GetElement(id)?.Name;
            if (string.IsNullOrEmpty(name)) return null;
            return Math.Abs(offset) > 1e-8 && FormatLength(offset) is { } value ? name + "(" + value + ")" : name;
        }
    }

    private static bool HasCylindricalColumnBody(GeometryData? geometry)
    {
        // Placed round symbols already carry their outline; Revit emits tangents for the
        // element's own cylindrical geometry.
        if (geometry is not { BoundingBox: { Length: >= 6 } bounds, Faces: { Count: > 0 } faces }
            || geometry.Instances is { Count: > 0 }) return false;
        foreach (var face in faces)
        {
            if (PlanPrinter.ReadVerticalCylinder(face) is not { } cylinder
                || face.OuterVertices is not { Count: >= 3 } vertices
                || vertices.Any(vertex => vertex.Length != 3 || !double.IsFinite(vertex[2]))) continue;

            // A fillet on a steel or rectangular profile does not span the section's bounds.
            if (Matches(cylinder.X - cylinder.Radius, bounds[0]) && Matches(cylinder.X + cylinder.Radius, bounds[3])
                && Matches(cylinder.Y - cylinder.Radius, bounds[1]) && Matches(cylinder.Y + cylinder.Radius, bounds[4])
                && Matches(vertices.Min(vertex => vertex[2]), bounds[2]) && Matches(vertices.Max(vertex => vertex[2]), bounds[5]))
                return true;
        }
        return false;

        static bool Matches(double left, double right) => Math.Abs(left - right) <= 1e-8;
    }
}
