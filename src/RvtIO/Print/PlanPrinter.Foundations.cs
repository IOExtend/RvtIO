using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record FoundationProjection(List<List<(double X, double Y)>> Rings,
        (double X, double Y, double Radius)? Circle = null, int? SurfaceMaterialId = null, double? HiddenSeam = null,
        double Top = 0);

    /// <summary>An arc of a round pile under a structural plan, counterclockwise in degrees.</summary>
    internal sealed record LowerArc(double X, double Y, double Radius, double From, double To, bool Covered);

    /// <summary>The outline of a foundation under a structural plan, split into what is covered from above and what
    /// is seen: the edges of a block, or the arcs of a round pile.</summary>
    internal sealed record LowerFoundation(List<ElevationPrinter.CollectedEdge> Covered,
        List<ElevationPrinter.CollectedEdge> Seen, List<LowerArc>? Arcs = null);

    /// <summary>A body placed in the model: a family type and the content of a loaded family keep theirs at the family
    /// origin.</summary>
    private static bool IsPlacedBody(Element element) => element is { IsDiscovered: false, IsBlockOnly: false,
            NativeIsSymbol: not true, SerializedFamilyId: not > 0, SerializedUnplacedOwnerId: not > 0 }
        && !element.RootClassIs("FamilySymbol");

    /// <summary>What stands over the storey under a structural plan: the upward faces, flat or sloped, of its floors,
    /// walls, beams and columns from the view depth to the cut, and the sections of the walls and columns that the cut
    /// passes through, which stand over everything under it.</summary>
    private static List<FramingFloorCover> CollectLowerStoreyCovers(RvtDocument document, double depth, double cut,
        Func<Element, bool> isHidden)
    {
        bool Absent(Element element) => isHidden(element) || !IsPlacedBody(element);
        var covers = new[] { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Walls, BuiltInCategory.OST_StructuralFraming,
                BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns }
            .SelectMany(category => CollectFramingFloorCovers(document, Absent, depth, cut, category, sloped: true))
            .ToList();
        double[] origin = [0, 0, cut * FeetToMillimetres];
        foreach (var element in document.Elements)
        {
            bool wall = element.CategoryId == (int)BuiltInCategory.OST_Walls;
            if (!wall && !IsColumn(element) || element.BoundingBox is not { Length: 6 } bounds
                || !(bounds[2] < cut && cut < bounds[5]) || Absent(element)) continue;
            List<List<(double X, double Y)>>? rings = wall ? ReadWallCut(element, origin)?.Rings
                : CutColumnProfile(document, element, cut) is { } column ? [column.Ring] : null;
            if (rings == null || ElevationPrinter.HasNestedSectionRings(rings)) continue;
            covers.AddRange(rings.Select(ring => new FramingFloorCover(element.Id, cut, [ring])));
        }
        return covers;
    }

    /// <summary>The covers that stand higher than a top and reach into its plan box.</summary>
    private static List<FramingFloorCover> CoversOver(IReadOnlyList<FramingFloorCover> covers, double top,
        IReadOnlyList<(double X, double Y)> outline)
    {
        double left = outline.Min(point => point.X), right = outline.Max(point => point.X);
        double bottom = outline.Min(point => point.Y), upper = outline.Max(point => point.Y);
        return covers.Where(cover => cover.Height > top + 1e-8
            && cover.Rings[0].Min(point => point.X) <= right && cover.Rings[0].Max(point => point.X) >= left
            && cover.Rings[0].Min(point => point.Y) <= upper && cover.Rings[0].Max(point => point.Y) >= bottom).ToList();
    }

    /// <summary>The foundations a structural plan looks down on, as far as its view depth, split by whether something
    /// of the storey or a higher foundation stands over them.</summary>
    private static List<LowerFoundation> CollectLowerFoundations(RvtDocument document, double depth, double cut,
        Func<Element, bool> isHidden, Func<List<FramingFloorCover>> storeyCovers)
    {
        var foundations = CollectPlanFoundations(document, depth, cut,
            element => isHidden(element) || !IsPlacedBody(element), wireframe: true, showHiddenPiles: false);
        if (foundations.Count == 0) return [];

        var covers = storeyCovers().Concat(foundations.Select(foundation => new FramingFloorCover(0, foundation.Top,
            foundation.Circle is { } circle ? [ElevationPrinter.DatumCircle(circle.X, circle.Y, circle.Radius, 72)]
                : foundation.Rings))).ToList();
        return foundations.Select(foundation => SplitFoundation(foundation, covers)).ToList();
    }

    internal static LowerFoundation SplitFoundation(FoundationProjection foundation,
        IReadOnlyList<FramingFloorCover> covers)
    {
        const int steps = 72;
        var rings = foundation.Circle is { } round
            ? [ElevationPrinter.DatumCircle(round.X, round.Y, round.Radius, steps)] : foundation.Rings;
        var above = CoversOver(covers, foundation.Top, rings[0]);
        var covered = new List<ElevationPrinter.CollectedEdge>();
        var seen = new List<ElevationPrinter.CollectedEdge>();
        if (foundation.Circle is not { } circle)
        {
            foreach (var ring in rings)
                for (int i = 0; i < ring.Count; i++)
                    foreach (var (part, hidden) in SplitByCovers(ring[i], ring[(i + 1) % ring.Count], above))
                        (hidden ? covered : seen).Add(part);
            return new(covered, seen);
        }

        // The chords of the circle give the angles at which it passes under a cover. Each run prints as one arc, so
        // that its dashes are fitted to the whole run.
        var arcs = new List<LowerArc>();
        for (int i = 0; i < steps; i++)
        {
            var from = rings[0][i];
            var to = rings[0][(i + 1) % steps];
            double chord = double.Hypot(to.X - from.X, to.Y - from.Y);
            foreach (var (part, hidden) in SplitByCovers(from, to, above))
            {
                double start = (i + double.Hypot(part.X1 - from.X, part.Y1 - from.Y) / chord) * 360 / steps;
                double end = (i + double.Hypot(part.X2 - from.X, part.Y2 - from.Y) / chord) * 360 / steps;
                if (arcs.Count > 0 && arcs[^1].Covered == hidden) arcs[^1] = arcs[^1] with { To = end };
                else arcs.Add(new(circle.X, circle.Y, circle.Radius, start, end, hidden));
            }
        }
        if (arcs.Count == 1) arcs[0] = arcs[0] with { From = 0, To = 360 };
        else if (arcs.Count > 1 && arcs[0].Covered == arcs[^1].Covered)
        {
            arcs[^1] = arcs[^1] with { To = arcs[0].To + 360 };
            arcs.RemoveAt(0);
        }
        return new(covered, seen, arcs);
    }

    /// <summary>The parts of a line in order from its start, each seen or under a cover. A covered part is what the
    /// seen ones leave of the line, in one piece, so that dashes run on where one cover takes over from
    /// another.</summary>
    private static IEnumerable<(ElevationPrinter.CollectedEdge Part, bool Covered)> SplitByCovers(
        (double X, double Y) from, (double X, double Y) to, IReadOnlyList<FramingFloorCover> above)
    {
        var edge = new ElevationPrinter.CollectedEdge(from.X, from.Y, to.X, to.Y, 0, 0, -1, -1, 0, 0, 0, 0, false, 0);
        var visible = ElevationPrinter.VisibleTerrainEdges([edge], above.Select(cover => cover.Rings[0]), [],
            openings: above.Where(cover => cover.Rings.Count > 1)
                .ToDictionary(cover => cover.Rings[0], cover => cover.Rings.Skip(1).ToList())).ToList();
        var (x, y) = from;
        foreach (var part in visible)
        {
            if (double.Hypot(part.X1 - x, part.Y1 - y) >= 0.1)
                yield return (edge with { X1 = x, Y1 = y, X2 = part.X1, Y2 = part.Y1 }, true);
            yield return (part, false);
            (x, y) = (part.X2, part.Y2);
        }
        if (double.Hypot(to.X - x, to.Y - y) >= 0.1) yield return (edge with { X1 = x, Y1 = y }, true);
    }

    private static void DrawLowerFoundations(PdfPage page, RvtDocument document, List<LowerFoundation> foundations,
        double scale, Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clip,
        bool showCovered)
    {
        const int category = (int)BuiltInCategory.OST_StructuralFoundation;
        const int hiddenCategory = (int)BuiltInCategory.OST_HiddenStructuralFoundationLines;
        const double pointsPerMillimetre = 72 / 25.4;
        if (foundations.Count == 0 || document.RawData.PenWidthTable is not { } table) return;

        if (clip is { } box)
            page.BeginClip(toX(box.X0), toY(box.Y0), toX(box.X1) - toX(box.X0), toY(box.Y1) - toY(box.Y0));
        if (Style(category) is { } seen) Draw(seen, [], covered: false);
        if (showCovered && Style(hiddenCategory) is { } hidden)
            Draw(hidden, LinePatterns.TryGetDashes(document, hiddenCategory, out var pattern) ? pattern : [], covered: true);
        if (clip != null) page.EndClip();

        (double Width, PdfColor Color)? Style(int styleCategory) =>
            PenWidths.TryGetStyle(document, styleCategory, false, out int pen, out int rgb)
            && PenWidths.TryPenWidth(table, pen, (int)Math.Round(scale), out double width)
                ? (width, new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d))
                : null;

        void Draw((double Width, PdfColor Color) style, double[] dashes, bool covered)
        {
            // Revit centres the pattern on each edge and prints an edge shorter than one repeat solid. An edge of a
            // whole number of repeats takes one fewer, which the rounding of its length must not decide.
            void Dash(double lengthMillimetres)
            {
                if (covered) page.SetDashPoints(LinePatterns.FitEndpointDashes(
                    lengthMillimetres * pointsPerMillimetre - 1e-6, dashes));
            }

            foreach (var foundation in foundations)
            {
                foreach (var edge in covered ? foundation.Covered : foundation.Seen)
                {
                    double x1 = toX(edge.X1), y1 = toY(edge.Y1), x2 = toX(edge.X2), y2 = toY(edge.Y2);
                    Dash(double.Hypot(x2 - x1, y2 - y1));
                    page.DrawLine(x1, y1, x2, y2, style.Width, style.Color);
                }
                foreach (var arc in foundation.Arcs ?? [])
                {
                    if (arc.Covered != covered) continue;
                    // A whole circle prints as two halves.
                    int parts = arc.To - arc.From >= 360 - 1e-9 ? 2 : 1;
                    double sweep = (arc.To - arc.From) / parts, radius = arc.Radius / scale;
                    Dash(radius * sweep * Math.PI / 180);
                    for (int part = 0; part < parts; part++)
                        page.DrawArc(toX(arc.X), toY(arc.Y), radius, arc.From + part * sweep,
                            arc.From + (part + 1) * sweep, style.Width, style.Color);
                }
            }
            if (covered) page.ResetDash();
        }
    }

    private static void GrowLowerFoundationBounds(List<LowerFoundation>? foundations, Action<double, double> grow)
    {
        foreach (var foundation in foundations ?? [])
        {
            foreach (var edge in foundation.Covered.Concat(foundation.Seen))
            {
                grow(edge.X1, edge.Y1);
                grow(edge.X2, edge.Y2);
            }
            foreach (var arc in foundation.Arcs ?? [])
            {
                grow(arc.X - arc.Radius, arc.Y - arc.Radius);
                grow(arc.X + arc.Radius, arc.Y + arc.Radius);
            }
        }
    }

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
        double cut, Func<Element, bool> isHidden, bool wireframe, bool showHiddenPiles)
    {
        var projections = new List<FoundationProjection>();
        var covers = new List<(double Height, List<(double X, double Y)> Ring)>();
        var hiddenPiles = new List<(double Height, double X, double Y, double Radius, double Seam)>();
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
                projections.Add(new(rings, SurfaceMaterialId: material, Top: top));
                if (showHiddenPiles && rings is [var outer] && first.InnerLoops is not { Count: > 0 })
                    covers.Add((top, outer));
                continue;
            }

            if ((!wireframe && !showHiddenPiles) || VerticalFoundationCylinder(first, second, sides)
                is not { } cylinder)
                continue;

            var (x, y) = InPlan(cylinder.Origin);
            double radiusMm = cylinder.Radius * FeetToMillimetres;
            if (wireframe)
                projections.Add(new([], (x, y, radiusMm), Top: top));
            else
            {
                var seam = cylinder.LowerCap[0];
                hiddenPiles.Add((top, x, y, radiusMm,
                    Math.Atan2(seam[1] - cylinder.Origin[1], seam[0] - cylinder.Origin[0])));
            }
        }
        foreach (var (height, x, y, radius, seam) in hiddenPiles)
            if (covers.Any(cover => cover.Height > height && PointInPolygon(x, y, cover.Ring)
                && ElevationPrinter.DistToPolygon(x, y, cover.Ring) >= radius))
                projections.Add(new([], (x, y, radius), HiddenSeam: seam));
        return projections;
    }

    internal static (double[] Origin, double Radius, IReadOnlyList<double[]> LowerCap)? VerticalFoundationCylinder(
        GeoFace upper, GeoFace lower, IReadOnlyList<GeoFace> sides)
    {
        // The two saved caps verify the full cylinder described by the side patches.
        if (sides.Count == 0 || sides[0] is not { AnalyticCylinderOrigin: { Length: 3 } origin,
                AnalyticCylinderRadius: > 0 and < double.PositiveInfinity and double radius }
            || !origin.All(double.IsFinite)
            || sides.Any(face => !face.CurvedSurface || face.AnalyticCylinderRadius != radius
                || face.AnalyticCylinderOrigin?.SequenceEqual(origin) != true
                || face.AnalyticCylinderAxis is not [var dx, var dy, var dz]
                || !(Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9 && Math.Abs(Math.Abs(dz) - 1) < 1e-9))
            || CircularFoundationCap(upper, origin, radius) == null
            || CircularFoundationCap(lower, origin, radius) is not { } lowerCap)
            return null;
        return (origin, radius, lowerCap);
    }

    private static IReadOnlyList<double[]>? CircularFoundationCap(GeoFace cap, double[] origin, double radius)
    {
        if (cap.InnerVertices is { Count: > 0 } || cap.InnerLoops is { Count: > 0 }) return null;
        double elevation = cap.OuterVertices![0][2];
        // The projected polygon can trim the tessellation at its extrema. The original loop retains the seam.
        if (MatchesCircle(cap.FirstSourceLoop)) return cap.FirstSourceLoop;
        return MatchesCircle(cap.OuterVertices) ? cap.OuterVertices : null;

        bool MatchesCircle(IReadOnlyList<double[]>? points) => points is { Count: >= 3 }
            && points.All(point => point.Length == 3 && Math.Abs(point[2] - elevation) <= 1e-6
                && Math.Abs(double.Hypot(point[0] - origin[0], point[1] - origin[1]) - radius) <= 1e-6);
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
            if (foundation.HiddenSeam != null || foundation.Circle is not { } circle) continue;
            var (x, y, r) = circle;
            if (clip is not { } box || x - r >= box.X0 && x + r <= box.X1 && y - r >= box.Y0 && y + r <= box.Y1)
                canvas.DrawArc(toX(x), toY(y), r / scale, 0, 360, width);
            else if (x + r >= box.X0 && x - r <= box.X1 && y + r >= box.Y0 && y - r <= box.Y1)
                DrawClippedOutline(canvas, ElevationPrinter.DatumCircle(x, y, r, 32), toX, toY, width, (PdfColor?)null, clip);
        }
        if (canvas is PdfPlanCanvas pdfCanvas && document != null)
            DrawHiddenPiles(pdfCanvas.Page, document, foundations, scale, toX, toY, clip);
    }

    private static void DrawHiddenPiles(PdfPage page, RvtDocument document, List<FoundationProjection> foundations,
        double scale, Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clip)
    {
        const int category = (int)BuiltInCategory.OST_HiddenStructuralFoundationLines;
        const double pointsPerMillimetre = 72 / 25.4;
        if (!foundations.Any(foundation => foundation.HiddenSeam.HasValue)
            || !PenWidths.TryGetStyle(document, category, false, out int pen, out int rgb)
            || document.RawData.PenWidthTable is not { } table
            || !PenWidths.TryPenWidth(table, pen, (int)Math.Round(scale), out double width)
            || !LinePatterns.TryGetDashes(document, category, out var dashes)
            || dashes is not [> 0 and < double.PositiveInfinity and double dash, > 0 and < double.PositiveInfinity and double gap])
            return;

        var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        if (clip is { } box)
            page.BeginClip(toX(box.X0), toY(box.Y0), toX(box.X1) - toX(box.X0), toY(box.Y1) - toY(box.Y0));
        foreach (var foundation in foundations)
        {
            if (foundation is not { HiddenSeam: double seam, Circle: { } circle }) continue;
            double radius = circle.Radius / scale;
            double circumference = 2 * Math.PI * radius * pointsPerMillimetre;
            double count = Math.Floor(circumference / (dash + gap));
            if (count is < 1 or > 4096 || !double.IsFinite(count)) continue;

            // Close the pattern at the saved circle seam, keeping the space and widening the ink equally.
            double angleStep = 360 / count;
            double halfInkAngle = (angleStep - gap * 360 / circumference) / 2;
            double start = seam * (180 / Math.PI) - halfInkAngle;
            double x = toX(circle.X), y = toY(circle.Y);
            for (int i = 0; i < count; i++)
            {
                double angle = start + i * angleStep;
                page.DrawArc(x, y, radius, angle, angle + 2 * halfInkAngle, width, color);
            }
        }
        if (clip != null) page.EndClip();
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
