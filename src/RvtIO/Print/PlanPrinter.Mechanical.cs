using RvtIO.BuiltIns;
using RvtIO.Internal;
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

    /// <summary>The top of a duct seen end on in a Coarse mechanical plan, in millimetres: its outline, the height it
    /// is seen at, the category of its symbol and whether a shaded view gives it the face colour of an unpainted face.</summary>
    private readonly record struct RiseDropTop(double Left, double Bottom, double Right, double Upper, double Height,
        int Category, bool Unpainted);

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
        // A plan shaded with ambient light alone shows the top of a duct seen end on as an opaque face, which hides the
        // lines that pass beneath it. With hidden lines shown, the view draws their hidden parts in the line style of
        // Mechanical Settings, without the gaps those settings name.
        int hiddenLineMode = -1;
        bool ambientShaded = document.RawData.AmbientShadedPlans?.TryGetValue(view.Id, out hiddenLineMode) == true;
        int hiddenLineStyle = ambientShaded && hiddenLineMode is 1 or 2 ? ElevationPrinter.MepHiddenLineStyle(document) : 0;
        // Ducts take the face colour of a shaded view only when neither the face nor the category assigns a material.
        bool ductsUnpainted = document.RawData.GraphicsStyles?.Where(entry =>
                entry.Value.Category == (int)BuiltInCategory.OST_DuctCurves
                && document.RawData.GraphicsStylePens?.GetValueOrDefault(entry.Key) is { OwnerId: -1, GStyleType: 1 })
            .Select(entry => entry.Value.Material).ToArray() is { Length: > 0 } materials && materials.All(id => id == -1);
        var tops = new Dictionary<int, RiseDropTop>();
        if (ambientShaded)
            foreach (var element in elements)
                if (RiseDropSymbol(element) is { } top) tops[element.Id] = top;
        var hiddenParts = new List<(double X0, double Y0, double X1, double Y1)>();

        foreach (var element in elements.OrderBy(e => e.BoundingBox![5]))
        {
            int category = element.CategoryId!.Value;
            if (Strokes(element) is { } strokes)
            {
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
                        DrawStroke(element.Id,
                            ((start[0] + dx * low) * FeetToMillimetres, (start[1] + dy * low) * FeetToMillimetres,
                                start[2] + dz * low),
                            ((start[0] + dx * high) * FeetToMillimetres, (start[1] + dy * high) * FeetToMillimetres,
                                start[2] + dz * high),
                            width, color);
                    }
                }
                // A duct seen end on has no line in the plan: it shows its rise or drop symbol instead.
                if (RiseDropSymbol(element) is { } symbol) DrawRiseDrop(element, symbol);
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
                && document.RawData.OpaquePlanViews?.Contains(view.Id) != true
                    ? ambientShaded ? ElevationPrinter.UnpaintedAmbientGrey : 192d / 255
                    : 1;
            page.FillPolygonUnion(rings.Select(ring => ring.Select(OnPaper).ToArray()), fill);
            var (pen, ink) = Pen(category, -1);
            foreach (var edge in ElevationPrinter.OutlineJoinedRings(rings, category, coverOppositeEdges: true))
                Draw(edge.X1, edge.Y1, edge.X2, edge.Y2, pen, ink);
        }

        if (hiddenLineStyle > 0 && hiddenParts.Count > 0
            && document.RawData.GraphicsStylePens?.GetValueOrDefault(hiddenLineStyle) is { GStyleType: 1 } hiddenStyle)
        {
            var (width, ink) = Pen(hiddenStyle.CategoryId, hiddenLineStyle);
            double[]? dashes = LinePatterns.TryGetPatternDashes(document, hiddenStyle.LinePatternId, out var pattern)
                ? pattern : null;
            foreach (var part in hiddenParts)
                Draw(part.X0, part.Y0, part.X1, part.Y1, width, ink, dashes);
        }

        IReadOnlyList<StyledModelLine>? Strokes(Element element)
        {
            var strokes = pipeStrokes.GetValueOrDefault(element.Id) ?? element.MechanicalPlanStrokes;
            if (strokes != null && element.MechanicalPlanTap is { } tap
                && document.GetElement(tap.HostId) is { } host && Visible(host)
                && document.GetElement(tap.BranchId) is { } branch && Visible(branch))
                strokes = tap.Strokes;
            return strokes;
        }

        // The outline of the top of a duct seen end on, the heights the duct spans and the category of its symbol: rise
        // and drop where the cut plane passes through the duct and drop where it does not.
        RiseDropTop? RiseDropSymbol(Element duct)
        {
            if (duct.CategoryId != (int)BuiltInCategory.OST_DuctCurves || Strokes(duct) is not [var axis]
                || Math.Abs(axis.End[0] - axis.Start[0]) + Math.Abs(axis.End[1] - axis.Start[1]) > 1e-9)
                return null;
            double low = Math.Min(axis.Start[2], axis.End[2]), high = Math.Max(axis.Start[2], axis.End[2]);
            if (high < range.Bottom || low > range.Top) return null;
            int symbolCategory = low < range.Cut && high > range.Cut
                ? (int)BuiltInCategory.OST_DuctCurvesRiseDrop : (int)BuiltInCategory.OST_DuctCurvesDrop;
            if (hiddenCategories?.Contains(symbolCategory) == true
                || duct.Geometry?.Faces.Where(face => face is
                        { PlaneSurface: true, OuterVertices.Count: 4, InnerLoops: not { Count: > 0 },
                            InnerVertices: not { Count: > 0 } }
                        && face.Normal[2] > 1 - 1e-7).Take(2).ToArray() is not [var top])
                return null;
            var corners = top.OuterVertices!.Select(point => (X: point[0] * FeetToMillimetres,
                Y: point[1] * FeetToMillimetres)).ToArray();
            double left = corners.Min(point => point.X), right = corners.Max(point => point.X);
            double bottom = corners.Min(point => point.Y), upper = corners.Max(point => point.Y);
            // shortcut: a duct turned in plan is left without a symbol until the corners its diagonals join are known.
            if (!(right - left > 1e-6 && upper - bottom > 1e-6)
                || !HasCorner(left, bottom) || !HasCorner(left, upper) || !HasCorner(right, bottom) || !HasCorner(right, upper))
                return null;
            bool unpainted = ductsUnpainted && top.RenderStyleId is null or -1 && top.NestedRenderStyleId is null or -1
                && top.PolyMeshStyle <= 0;
            return new(left, bottom, right, upper, Math.Min(high, range.Top), symbolCategory, unpainted);

            bool HasCorner(double x, double y) =>
                corners.Any(point => Math.Abs(point.X - x) <= 1e-6 && Math.Abs(point.Y - y) <= 1e-6);
        }

        // The grey face of a shaded view, then the outline and the diagonals that the system type of the duct names, in
        // the style of the symbol's category.
        void DrawRiseDrop(Element duct, RiseDropTop top)
        {
            if (ambientShaded && top.Unpainted)
                page.FillPolygonUnion([new[] { (top.Left, top.Bottom), (top.Right, top.Bottom), (top.Right, top.Upper),
                    (top.Left, top.Upper) }.Select(OnPaper).ToArray()], ElevationPrinter.UnpaintedAmbientGrey);
            var style = document.RawData.GraphicsStylePens?.FirstOrDefault(entry => entry.Value is
                { OwnerId: -1, GStyleType: 1 } && entry.Value.CategoryId == top.Category);
            var (width, ink) = Pen(top.Category, style?.Key ?? 0);
            double[]? dashes = style is { } found && LinePatterns.TryGetPatternDashes(document, found.Value.LinePatternId,
                out var pattern) ? pattern : null;
            Draw(top.Left, top.Bottom, top.Right, top.Bottom, width, ink, dashes);
            Draw(top.Right, top.Bottom, top.Right, top.Upper, width, ink, dashes);
            Draw(top.Right, top.Upper, top.Left, top.Upper, width, ink, dashes);
            Draw(top.Left, top.Upper, top.Left, top.Bottom, width, ink, dashes);
            var (slash, backslash) = ElevationPrinter.RiseDropDiagonals(document, duct, tray: false);
            if (slash) Draw(top.Left, top.Bottom, top.Right, top.Upper, width, ink, dashes);
            if (backslash) Draw(top.Right, top.Bottom, top.Left, top.Upper, width, ink, dashes);
        }

        // A stroke drawn where no duct top above it covers it; the covered parts are kept for the hidden lines.
        void DrawStroke(int owner, (double X, double Y, double Z) a, (double X, double Y, double Z) b, double width,
            PdfColor ink)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
            var covered = new List<(double From, double To)>();
            if (length2 > 1e-12)
                foreach (var (id, top) in tops)
                {
                    if (id == owner || !ElevationPrinter.ClipSegment(a.X, a.Y, b.X, b.Y, top.Left, top.Bottom, top.Right,
                            top.Upper, out double x0, out double y0, out double x1, out double y1))
                        continue;
                    double t0 = ((x0 - a.X) * dx + (y0 - a.Y) * dy) / length2;
                    double t1 = ((x1 - a.X) * dx + (y1 - a.Y) * dy) / length2;
                    (double from, double to) = (Math.Min(t0, t1), Math.Max(t0, t1));
                    // Only the part of the stroke below the top is covered.
                    double dz = b.Z - a.Z;
                    if (Math.Abs(dz) < 1e-12)
                    {
                        if (a.Z >= top.Height - 1e-9) continue;
                    }
                    else
                    {
                        double level = (top.Height - 1e-9 - a.Z) / dz;
                        if (dz > 0) to = Math.Min(to, level);
                        else from = Math.Max(from, level);
                    }
                    if (to - from > 1e-9) covered.Add((from, to));
                }
            double at = 0;
            foreach (var (from, to) in covered.OrderBy(span => span.From))
            {
                if (from > at) Draw(a.X + dx * at, a.Y + dy * at, a.X + dx * from, a.Y + dy * from, width, ink);
                double end = Math.Max(at, to);
                if (end > Math.Max(at, from))
                    hiddenParts.Add((a.X + dx * Math.Max(at, from), a.Y + dy * Math.Max(at, from),
                        a.X + dx * end, a.Y + dy * end));
                at = end;
            }
            if (at < 1) Draw(a.X + dx * at, a.Y + dy * at, b.X, b.Y, width, ink);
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
