using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record PlanGrid(int TypeId, string Name, double Radius,
        (double X, double Y) Start, (double X, double Y) End,
        bool StartBubble, bool EndBubble, TfBlockDeserializer.DatumLeader? StartLeader,
        TfBlockDeserializer.DatumLeader? EndLeader, PlanGridGap? Gap = null);

    /// <summary>The two end segments of a grid whose type has no center segment: the line is drawn from its start to
    /// <see cref="StartPieceEnd"/> and from <see cref="EndPieceStart"/> to its end.</summary>
    internal sealed record PlanGridGap((double X, double Y) StartPieceEnd, (double X, double Y) EndPieceStart);

    /// <summary>The value of a grid type's Center Segment parameter that leaves only the end segments.</summary>
    internal const int GridCenterSegmentNone = 1;

    internal static List<PlanGrid>? CollectPlanGrids(RvtDocument document, Element view, ViewCropFrame crop, double scale)
    {
        var extents = document.RawData.DatumExtents?.GetValueOrDefault(view.Id);
        bool defaultMechanicalExtents = crop.Active && extents == null && IsCoarseMechanical(view);
        bool emptyPlanMap = extents is { EmptyPlanMap: true };
        if (crop.Right is not [1, 0, 0] || crop.Up is not [0, 1, 0]
            || !defaultMechanicalExtents && extents is not { Normal: [0, 0, -1] })
            return null;
        var box = SheetComposer.CropContentRect(crop);
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        if (document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id)
                ?.Contains((int)BuiltInCategory.OST_Grids) == true)
            return [];
        var grids = new List<PlanGrid>();
        // The end segment length of the grid type sets the margin only when the view crops annotations as well.
        bool fixedMargin = emptyPlanMap || view.ViewAnnotationCropActive == false || defaultMechanicalExtents;
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Grids || hidden?.Contains(element.Id) == true
                || element.Location is not { CurveType: "Line", StartPoint.Length: >= 2, EndPoint.Length: >= 2 } line)
                continue;
            double x0 = line.StartPoint[0] * FeetToMillimetres, y0 = line.StartPoint[1] * FeetToMillimetres;
            double x1 = line.EndPoint[0] * FeetToMillimetres, y1 = line.EndPoint[1] * FeetToMillimetres;
            var modelStart = (X: x0, Y: y0);
            var modelEnd = (X: x1, Y: y1);
            if (crop.Active && !ElevationPrinter.ClipSegment(x0, y0, x1, y1, box.X0, box.Y0, box.X1, box.Y1,
                    out _, out _, out _, out _)) continue;
            var extent = extents?.Datums.GetValueOrDefault(element.Id);
            byte flags = extent?.Overrides ?? 0;
            // shortcut: use the fallback plan drawing until per-view 2D endpoints are supported.
            if ((flags & 0xF0) != 0 || (flags & 3) == 3 || ((flags >> 2) & 3) == 3
                || document.RawData.DatumHeads?.GetValueOrDefault(element.TypeId) is not
                    { BubbleAtEnd1: bool endBubble, BubbleAtEnd2: bool startBubble } head
                || crop.Active && !fixedMargin && head.EndSegmentLength is not (> 0 and < 1)
                || ElevationPrinter.CircleHeadRadius(document, head.SymbolId, "M_Grid Head - Circle") is not double radius)
                return null;

            // For model extents, Revit's fixed paper margin is independent of the annotation crop.
            if (crop.Active)
            {
                double margin = (fixedMargin
                    ? ElevationPrinter.ModelCropDatumMarginFeetOnPaper : head.EndSegmentLength.GetValueOrDefault())
                    * FeetToMillimetres * scale;
                if (!ElevationPrinter.ClipSegment(x0, y0, x1, y1, box.X0 - margin, box.Y0 - margin,
                        box.X1 + margin, box.Y1 + margin, out x0, out y0, out x1, out y1)) continue;
            }
            PlanGridGap? gap = null;
            // A grid that the crop trims is not cut: no sample shows where Revit measures its end segments from, so
            // it prints as one line, as it did before.
            bool whole = Math.Abs(x0 - modelStart.X) < 1e-6 && Math.Abs(y0 - modelStart.Y) < 1e-6
                && Math.Abs(x1 - modelEnd.X) < 1e-6 && Math.Abs(y1 - modelEnd.Y) < 1e-6;
            if (head.CenterSegmentStyle == GridCenterSegmentNone && whole)
            {
                // The view keeps the end segment lengths in model feet, the end one first; -1 leaves the type's
                // paper length.
                double typeLength = head.EndSegmentLength.GetValueOrDefault() * FeetToMillimetres * scale;
                double fromEnd = extent?.EndSegmentLengths is { First: >= 0 } lengths
                    ? lengths.First * FeetToMillimetres : typeLength;
                double fromStart = extent?.EndSegmentLengths is { Second: >= 0 } other
                    ? other.Second * FeetToMillimetres : typeLength;
                gap = GapBetweenEndSegments(modelStart, modelEnd, fromStart, fromEnd);
            }
            grids.Add(new PlanGrid(element.TypeId, element.Name ?? "", radius, (x0, y0), (x1, y1),
                BubbleVisible((flags >> 2) & 3, startBubble), BubbleVisible(flags & 3, endBubble),
                extent?.BubbleLeader, extent?.FreeEndLeader, gap));
        }
        return grids;

        static bool BubbleVisible(int flag, bool visible) => flag == 0 ? visible : flag == 1;
    }

    /// <summary>Where the end segments of a grid without a center segment stop. Null, so that the whole line shows,
    /// when a length is zero, negative or not a number, and when the end segments meet.</summary>
    internal static PlanGridGap? GapBetweenEndSegments((double X, double Y) start, (double X, double Y) end,
        double fromStart, double fromEnd)
    {
        double dx = end.X - start.X, dy = end.Y - start.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (!(fromStart > 0) || !(fromEnd > 0) || !(length > 0) || fromStart + fromEnd >= length) return null;
        double along = fromStart / length, back = fromEnd / length;
        return new PlanGridGap((start.X + dx * along, start.Y + dy * along), (end.X - dx * back, end.Y - dy * back));
    }

    internal static void DrawPlanGrids(PdfPage page, RvtDocument document, List<PlanGrid> grids,
        PlanContent content, double scale, double originX, double originY)
    {
        const double ptToMm = 25.4 / 72;
        double ToX(double x) => (x - content.MinX) / scale + originX;
        double ToY(double y) => (y - content.MinY) / scale + originY;
        foreach (var grid in grids)
        {
            double dx = grid.End.X - grid.Start.X, dy = grid.End.Y - grid.Start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0)) continue;
            dx /= length;
            dy /= length;
            int symbolId = document.RawData.DatumHeads?.GetValueOrDefault(grid.TypeId)?.SymbolId ?? 0;
            var start = DrawEnd(grid.Start, -1, grid.StartBubble, grid.StartLeader);
            var end = DrawEnd(grid.End, 1, grid.EndBubble, grid.EndLeader);
            var pattern = document.RawData.GridCenterCategories?.GetValueOrDefault(grid.TypeId) is int category
                && LinePatterns.TryGetDashes(document, category, out var dashes)
                ? dashes.Select(pt => pt * ptToMm).ToArray() : [];
            if (grid.Gap is { } gap)
            {
                ElevationPrinter.DrawDatumDashes(page, start.X, start.Y,
                    ToX(gap.StartPieceEnd.X), ToY(gap.StartPieceEnd.Y), pattern);
                ElevationPrinter.DrawDatumDashes(page, ToX(gap.EndPieceStart.X), ToY(gap.EndPieceStart.Y),
                    end.X, end.Y, pattern);
            }
            else ElevationPrinter.DrawDatumDashes(page, start.X, start.Y, end.X, end.Y, pattern);

            (double X, double Y) DrawEnd((double X, double Y) point, int side, bool show,
                TfBlockDeserializer.DatumLeader? leader)
            {
                var endOfLine = (X: ToX(point.X), Y: ToY(point.Y));
                if (!show) return endOfLine;
                var anchor = endOfLine;
                if (leader != null)
                {
                    endOfLine = (ToX(leader.End[0] * FeetToMillimetres), ToY(leader.End[1] * FeetToMillimetres));
                    anchor = (ToX(leader.Anchor[0] * FeetToMillimetres), ToY(leader.Anchor[1] * FeetToMillimetres));
                    double x = ToX(leader.Elbow[0] * FeetToMillimetres), y = ToY(leader.Elbow[1] * FeetToMillimetres);
                    page.DrawLine(endOfLine.X, endOfLine.Y, x, y, 0.1);
                    page.DrawLine(x, y, anchor.X, anchor.Y, 0.1);
                }
                double cx = anchor.X + side * dx * grid.Radius, cy = anchor.Y + side * dy * grid.Radius;
                page.DrawPolyline(ElevationPrinter.DatumCircle(cx, cy, grid.Radius, 25), 0.1, true);
                ElevationPrinter.DrawGridLabel(page, document, symbolId, grid.Name, cx, cy);
                return endOfLine;
            }
        }
    }
}
