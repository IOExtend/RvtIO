using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    /// <param name="Below">The column ends under the plan cut: the ring is its outline seen from above.</param>
    /// <param name="Over">For a column of a storey under the plan: the faces that stand over its top, each as a ring
    /// and its openings. Such a top hides what is under it, except where one of these hides the top.</param>
    internal sealed record ColumnProfile(List<(double X, double Y)> Ring,
        (double X, double Y, double Radius)? Circle, int CategoryId, int MaterialId, int? CutSubcategoryId,
        bool Below = false, List<List<List<(double X, double Y)>>>? Over = null);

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
        var faces = geometry.Faces;
        if (faces.Any(face => face.CurvedSurface))
        {
            if (!structural) return null;
            if (CutOwnedColumnCylinder(geometry, cut) is { } cylinder)
                return new(cylinder.Ring, cylinder.Circle, categoryId, materialId, cutSubcategoryId);
            // A rolled section is flat sides joined by the vertical cylinders of its fillets: across a fillet the
            // cut is taken as its chord. A body with no flat side to cut is not such a section.
            if (faces.Any(face => face.CurvedSurface && ReadVerticalCylinder(face) == null)
                || !faces.Any(face => !face.CurvedSurface && face.OuterVertices!.Any(p => p[2] < cut)
                    && face.OuterVertices!.Any(p => p[2] > cut))) return null;
            faces = faces.Select(face => face.CurvedSurface ? new GeoFace { OuterVertices = face.OuterVertices } : face)
                .ToList();
        }

        var rings = ElevationPrinter.ClosedSectionRings(faces, [0, 0, cut * FeetToMillimetres],
            [0, 0, 1], [1, 0, 0], [0, 1, 0], requireClosed: true).Take(2).ToArray();
        if (rings is not [var ring]) return null;

        return new(ring, MatchColumnCylinder(document, geometry, cut, ring), categoryId, materialId, cutSubcategoryId);
    }

    /// <summary>Whether an outline reaches all four sides of the plan box of its column, within 1 mm.</summary>
    private static bool SpansBox(ColumnProfile profile, double[] box)
    {
        var (x0, y0, x1, y1) = profile.Circle is { } round
            ? (round.X - round.Radius, round.Y - round.Radius, round.X + round.Radius, round.Y + round.Radius)
            : (profile.Ring.Min(p => p.X), profile.Ring.Min(p => p.Y),
                profile.Ring.Max(p => p.X), profile.Ring.Max(p => p.Y));
        return Math.Abs(x0 - box[0] * FeetToMillimetres) <= 1 && Math.Abs(y0 - box[1] * FeetToMillimetres) <= 1
            && Math.Abs(x1 - box[3] * FeetToMillimetres) <= 1 && Math.Abs(y1 - box[4] * FeetToMillimetres) <= 1;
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
        Func<int, PdfColor?>? contextInk, bool wireframe)
    {
        // A cut column covers what is under it, except in a wireframe view, which hides nothing.
        PdfColor? cover = wireframe ? null : new PdfColor(1, 1, 1);
        // What ends under the cut is seen from above, in the projection pen, and lies under the cut columns.
        foreach (var below in content.ColumnProfiles?.Values.Where(profile => profile.Below) ?? [])
        {
            double pen = document != null && PenWidths.TryGetWidth(document, below.CategoryId, false,
                (int)Math.Round(scale), out double projection) ? projection : 0.1;
            PdfColor? hides = below.Over != null ? cover : null;
            if (hides is { } paper && below.Over is { Count: > 0 } over)
            {
                // Something stands over part of the top: that part is neither filled nor outlined.
                var ring = below.Circle is { } outline
                    ? ElevationPrinter.DatumCircle(outline.X, outline.Y, outline.Radius, 72) : below.Ring;
                DrawUncoveredPlanFill(page, ring, over, paper, toX, toY, clip);
                var edges = ring.Select((from, index) =>
                {
                    var to = ring[(index + 1) % ring.Count];
                    return new ElevationPrinter.CollectedEdge(from.X, from.Y, to.X, to.Y, 0, 0, -1, -1, 0, 0, 0, 0, false, 0);
                });
                foreach (var edge in ElevationPrinter.VisibleTerrainEdges(edges, over.Select(rings => rings[0]), [],
                    openings: over.Where(rings => rings.Count > 1)
                        .ToDictionary(rings => rings[0], rings => rings.Skip(1).ToList())))
                    DrawClippedOutline(new PdfPlanCanvas(page), [(edge.X1, edge.Y1), (edge.X2, edge.Y2)], toX, toY, pen,
                        (PdfColor?)null, clip, closed: false);
                continue;
            }
            if (below.Circle is not { } round)
            {
                DrawClippedOutline(new PdfPlanCanvas(page), below.Ring, toX, toY, pen, hides, clip);
                continue;
            }
            if (clip is { } window)
                page.BeginClip(toX(window.X0), toY(window.Y0), toX(window.X1) - toX(window.X0), toY(window.Y1) - toY(window.Y0));
            if (hides is { } top)
                page.DrawFilledCircle(toX(round.X), toY(round.Y), round.Radius / scale, pen, top, new PdfColor(0, 0, 0));
            else page.DrawArc(toX(round.X), toY(round.Y), round.Radius / scale, 0, 360, pen);
            if (clip != null) page.EndClip();
        }

        for (int i = 0; i < content.Columns.Count; i++)
        {
            if (content.ColumnProfiles?.GetValueOrDefault(i) is not { } profile)
            {
                var column = content.Columns[i];
                page.DrawRectangle(toX(column.X), toY(column.Y), column.Width / scale, column.Height / scale, width,
                    wireframe ? null : 1);
                continue;
            }
            if (profile.Below) continue;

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
                if (cover is { } white)
                    page.DrawFilledCircle(toX(circle.X), toY(circle.Y), circle.Radius / scale, cutWidth, white,
                        ink ?? new PdfColor(0, 0, 0));
                else
                    page.DrawArc(toX(circle.X), toY(circle.Y), circle.Radius / scale, 0, 360, cutWidth,
                        ink ?? new PdfColor(0, 0, 0));
                if (clip != null) page.EndClip();
            }
            else DrawClippedOutline(new PdfPlanCanvas(page), profile.Ring, toX, toY, cutWidth, cover, clip, ink: ink);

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
