using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static bool IsCoarseMechanical(Element? view) =>
        view?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 4
        && view.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value is 1;

    internal static void DrawElectricalPlanPipes(PdfPage page, RvtDocument document, Element view, ViewCropFrame crop,
        int levelId, double scale, double originX, double originY, PlanContent content)
    {
        if (!IsElectrical(view) || view.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value is not 2
            || crop is not { Right: [1, 0, 0], Up: [0, 1, 0] }
            || GetPlanRange(document, levelId, view.Id) is not { } range) return;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        int denominator = (int)Math.Round(scale);
        var pipes = ElevationPrinter.CollectElectricalPipes(document, crop.Right, crop.Up, [0, 0, -1],
            -range.Top * FeetToMillimetres, -range.Bottom * FeetToMillimetres, denominator, hidden, hiddenCategories, plan: true);
        var clip = crop.Active ? SheetComposer.CropContentRect(crop) : ((double X0, double Y0, double X1, double Y1)?)null;
        foreach (var edge in pipes.Edges)
        {
            if (!PenWidths.TryGetStyle(document, edge.CategoryId, false, out int pen, out int rgb)
                || document.RawData.PenWidthTable is not { } table) continue;
            if (document.RawData.GraphicsStylePens?.GetValueOrDefault(edge.ViewLineStyleId) is { GStyleType: 1 } style)
                (pen, rgb) = (style.PenNumber, style.Color);
            if (!PenWidths.TryPenWidth(table, pen, denominator, out double width)) continue;
            var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
            double x0 = edge.X1, y0 = edge.Y1, x1 = edge.X2, y1 = edge.Y2;
            if (clip is { } box && !ElevationPrinter.ClipSegment(x0, y0, x1, y1, box.X0, box.Y0, box.X1, box.Y1,
                out x0, out y0, out x1, out y1)) continue;
            page.DrawLine(X(x0), Y(y0), X(x1), Y(y1), width, color);
        }

        double X(double x) => (x - content.MinX) / scale + originX;
        double Y(double y) => (y - content.MinY) / scale + originY;
    }

    /// <summary>A Medium electrical plan shows each cable tray and cable tray fitting of its view range as the outline,
    /// seen from above, of the body it has at that detail level.</summary>
    internal static void DrawElectricalPlanTrays(PdfPage page, RvtDocument document, Element view, ViewCropFrame crop,
        int levelId, double scale, double originX, double originY, PlanContent content)
    {
        if (!IsElectrical(view) || view.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value is not 2
            || crop is not { Right: [1, 0, 0], Up: [0, 1, 0] }
            || document.RawData.PenWidthTable is not { } table
            || GetPlanRange(document, levelId, view.Id) is not { } range) return;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        var clip = crop.Active ? SheetComposer.CropContentRect(crop) : ((double X0, double Y0, double X1, double Y1)?)null;
        int denominator = (int)Math.Round(scale);
        foreach (var element in document.Elements)
        {
            if (element.CategoryId is not ((int)BuiltInCategory.OST_CableTray
                    or (int)BuiltInCategory.OST_CableTrayFitting) || element.OwnerViewId is > 0
                || element.NativeIsSymbol == true || element.IsDiscovered || element.RootClassIs("FamilySymbol")
                || hidden?.Contains(element.Id) == true || hiddenCategories?.Contains(element.CategoryId.Value) == true
                || element.BoundingBox is not { Length: 6 } bounds || bounds[5] < range.Bottom || bounds[2] > range.Top
                || element.Geometry is not { UnresolvedSymbol: false, PlacedSymbolBox: false } fine
                // A nested part with no solids at Medium marks that body unresolved, though nothing is missing from it.
                || (element.MediumGeometry ?? fine) is not { Faces.Count: > 0 } body
                || !PenWidths.TryGetStyle(document, element.CategoryId.Value, false, out int pen, out int rgb)
                || !PenWidths.TryPenWidth(table, pen, denominator, out double width)) continue;
            var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
            var rings = FurnitureFaces(body.Faces.Where(face => !face.ExcludedFromTopPlan))
                .Select(face => face.Outer).ToList();
            foreach (var edge in ElevationPrinter.OutlineJoinedRings(rings, element.CategoryId.Value,
                coverOppositeEdges: true))
            {
                double x0 = edge.X1, y0 = edge.Y1, x1 = edge.X2, y1 = edge.Y2;
                if (clip is { } box && !ElevationPrinter.ClipSegment(x0, y0, x1, y1, box.X0, box.Y0, box.X1, box.Y1,
                    out x0, out y0, out x1, out y1)) continue;
                page.DrawLine(X(x0), Y(y0), X(x1), Y(y1), width, color);
            }
        }

        double X(double x) => (x - content.MinX) / scale + originX;
        double Y(double y) => (y - content.MinY) / scale + originY;
    }

    internal static void DrawMechanicalPlan(PdfPage page, RvtDocument document, Element view, ViewCropFrame crop,
        int levelId, double scale, double originX, double originY, PlanContent content)
    {
        if (!IsCoarseMechanical(view) || crop is not { Right: [1, 0, 0], Up: [0, 1, 0] }
            || GetPlanRange(document, levelId, view.Id) is not { } range)
            return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        var box = SheetComposer.CropContentRect(crop);
        double X(double x) => (x - content.MinX) / scale + originX;
        double Y(double y) => (y - content.MinY) / scale + originY;
        (double X, double Y) OnPaper((double X, double Y) point) => (X(point.X), Y(point.Y));

        bool Visible(Element e) => e.OwnerViewId is not > 0 && e.NativeIsSymbol != true
            && !e.IsDiscovered && !e.RootClassIs("FamilySymbol") && hidden?.Contains(e.Id) != true
            && e.CategoryId is int category && hiddenCategories?.Contains(category) != true;
        var elements = document.Elements.Where(e => Visible(e) && e.CategoryId is int category
            && (e.MechanicalPlanStrokes is { Count: > 0 }
                || e.MechanicalPlanPipeElbow != null
                || category is (int)BuiltInCategory.OST_MechanicalEquipment or (int)BuiltInCategory.OST_DuctTerminal)
            && e.BoundingBox is { Length: 6 } bounds && bounds[5] >= range.Bottom && bounds[2] <= range.Top
            && bounds[0] * FeetToMillimetres <= box.X1 && bounds[3] * FeetToMillimetres >= box.X0
            && bounds[1] * FeetToMillimetres <= box.Y1 && bounds[4] * FeetToMillimetres >= box.Y0).ToList();
        var pipeStrokes = CollectPipeElbowStrokes(document, elements, Visible, scale, range.Bottom, range.Top);

        foreach (var element in elements.OrderBy(e => e.BoundingBox![5]))
        {
            int category = element.CategoryId!.Value;
            if ((pipeStrokes.GetValueOrDefault(element.Id) ?? element.MechanicalPlanStrokes) is { } strokes)
            {
                if (element.MechanicalPlanTap is { } tap
                    && document.GetElement(tap.HostId) is { } host && Visible(host)
                    && document.GetElement(tap.BranchId) is { } branch && Visible(branch))
                    strokes = tap.Strokes;
                foreach (var group in strokes.GroupBy(stroke => stroke.StyleId))
                {
                    var (width, color) = Pen(category, group.Key);
                    foreach (var stroke in group)
                    {
                        var start = stroke.Start;
                        var end = stroke.End;
                        if (start[2] > end[2]) (start, end) = (end, start);
                        if (end[2] < range.Bottom || start[2] > range.Top) continue;
                        double dz = end[2] - start[2];
                        double low = start[2] < range.Bottom ? (range.Bottom - start[2]) / dz : 0;
                        double high = end[2] > range.Top ? (range.Top - start[2]) / dz : 1;
                        double dx = end[0] - start[0], dy = end[1] - start[1];
                        Draw((start[0] + dx * low) * FeetToMillimetres, (start[1] + dy * low) * FeetToMillimetres,
                            (start[0] + dx * high) * FeetToMillimetres, (start[1] + dy * high) * FeetToMillimetres, width, color);
                    }
                }
                // A duct seen end on has no line in the plan: it shows its rise or drop symbol instead.
                if (category == (int)BuiltInCategory.OST_DuctCurves && strokes is [var riser]
                    && Math.Abs(riser.End[0] - riser.Start[0]) + Math.Abs(riser.End[1] - riser.Start[1]) <= 1e-9)
                    DrawRiseDrop(element, Math.Min(riser.Start[2], riser.End[2]), Math.Max(riser.Start[2], riser.End[2]));
                continue;
            }

            if (element.Geometry is not { Faces.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false } geometry)
                continue;
            if (element.BoundingBox![2] < range.Bottom || element.BoundingBox[5] > range.Top) continue;
            var rings = FurnitureFaces(geometry.Faces.Where(face => !face.ExcludedFromTopPlan))
                .Select(face => face.Outer).ToList();
            if (rings.Count == 0) continue;
            // The projected body hides lower geometry even where it has no assigned material.
            double fill = category == (int)BuiltInCategory.OST_MechanicalEquipment
                && document.RawData.OpaquePlanViews?.Contains(view.Id) != true ? 192d / 255 : 1;
            page.FillPolygonUnion(rings.Select(ring => ring.Select(OnPaper).ToArray()), fill);
            var (pen, ink) = Pen(category, -1);
            foreach (var edge in ElevationPrinter.OutlineJoinedRings(rings, category, coverOppositeEdges: true))
                Draw(edge.X1, edge.Y1, edge.X2, edge.Y2, pen, ink);
        }

        // The outline of the top of the duct and the diagonals its system type names, in the style of the rise and drop
        // symbol where the cut plane passes through the duct and of the drop symbol where it does not.
        void DrawRiseDrop(Element duct, double low, double high)
        {
            if (high < range.Bottom || low > range.Top) return;
            int symbolCategory = low < range.Cut && high > range.Cut
                ? (int)BuiltInCategory.OST_DuctCurvesRiseDrop : (int)BuiltInCategory.OST_DuctCurvesDrop;
            if (hiddenCategories?.Contains(symbolCategory) == true
                || duct.Geometry?.Faces.Where(face => face is
                        { PlaneSurface: true, OuterVertices.Count: 4, InnerLoops: not { Count: > 0 },
                            InnerVertices: not { Count: > 0 } }
                        && face.Normal[2] > 1 - 1e-7).Take(2).ToArray() is not [var top])
                return;
            var corners = top.OuterVertices!.Select(point => (X: point[0] * FeetToMillimetres,
                Y: point[1] * FeetToMillimetres)).ToArray();
            double left = corners.Min(point => point.X), right = corners.Max(point => point.X);
            double bottom = corners.Min(point => point.Y), upper = corners.Max(point => point.Y);
            // shortcut: a duct turned in plan is left without a symbol until the corners its diagonals join are known.
            if (!(right - left > 1e-6 && upper - bottom > 1e-6)
                || !HasCorner(left, bottom) || !HasCorner(left, upper) || !HasCorner(right, bottom) || !HasCorner(right, upper))
                return;
            var style = document.RawData.GraphicsStylePens?.FirstOrDefault(entry => entry.Value is
                { OwnerId: -1, GStyleType: 1 } && entry.Value.CategoryId == symbolCategory);
            var (width, ink) = Pen(symbolCategory, style?.Key ?? 0);
            double[]? dashes = style is { } found && LinePatterns.TryGetPatternDashes(document, found.Value.LinePatternId,
                out var pattern) ? pattern : null;
            Draw(left, bottom, right, bottom, width, ink, dashes);
            Draw(right, bottom, right, upper, width, ink, dashes);
            Draw(right, upper, left, upper, width, ink, dashes);
            Draw(left, upper, left, bottom, width, ink, dashes);
            var (slash, backslash) = ElevationPrinter.RiseDropDiagonals(document, duct, tray: false);
            if (slash) Draw(left, bottom, right, upper, width, ink, dashes);
            if (backslash) Draw(right, bottom, left, upper, width, ink, dashes);

            bool HasCorner(double x, double y) =>
                corners.Any(point => Math.Abs(point.X - x) <= 1e-6 && Math.Abs(point.Y - y) <= 1e-6);
        }

        void Draw(double x0, double y0, double x1, double y1, double width, PdfColor ink, double[]? dashes = null)
        {
            if (!(Math.Abs(x1 - x0) + Math.Abs(y1 - y0) > 1e-6
                && ElevationPrinter.ClipSegment(x0, y0, x1, y1, box.X0, box.Y0, box.X1, box.Y1,
                    out x0, out y0, out x1, out y1)))
                return;
            if (dashes != null)
                page.SetDashPoints(LinePatterns.FitEndpointDashes(double.Hypot(x1 - x0, y1 - y0) / scale * 72 / 25.4, dashes));
            page.DrawLine(X(x0), Y(y0), X(x1), Y(y1), width, ink);
            if (dashes != null) page.ResetDash();
        }

        (double Width, PdfColor Color) Pen(int category, int styleId)
        {
            PenWidths.TryGetStyle(document, category, false, out int pen, out int rgb);
            if (document.RawData.GraphicsStylePens?.GetValueOrDefault(styleId) is { GStyleType: 1 } style)
                (pen, rgb) = (style.PenNumber, style.Color);
            double width = document.RawData.PenWidthTable is { } table
                && PenWidths.TryPenWidth(table, pen, (int)Math.Round(scale), out double saved) ? saved : 0.2;
            return (width, new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d));
        }
    }
}
