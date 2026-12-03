using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record FoundationProjection(List<List<(double X, double Y)>> Rings,
        (double X, double Y, double Radius)? Circle = null, int? SurfaceMaterialId = null);

    private static void GrowFoundationBounds(List<FoundationProjection>? foundations, Action<double, double> grow)
    {
        foreach (var foundation in foundations ?? [])
        {
            foreach (var ring in foundation.Rings)
                foreach (var point in ring) grow(point.X, point.Y);
            if (foundation.Circle is { } circle)
            {
                grow(circle.X - circle.Radius, circle.Y - circle.Radius);
                grow(circle.X + circle.Radius, circle.Y + circle.Radius);
            }
        }
    }

    private static List<FoundationProjection> CollectPlanFoundations(RvtDocument document, double bottom,
        double cut, Func<Element, bool> isHidden, bool includeCylinders)
    {
        var projections = new List<FoundationProjection>();
        foreach (var element in document.Elements)
        {
            if (element is not { CategoryId: (int)BuiltInCategory.OST_StructuralFoundation,
                    IsDiscovered: false, SerializedUnplacedOwnerId: not > 0, NativeIsSymbol: not true,
                    Geometry: { BrepSolids: [{ IsClosed: true } solid], UnresolvedSymbol: false } geometry }
                || element.RootClassIs("FamilySymbol") || isHidden(element)
                || solid.FaceIndices.Count != geometry.Faces.Count) continue;

            var faces = geometry.Faces;
            if (faces.Any(face => face.ExcludedFromTopPlan || face.OuterVertices is not { Count: >= 3 } vertices
                    || vertices.Any(p => p.Length != 3 || !p.All(double.IsFinite)))) continue;
            var caps = faces.Where(face => face is { PlaneSurface: true, CurvedSurface: false }
                && Math.Abs(Math.Abs(face.Normal[2]) - 1) < 1e-9).ToArray();
            if (caps is not [var first, var second]) continue;
            if (second.OuterVertices![0][2] > first.OuterVertices![0][2]) (first, second) = (second, first);
            double top = first.OuterVertices![0][2];
            if (top < bottom || top > cut || top <= second.OuterVertices![0][2]) continue;

            var sides = faces.Where(face => face != first && face != second).ToList();
            if (sides.Count == 0) continue;
            if (sides.All(face => face is { PlaneSurface: true, CurvedSurface: false }
                    && Math.Abs(face.Normal[2]) < 1e-9))
            {
                var rings = new List<List<(double X, double Y)>> { first.OuterVertices.Select(InPlan).ToList() };
                foreach (var hole in first.InnerVertices ?? []) rings.Add(hole.Select(InPlan).ToList());
                int? material = first.InnerLoops is not { Count: > 0 } && rings.Count == 1
                    ? first.RenderStyleId ?? first.NestedRenderStyleId
                        ?? element.LookupParameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.Value as int?
                    : null;
                projections.Add(new(rings, SurfaceMaterialId: material));
                continue;
            }

            // The vertical cylinder is stored in patches. Its paired caps verify that it is a full pile.
            if (!includeCylinders || sides[0] is not { AnalyticCylinderOrigin: { Length: 3 } origin,
                    AnalyticCylinderRadius: > 0 and < double.PositiveInfinity and double radius }
                || !origin.All(double.IsFinite)
                || sides.Any(face => !face.CurvedSurface || face.AnalyticCylinderRadius != radius
                    || face.AnalyticCylinderOrigin?.SequenceEqual(origin) != true
                    || face.AnalyticCylinderAxis is not [var dx, var dy, var dz]
                    || !(Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9 && Math.Abs(Math.Abs(dz) - 1) < 1e-9))
                || caps.Any(cap => cap.InnerVertices is { Count: > 0 } || cap.InnerLoops is { Count: > 0 }
                    || cap.OuterVertices!.Any(p => Math.Abs(double.Hypot(p[0] - origin[0], p[1] - origin[1]) - radius) > 1e-6)))
                continue;

            var (x, y) = InPlan(origin);
            projections.Add(new([], (x, y, radius * FeetToMillimetres)));
        }
        return projections;
    }

    private static void DrawPlanFoundations(IPlanCanvas canvas, RvtDocument? document, List<FoundationProjection> foundations,
        double scale, Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clip,
        bool showSurfacePatterns)
    {
        double width = document != null && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_StructuralFoundation,
            false, (int)Math.Round(scale), out double pen) ? pen : 0.18;
        foreach (var foundation in foundations)
        {
            if (showSurfacePatterns && canvas is PdfPlanCanvas pdf && document != null
                && foundation.SurfaceMaterialId is int materialId && foundation.Rings is [var surface]
                && document.RawData.MaterialPatterns?.GetValueOrDefault(materialId) is (_, var patternId, int rgb))
                DrawPlanDraftingHatch(pdf.Page, document, patternId, rgb, [surface], toX, toY, clip);
            foreach (var ring in foundation.Rings)
                DrawClippedOutline(canvas, ring, toX, toY, width, (PdfColor?)null, clip);
            if (foundation.Circle is not { } circle) continue;
            var (x, y, r) = circle;
            if (clip is not { } box || x - r >= box.X0 && x + r <= box.X1 && y - r >= box.Y0 && y + r <= box.Y1)
                canvas.DrawArc(toX(x), toY(y), r / scale, 0, 360, width);
            else if (x + r >= box.X0 && x - r <= box.X1 && y + r >= box.Y0 && y - r <= box.Y1)
                DrawClippedOutline(canvas, ElevationPrinter.DatumCircle(x, y, r, 32), toX, toY, width, (PdfColor?)null, clip);
        }
    }

    private static void DrawPlanDraftingHatch(PdfPage page, RvtDocument document, int patternId, int rgb,
        IEnumerable<List<(double X, double Y)>> rings, Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip, bool halftone = false,
        (double X, double Y, double Radius)? circle = null)
    {
        if (rgb is < 0 or > 0xffffff
            || document.RawData.FillPatterns?.GetValueOrDefault(patternId) is not { Grids.Count: > 0 } pattern
            || !pattern.Grids.All(grid => grid is { Target: 0, Orientation: 0 }
                && double.IsFinite(grid.Angle) && double.IsFinite(grid.OriginX) && double.IsFinite(grid.OriginY)
                && double.IsFinite(grid.Shift) && double.IsFinite(grid.Offset)
                && grid.Segments.All(segment => double.IsFinite(segment) && segment >= 0))) return;

        (double X, double Y, double Radius)? paperCircle = null;
        if (circle is { } disk)
        {
            var (x, y, r) = disk;
            rings = [[(x - r, y - r), (x + r, y - r), (x + r, y + r), (x - r, y + r)]];
            double paperX = toX(x);
            paperCircle = (paperX, toY(y), toX(x + r) - paperX);
        }
        var polygons = rings.Select(ring => clip is { } box
                ? ElevationPrinter.ClipToWindow(ring, box.X0, box.X1, box.Y0, box.Y1) : ring)
            .Select(ring => ring.Select(p => (toX(p.X), toY(p.Y))).ToList()).ToList();
        var color = halftone ? ElevationPrinter.EngineeringHalftone(rgb)
            : new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb >> 16) / 255d);
        double width = PenWidths.TryAnnotationWidth(document, 1, out double pen) ? pen : 0.1;
        foreach (var stroke in FillHatch.Strokes(polygons, pattern.Grids, toX(0), toY(0), continuousLines: true))
        {
            var (x1, y1, x2, y2) = stroke;
            if (paperCircle is { } cap
                && !FillHatch.ClipToCircle(cap.X, cap.Y, cap.Radius, ref x1, ref y1, ref x2, ref y2)) continue;
            page.DrawLine(x1, y1, x2, y2, width, color);
        }
    }
}
