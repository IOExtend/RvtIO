using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record ColumnProfile(List<(double X, double Y)> Ring,
        (double X, double Y, double Radius)? Circle, int CategoryId, int MaterialId, int? CutSubcategoryId);

    private static ColumnProfile? CutColumnProfile(RvtDocument document, Element column, double cut)
    {
        if (column.Geometry is not { Faces.Count: > 0 } geometry
            || geometry.Faces.Any(face => !UsableWallRing(face.OuterVertices)
                || face.InnerLoops is { Count: > 0 } || face.InnerVertices is { Count: > 0 }))
            return null;

        int categoryId = column.CategoryId.GetValueOrDefault();
        int materialId = column.LookupParameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.Value is int material
            ? material : 0;
        bool structural = categoryId == (int)BuiltInCategory.OST_StructuralColumns;
        int? cutSubcategoryId = structural ? ColumnCutSubcategory(document, geometry, cut) : null;
        if (geometry.Faces.Any(face => face.CurvedSurface))
        {
            if (!structural || CutOwnedColumnCylinder(geometry, cut) is not { } cylinder) return null;
            return new(cylinder.Ring, cylinder.Circle, categoryId, materialId, cutSubcategoryId);
        }

        var rings = ElevationPrinter.ClosedSectionRings(geometry.Faces, [0, 0, cut * FeetToMillimetres],
            [0, 0, 1], [1, 0, 0], [0, 1, 0], requireClosed: true).Take(2).ToArray();
        if (rings is not [var ring]) return null;

        return new(ring, MatchColumnCylinder(document, geometry, cut, ring), categoryId, materialId, cutSubcategoryId);
    }

    private static int? ColumnCutSubcategory(RvtDocument document, GeometryData geometry, double cut)
    {
        if (document.RawData.GraphicsStylePens is not { } pens) return null;
        var styles = geometry.Faces.Where(face => face.GeometryStyle > 0
                && face.OuterVertices!.Any(p => p[2] < cut) && face.OuterVertices!.Any(p => p[2] > cut))
            .Select(face => face.GeometryStyle).Distinct().Take(2).ToArray();
        return styles is [var id] && pens.TryGetValue(id, out var style) && style.OwnerId == -1
            ? style.CategoryId : null;
    }

    private static (List<(double X, double Y)> Ring, (double X, double Y, double Radius) Circle)?
        CutOwnedColumnCylinder(GeometryData geometry, double cut)
    {
        // A placed instance can also own the closed cylindrical body outright. Require two
        // horizontal caps and vertical cylinder patches that agree on their radii and axes.
        if (geometry.BrepSolids is not [{ IsClosed: true } solid] || solid.FaceIndices.Count != geometry.Faces.Count)
            return null;
        var caps = geometry.Faces.Where(face => !face.CurvedSurface).Take(3).ToArray();
        if (caps is not [var first, var second] || !first.PlaneSurface || !second.PlaneSurface) return null;
        double z1 = first.OuterVertices![0][2], z2 = second.OuterVertices![0][2];
        double bottom = Math.Min(z1, z2), top = Math.Max(z1, z2);
        if (!(cut > bottom && cut < top)
            || first.OuterVertices.Any(p => Math.Abs(p[2] - z1) > 1e-9)
            || second.OuterVertices.Any(p => Math.Abs(p[2] - z2) > 1e-9)) return null;
        var sides = geometry.Faces.Where(face => face.CurvedSurface).ToArray();
        if (ReadVerticalCylinder(sides[0]) is not { } circle) return null;
        foreach (var side in sides)
        {
            if (ReadVerticalCylinder(side) is not { } patch
                || Math.Abs(patch.X - circle.X) > 1e-9 || Math.Abs(patch.Y - circle.Y) > 1e-9
                || Math.Abs(patch.Radius - circle.Radius) > 1e-9
                || !side.OuterVertices!.Any(p => Math.Abs(p[2] - bottom) <= 1e-9)
                || !side.OuterVertices!.Any(p => Math.Abs(p[2] - top) <= 1e-9)) return null;
        }

        if (geometry.Faces.SelectMany(face => face.OuterVertices!).Any(p =>
            Math.Abs(Math.Sqrt((p[0] - circle.X) * (p[0] - circle.X) + (p[1] - circle.Y) * (p[1] - circle.Y))
                - circle.Radius) > 0.1 / FeetToMillimetres)) return null;
        return (first.OuterVertices.Select(InPlan).ToList(),
            (circle.X * FeetToMillimetres, circle.Y * FeetToMillimetres, circle.Radius * FeetToMillimetres));
    }

    internal static (double X, double Y, double Radius)? ReadVerticalCylinder(GeoFace face)
    {
        if (face.AnalyticCylinderRadius is not (> 0 and < double.PositiveInfinity)
            || face.AnalyticCylinderAxis is not [var ax, var ay, var az]
            || !(Math.Abs(ax) <= 1e-9 && Math.Abs(ay) <= 1e-9 && Math.Abs(Math.Abs(az) - 1) <= 1e-9)
            || face.AnalyticCylinderOrigin is not { Length: 3 } origin || !origin.All(double.IsFinite)) return null;
        return (origin[0], origin[1], face.AnalyticCylinderRadius);
    }

    private static (double X, double Y, double Radius)? MatchColumnCylinder(
        RvtDocument document, GeometryData geometry, double worldCut, List<(double X, double Y)> ring)
    {
        if (geometry.Instances is not [{ Transform: { Length: 12 } transform } instance]
            || !ElementBuilder.IsRigidPlacement(transform) || Math.Abs(Math.Abs(transform[8]) - 1) > 1e-9
            || document.GetElement(instance.SymbolId)?.Geometry is not { } symbol)
            return null;

        double localCut = (worldCut - transform[11]) / transform[8];
        foreach (var face in symbol.Faces)
        {
            if (ReadVerticalCylinder(face) is not { } cylinder
                || face.OuterVertices is not { Count: >= 3 } vertices || vertices.Any(p => p.Length != 3 || !double.IsFinite(p[2]))
                || localCut < vertices.Min(p => p[2]) || localCut > vertices.Max(p => p[2]))
                continue;

            var centre = ElementBuilder.TransformGeometryPoint(face.AnalyticCylinderOrigin!, transform);
            double x = centre[0] * FeetToMillimetres, y = centre[1] * FeetToMillimetres;
            double radius = cylinder.Radius * FeetToMillimetres;
            // Require the placed cut to agree with the analytic surface within the ring's join resolution.
            if (ring.All(p => Math.Abs(Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y)) - radius) <= 0.1))
                return (x, y, radius);
        }
        return null;
    }

    private static void DrawColumns(PdfPage page, RvtDocument? document, PlanContent content, double scale, double width,
        Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clip,
        Func<int, PdfColor?>? contextInk)
    {
        var white = new PdfColor(1, 1, 1);
        for (int i = 0; i < content.Columns.Count; i++)
        {
            if (content.ColumnProfiles?.GetValueOrDefault(i) is not { } profile)
            {
                var column = content.Columns[i];
                page.DrawRectangle(toX(column.X), toY(column.Y), column.Width / scale, column.Height / scale, width, 1);
                continue;
            }

            int cutCategory = contextInk != null && profile.CutSubcategoryId is int subcategory
                ? subcategory : profile.CategoryId;
            double cutWidth = document != null
                && (PenWidths.TryGetWidth(document, cutCategory, true, (int)Math.Round(scale), out double savedWidth)
                    || (cutCategory != profile.CategoryId && PenWidths.TryGetWidth(document, profile.CategoryId,
                        true, (int)Math.Round(scale), out savedWidth))) ? savedWidth : width;
            PdfColor? ink = profile.CategoryId == (int)BuiltInCategory.OST_StructuralColumns
                ? contextInk?.Invoke(cutCategory) : null;
            if (profile.Circle is { } circle)
            {
                if (clip is { } frame)
                    page.BeginClip(toX(frame.X0), toY(frame.Y0), toX(frame.X1) - toX(frame.X0), toY(frame.Y1) - toY(frame.Y0));
                page.DrawFilledCircle(toX(circle.X), toY(circle.Y), circle.Radius / scale, cutWidth, white,
                    ink ?? new PdfColor(0, 0, 0));
                if (clip != null) page.EndClip();
            }
            else DrawClippedOutline(new PdfPlanCanvas(page), profile.Ring, toX, toY, cutWidth, white, clip, ink: ink);

            if (document != null && ink.HasValue)
            {
                if (document.RawData.MaterialPatterns?.GetValueOrDefault(profile.MaterialId) is { CutPatternId: > 0 } material
                    && document.RawData.MaterialCutPatternColors?.TryGetValue(profile.MaterialId, out int rgb) == true)
                    DrawPlanDraftingHatch(page, document, material.CutPatternId, rgb, [profile.Ring], toX, toY, clip,
                        halftone: true, circle: profile.Circle);
                continue;
            }

            if (document == null || DetailAnnotations.CutGrids(document, profile.MaterialId) is not { } grids)
                continue;
            var hatch = clip is { } bounds
                ? ElevationPrinter.ClipToWindow(profile.Ring, bounds.X0, bounds.X1, bounds.Y0, bounds.Y1) : profile.Ring;
            if (hatch.Count >= 3)
                FillHatch.Draw(page, hatch.Select(p => (toX(p.X), toY(p.Y))).ToList(), grids, toX(0), toY(0), 0.1);
        }
    }
}
