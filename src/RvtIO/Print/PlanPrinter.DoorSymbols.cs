using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static int? ViewDetail(RvtDocument document, int viewId) =>
        document.GetElement(viewId)?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value as int?;

    private static double? PlanCutHeight(RvtDocument document, int viewId)
    {
        if (document.RawData.PlanViewRanges?.GetValueOrDefault(viewId) is not
                ({ Length: > 0 } offsets, { Length: > 0 } levels)
            || document.GetElement(levels[0])?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is not double level)
            return null;
        double cut = level + offsets[0];
        return double.IsFinite(cut) ? cut : null;
    }

    internal static DoorPlanSymbol? SelectDoorPlanSymbol(
        IReadOnlyList<DoorPlanSymbol> symbols, double[] matrix, double worldCut, double[]? bounds,
        bool allowProjection = false, int? detailLevel = null)
    {
        symbols = symbols.Where(symbol => symbol.DetailLevel is not int level || level == detailLevel).ToArray();
        if (matrix.Length != 12 || !matrix.All(double.IsFinite) || !double.IsFinite(worldCut)) return null;
        const double tolerance = 1e-9;
        if (Math.Abs(matrix[6]) > tolerance || Math.Abs(matrix[7]) > tolerance
            || Math.Abs(matrix[8] - 1) > tolerance
            || Math.Abs(matrix[0] * matrix[0] + matrix[3] * matrix[3] - 1) > tolerance
            || Math.Abs(matrix[1] * matrix[1] + matrix[4] * matrix[4] - 1) > tolerance
            || Math.Abs(matrix[0] * matrix[1] + matrix[3] * matrix[4]) > tolerance)
            return null;

        if (allowProjection && bounds is { Length: 6 } && bounds[5] < worldCut)
            return symbols is [{ CutRange: null } projection] && projection.Curves.Any(curve => curve.R > 0)
                ? projection : null;

        double localCut = worldCut - matrix[11];
        DoorPlanSymbol? found = null;
        foreach (var symbol in symbols)
        {
            bool matches = symbol.CutRange is { } range
                ? localCut >= range.Lo && localCut <= range.Hi
                : bounds is { Length: 6 } && worldCut >= bounds[2] && worldCut <= bounds[5];
            if (!matches) continue;
            if (found != null) return null;
            found = symbol;
        }
        return found;
    }

    /// <summary>The symbol without the curves whose line style belongs to a category the view hides.</summary>
    private static DoorPlanSymbol VisibleCurves(RvtDocument document, DoorPlanSymbol symbol,
        IReadOnlySet<int>? hiddenCategories)
    {
        if (hiddenCategories is not { Count: > 0 } || symbol.StyleIds is not { } styleIds
            || document.RawData.GraphicsStylePens is not { } styles) return symbol;
        var shown = Enumerable.Range(0, styleIds.Count).Where(i =>
            !styles.TryGetValue(styleIds[i], out var style) || !hiddenCategories.Contains(style.CategoryId)).ToArray();
        return shown.Length == styleIds.Count ? symbol : symbol with
        {
            Curves = shown.Select(i => symbol.Curves[i]).ToArray(), StyleIds = shown.Select(i => styleIds[i]).ToArray(),
        };
    }

    private static List<List<(double X, double Y)>>? CollectDoorFrameCuts(RvtDocument document, Element door,
        double cutHeight, IReadOnlySet<int>? hiddenCategories)
    {
        const int frameCategory = (int)BuiltInCategory.OST_DoorsFrameMullionProjection;
        if (hiddenCategories?.Contains(frameCategory) == true
            || door.Geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0 } geometry
            || document.RawData.GraphicsStylePens is not { } styles) return null;

        var result = new List<List<(double X, double Y)>>();
        double[] plane = [0, 0, cutHeight * FeetToMillimetres];
        foreach (var solid in geometry.BrepSolids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Count == 0
                || solid.FaceIndices.Any(index => (uint)index >= geometry.Faces.Count)) continue;
            var faces = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
            if (faces.Any(face => face.ExcludedFromTopPlan || !face.PlaneSurface
                    || !styles.TryGetValue(face.GeometryStyle, out var style) || style.CategoryId != frameCategory))
                continue;
            if (ElevationPrinter.ClosedSectionWithOpenings(faces, plane, WallCutNormal, WallCutRight, WallCutUp)
                is { } cuts)
                result.AddRange(cuts);
        }
        return result.Count > 0 ? result : null;
    }

    internal static void DrawDoorPlanSymbol(PdfPage page, DoorPlanSymbol symbol, double[] matrix, double scale,
        Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clip,
        double pen = 0.18, RvtDocument? document = null, bool halftone = false)
    {
        (double X, double Y) Direction(double[] vector) =>
            (matrix[0] * vector[0] + matrix[1] * vector[1] + matrix[2] * vector[2],
             matrix[3] * vector[0] + matrix[4] * vector[1] + matrix[5] * vector[2]);
        for (int i = 0; i < symbol.Curves.Count; i++)
        {
            var curve = symbol.Curves[i];
            // Each curve prints in its own saved line style: a swing is drawn thinner than the cut leaf.
            double width = pen;
            var color = halftone ? ElevationPrinter.EngineeringHalftone(0) : new PdfColor(0, 0, 0);
            double[]? dashes = null;
            if (symbol.StyleIds is { } styleIds
                && document?.RawData.GraphicsStylePens?.TryGetValue(styleIds[i], out var style) == true)
            {
                color = halftone ? ElevationPrinter.EngineeringHalftone(style.Color)
                    : new PdfColor((style.Color & 255) / 255d, ((style.Color >> 8) & 255) / 255d,
                        ((style.Color >> 16) & 255) / 255d);
                if (document.RawData.PenWidthTable is { } widths
                    && PenWidths.TryPenWidth(widths, style.PenNumber, (int)Math.Round(scale), out double savedWidth))
                    width = savedWidth;
                if (LinePatterns.TryGetPatternDashes(document, style.LinePatternId, out var savedDashes))
                    dashes = savedDashes;
            }
            var c = Direction(curve.C);
            var x = Direction(curve.X);
            double cx = (c.X + matrix[9]) * FeetToMillimetres;
            double cy = (c.Y + matrix[10]) * FeetToMillimetres;
            if (curve.R > 0)
            {
                var y = Direction(curve.Y);
                double orientation = Math.Sign(x.X * y.Y - x.Y * y.X);
                double angle = Math.Atan2(x.Y, x.X);
                if (dashes != null) FitDashes(curve.R * Math.Abs(curve.T1 - curve.T0) * FeetToMillimetres);
                page.DrawArc(toX(cx), toY(cy), curve.R * FeetToMillimetres / scale,
                    (angle + orientation * curve.T0) * 180 / Math.PI,
                    (angle + orientation * curve.T1) * 180 / Math.PI, width, color);
                if (dashes != null) page.ResetDash();
                continue;
            }

            double x0 = cx + curve.T0 * x.X * FeetToMillimetres;
            double y0 = cy + curve.T0 * x.Y * FeetToMillimetres;
            double x1 = cx + curve.T1 * x.X * FeetToMillimetres;
            double y1 = cy + curve.T1 * x.Y * FeetToMillimetres;
            if (clip is { } bounds && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                bounds.X0, bounds.Y0, bounds.X1, bounds.Y1, out x0, out y0, out x1, out y1))
                continue;
            if (dashes != null) FitDashes(double.Hypot(x1 - x0, y1 - y0));
            page.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), width, color);
            if (dashes != null) page.ResetDash();

            void FitDashes(double modelMillimetres) =>
                page.SetDashPoints(LinePatterns.FitEndpointDashes(modelMillimetres / scale * 72 / 25.4, dashes!));
        }
    }
}
