using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private sealed record FurnitureFace(List<(double X, double Y)> Outer, List<List<(double X, double Y)>> Holes,
        double MinX, double MaxX, double MinY, double MaxY, GeoFace Source);

    internal static (double Bottom, double Cut, double Top)? GetPlanRange(RvtDocument document, int levelId, int? viewId) =>
        GetPlanRange(document, levelId, viewId, out _);

    /// <param name="depth">The view depth: how far under the bottom the plan still looks.</param>
    private static (double Bottom, double Cut, double Top)? GetPlanRange(RvtDocument document, int levelId, int? viewId,
        out double depth)
    {
        depth = double.NaN;
        if (viewId is not int id || document.RawData.PlanViewRanges?.TryGetValue(id, out var range) != true
            || range.Offsets is not { Length: >= 3 } || range.LevelIds is not { Length: >= 3 }) return null;
        double bottom = Plane(2, double.NegativeInfinity), cut = Plane(0, double.NaN), top = Plane(1, double.PositiveInfinity);
        depth = range.Offsets.Length > 3 && range.LevelIds.Length > 3
            && Plane(3, double.NegativeInfinity) is var lowest && lowest <= bottom ? lowest : bottom;
        return bottom <= cut && cut <= top && double.IsFinite(cut) ? (bottom, cut, top) : null;

        double Plane(int index, double unlimited)
        {
            int level = range.LevelIds[index];
            if (level == -4) return unlimited;
            if (level == -1) level = levelId;
            return document.GetElement(level)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double height
                ? height + range.Offsets[index] : double.NaN;
        }
    }

    private static bool FurnitureInView(Element element, int levelId, (double Bottom, double Cut, double Top)? range)
    {
        if (range is { } planes && element.BoundingBox is { Length: 6 } box
            && double.IsFinite(box[2]) && box[2] <= box[5] && double.IsFinite(box[5]))
        {
            double upper = element.CategoryId == (int)BuiltInCategory.OST_Casework ? planes.Top : planes.Cut;
            return box[5] >= planes.Bottom && box[2] <= upper;
        }
        return LevelOf(element) == levelId;
    }

    /// <param name="Hidden">A member under an opaque floor: its outline is drawn with the hidden-line pattern.</param>
    /// <param name="Under">The lines inside the outline that a wireframe plan shows through the top of the member.</param>
    internal sealed record FramingProfile(List<(double X, double Y)> Ring, int PenNumber, PdfColor Color,
        PdfColor? Fill, double Height, bool Hidden = false,
        List<((double X, double Y) From, (double X, double Y) To)>? Under = null);

    /// <summary>The upright faces of a member that stand inside its outline, each seen from above as a line, such as
    /// the web of a beam under its top flange.</summary>
    private static List<((double X, double Y) From, (double X, double Y) To)> UprightFaceLines(GeometryData geometry,
        List<(double X, double Y)> ring)
    {
        var lines = new List<((double X, double Y) From, (double X, double Y) To)>();
        foreach (var face in geometry.Faces)
        {
            if (face is not { ExcludedFromTopPlan: false, PlaneSurface: true, Normal: [var nx, var ny, var nz],
                    OuterVertices: { Count: >= 3 } outer }
                || Math.Abs(nz) > 1e-6 || outer.Any(point => point.Length < 3))
                continue;

            double Along((double X, double Y) point) => point.Y * nx - point.X * ny;
            var points = outer.Select(InPlan).ToList();
            var from = points.MinBy(Along);
            var to = points.MaxBy(Along);
            if (Along(to) - Along(from) > 1e-3 && !ring.Select((start, index) => (start, End: ring[(index + 1) % ring.Count]))
                    .Any(edge => OnLine(from, edge.start, edge.End) && OnLine(to, edge.start, edge.End)))
                lines.Add((from, to));
        }
        return lines;

        static bool OnLine((double X, double Y) point, (double X, double Y) a, (double X, double Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
            return length > 1e-3 && Math.Abs(dx * (point.Y - a.Y) - dy * (point.X - a.X)) / length < 1e-3;
        }
    }

    /// <param name="outlineOnly">Takes the covering top face whatever its graphics style, for a member whose outline
    /// is drawn with the hidden-line style instead.</param>
    private static FramingProfile? ProjectFramingTop(RvtDocument document, GeometryData geometry, bool drawSurfacePattern,
        bool outlineOnly = false)
    {
        if (geometry is { UnresolvedSymbol: true } or { PlacedSymbolBox: true } or { PlacedSymbolClipped: true })
            return null;

        FramingProfile? profile = null;
        foreach (var face in geometry.Faces)
        {
            if (face is not { ExcludedFromTopPlan: false, PlaneSurface: true, Normal: [_, _, > 0.999999],
                    OuterVertices: { Count: >= 3 } outer, InnerLoops: not { Count: > 0 }, InnerVertices: not { Count: > 0 } }
                || outer[0].Length < 3
                || outer.Any(point => point.Length < 3 || Math.Abs(point[2] - outer[0][2]) > 1e-8))
                continue;

            var fill = drawSurfacePattern
                ? FillHatch.SolidMaterialPattern(document, face.RenderStyleId ?? face.NestedRenderStyleId, cut: false) : null;
            var style = document.RawData.GraphicsStylePens?.GetValueOrDefault(face.GeometryStyle);
            int pen = 0, rgb = 0;
            if (!outlineOnly)
            {
                if (style is { OwnerId: -1, GStyleType: 1, PenNumber: > 0, LinePatternId: -3000010 } saved)
                    (pen, rgb) = (saved.PenNumber, saved.Color);
                else if (face.GeometryStyle <= 0 && fill.HasValue)
                    PenWidths.TryGetStyle(document, (int)BuiltInCategory.OST_StructuralFraming, false, out pen, out rgb);
                else continue;
            }

            if (!TopMaskCoversBody(outer, geometry)) continue;
            if (profile != null) return null;
            var ring = outer.Select(InPlan).ToList();
            if (SignedArea(ring) < 0) ring.Reverse();
            profile = new(ring, pen, new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d),
                fill, outer[0][2]);
        }
        return profile;
    }

    internal sealed record FramingFloorCover(int FloorId, double Height, List<List<(double X, double Y)>> Rings);

    /// <summary>Whether every edge of a member outline lies under the faces that stand above its top. The faces
    /// count together: a joist may end past its deck, under the wall that the deck is cut around.</summary>
    private static bool EdgesCovered(FramingProfile member, IEnumerable<FramingFloorCover> covers)
    {
        var above = covers.Where(cover => cover.Height > member.Height + 1e-8).ToList();
        if (above.Count == 0) return false;
        var edges = member.Ring.Select((from, index) =>
        {
            var to = member.Ring[(index + 1) % member.Ring.Count];
            return new ElevationPrinter.CollectedEdge(from.X, from.Y, to.X, to.Y, 0, 0, -1, -1, 0, 0, 0, 0, false, 0);
        });
        return !ElevationPrinter.VisibleTerrainEdges(edges, above.Select(cover => cover.Rings[0]), [],
            openings: above.ToDictionary(cover => cover.Rings[0], cover => cover.Rings.Skip(1).ToList())).Any();
    }

    /// <summary>The upward faces that the floors, or the elements of another category, show between the bottom and
    /// the cut of a plan. A sloped face, when asked for, stands as high as its lowest point.</summary>
    private static List<FramingFloorCover> CollectFramingFloorCovers(RvtDocument document, Func<Element, bool> isHidden,
        double bottom, double cut, BuiltInCategory category = BuiltInCategory.OST_Floors, bool sloped = false)
    {
        var covers = new List<FramingFloorCover>();
        foreach (var floor in document.Elements)
        {
            if (floor.CategoryId != (int)category || isHidden(floor)
                || floor.Geometry is not { } geometry) continue;
            foreach (var face in geometry.Faces)
            {
                if (face is not { PlaneSurface: true, ExcludedFromTopPlan: false, Normal: [_, _, var up],
                        OuterVertices: { Count: >= 3 } outer }
                    || !(up > (sloped ? 1e-6 : 0.999999))
                    || !UsableWallRing(outer)
                    || (face.InnerLoops?.Count ?? 0) > (face.InnerVertices?.Count ?? 0)
                    || document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency is > 0)
                    continue;

                double height = sloped ? outer.Min(point => point[2]) : outer[0][2];
                if (height < bottom || height > cut || !sloped && outer.Any(point => Math.Abs(point[2] - height) > 1e-8)
                    || face.InnerVertices?.Any(hole => !UsableWallRing(hole)
                        || !sloped && hole.Any(point => Math.Abs(point[2] - height) > 1e-8)) == true)
                    continue;

                var rings = new List<List<(double X, double Y)>> { outer.Select(InPlan).ToList() };
                rings.AddRange((face.InnerVertices ?? []).Select(hole => hole.Select(InPlan).ToList()));
                covers.Add(new(floor.Id, height, rings));
            }
        }
        return covers;
    }

    private static List<FixtureFacet> CollectCaseworkCovers(RvtDocument document, int levelId,
        (double Bottom, double Cut, double Top) range, Func<Element, bool> isHidden)
    {
        var covers = new List<FixtureFacet>();
        foreach (var element in document.Elements)
        {
            if (element is not { CategoryId: (int)BuiltInCategory.OST_Casework, RootClassName: "FamilyInstance",
                    IsDiscovered: false, Geometry: { BrepSolids.Count: > 0, UnresolvedSymbol: false,
                        PlacedSymbolBox: false, PlacedSymbolClipped: false, UntriangulatedFaces: 0 } geometry }
                || isHidden(element) || !FurnitureInView(element, levelId, range)
                || geometry.BrepSolids.Any(solid => !solid.IsClosed)
                || geometry.Faces.Any(face => face.ExcludedFromTopPlan))
                continue;

            foreach (var face in geometry.Faces)
            {
                if (face is not { PlaneSurface: true, Normal: [_, _, > 0.999999], OuterVertices: [{ Length: 3 }, ..] ring }
                    || ring[0][2] < range.Bottom || ring[0][2] > range.Cut)
                    continue;
                int material = face.RenderStyleId ?? face.NestedRenderStyleId ?? 0;
                if (document.GetElement(material) is { } finish && (finish.SerializedMaterialTransparency is > 0
                    || finish.LookupParameter(BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY)?.Value is int and > 0))
                    continue;
                int start = covers.Count;
                if (!AddFacets(face, covers)) covers.RemoveRange(start, covers.Count - start);
            }
        }
        return covers;
    }

    private static void DrawFramingFills(PdfPage page, List<FramingProfile> profiles, List<FramingFloorCover> covers,
        Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip)
    {
        foreach (var profile in profiles.Where(profile => profile.Fill.HasValue).OrderBy(profile => profile.Height))
            DrawUncoveredPlanFill(page, profile.Ring, covers.Where(cover => cover.Height > profile.Height + 1e-8)
                .Select(cover => cover.Rings), profile.Fill!.Value, toX, toY, clip);
    }

    private static void DrawUncoveredPlanFill(PdfPage page, List<(double X, double Y)> ring,
        IEnumerable<List<List<(double X, double Y)>>> covers, PdfColor fill,
        Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip)
    {
        if (clip is { } bounds)
            ring = ElevationPrinter.ClipToWindow(ring, bounds.X0, bounds.X1, bounds.Y0, bounds.Y1);
        if (ring.Count < 3) return;

        var paper = OnPaper(ring);
        double left = ring.Min(point => point.X), right = ring.Max(point => point.X);
        double bottom = ring.Min(point => point.Y), top = ring.Max(point => point.Y);
        var blockers = covers.Where(cover => cover[0].Min(point => point.X) < right && cover[0].Max(point => point.X) > left
            && cover[0].Min(point => point.Y) < top && cover[0].Max(point => point.Y) > bottom).ToList();
        if (blockers.Count > 0)
        {
            page.BeginPolygonClip([paper]);
            foreach (var blocker in blockers)
                page.IntersectPolygonClip([paper, .. blocker.Select(OnPaper)]);
        }
        page.DrawPolyline(paper, 0, true, fill);
        if (blockers.Count > 0) page.EndClip();

        (double X, double Y)[] OnPaper(List<(double X, double Y)> ring) =>
            ring.Select(point => (toX(point.X), toY(point.Y))).ToArray();
    }

    private static bool FixtureProjectionCoversBody(PlanFixtureProjection projection, GeometryData geometry)
    {
        if (projection.Masks is not [{ Count: >= 3 } mask]) return false;
        // When the family hides every model face from above, the saved symbol owns the plan.
        // Its mask can be concave because it has no surviving model faces to cover.
        return geometry.Faces.All(face => face.ExcludedFromTopPlan)
            ? Math.Abs(SignedArea(mask.Select(InPlan).ToList())) >= 1e-8
            : TopMaskCoversBody(mask, geometry);
    }

    private static List<FixtureFacet> CollectFurnitureMaskCovers(RvtDocument document, int levelId,
        (double Bottom, double Cut, double Top) range, Func<Element, bool> isHidden)
    {
        var covers = new List<FixtureFacet>();
        foreach (var element in document.Elements)
        {
            if (element is not { CategoryId: (int)BuiltInCategory.OST_Furniture,
                    PlacedPlanFixtureGraphics.MediumProjection: { Masks: [var mask] } projection }
                || element.RootClassName == "FamilySymbol" || isHidden(element)
                || !FurnitureInView(element, levelId, range)
                || mask.Count < 3 || mask.Any(point => point.Length != 3 || !point.All(double.IsFinite)))
                continue;

            double height = mask[0][2];
            if (height < range.Bottom || height > range.Cut || mask.Any(point => Math.Abs(point[2] - height) > 1e-8)
                || element.Geometry is not { Faces.Count: > 0 } geometry
                || !geometry.Faces.Any(face => face.ExcludedFromTopPlan)
                || !FixtureProjectionCoversBody(projection, geometry))
                continue;

            AddFixtureFacet(mask, mask.Select(InPlan).ToList(), covers, -1, 0);
        }
        return covers;
    }

    private static bool TopMaskCoversBody(List<double[]> mask, GeometryData geometry, double[]? normal = null)
    {
        var ring = mask.Select(InPlan).ToList();
        double area = SignedArea(ring);
        if (Math.Abs(area) < 1e-8) return false;
        if (area < 0) ring.Reverse();

        // A convex mask contains the full projection of a face when it contains its vertices.
        for (int i = 0; i < ring.Count; i++)
            if (Side(ring[i], ring[(i + 1) % ring.Count], ring[(i + 2) % ring.Count]) < -1e-7)
                return false;
        return geometry.Faces.Where(face => !face.ExcludedFromTopPlan)
            .All(face => face.OuterVertices is { Count: >= 3 } vertices && vertices.All(point =>
            {
                double top = mask[0][2];
                if (normal is [var nx, var ny, var nz])
                    top -= ((point[0] - mask[0][0]) * nx + (point[1] - mask[0][1]) * ny) / nz;
                if (!(point[2] <= top + 1e-7)) return false;
                var xy = InPlan(point);
                for (int i = 0; i < ring.Count; i++)
                    if (Side(ring[i], ring[(i + 1) % ring.Count], xy) < -1e-7) return false;
                return true;
            }));

        static double Side((double X, double Y) a, (double X, double Y) b, (double X, double Y) point) =>
            (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
    }

    internal static void DrawFixtureLines(PdfPage page, RvtDocument? document,
        List<(double X1, double Y1, double X2, double Y2, int StyleId)> lines,
        double scale, double fallbackWidth, Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip, double dashProjection = 1)
    {
        foreach (var group in lines.GroupBy(line => line.StyleId))
        {
            var color = new PdfColor(0, 0, 0);
            double pen = fallbackWidth;
            double[]? dashes = null;
            if (document?.RawData.GraphicsStylePens?.TryGetValue(group.Key, out var style) == true && style.GStyleType == 1)
            {
                color = new PdfColor((style.Color & 255) / 255d, ((style.Color >> 8) & 255) / 255d,
                    ((style.Color >> 16) & 255) / 255d);
                if (document.RawData.PenWidthTable is { } widths
                    && PenWidths.TryPenWidth(widths, style.PenNumber, (int)Math.Round(scale), out double savedWidth))
                    pen = savedWidth;
                if (LinePatterns.TryGetPatternDashes(document, style.LinePatternId, out var savedDashes))
                    dashes = savedDashes;
            }
            foreach (var (x1, y1, x2, y2, _) in group)
            {
                double a = x1, b = y1, c = x2, d = y2;
                if (clip is { } bounds && !ElevationPrinter.ClipSegment(a, b, c, d,
                    bounds.X0, bounds.Y0, bounds.X1, bounds.Y1, out a, out b, out c, out d))
                    continue;
                if (dashes != null)
                {
                    double lengthPoints = Math.Sqrt((c - a) * (c - a) + (d - b) * (d - b)) / scale * 72 / 25.4;
                    var fitted = LinePatterns.FitEndpointDashes(lengthPoints / dashProjection, dashes);
                    if (dashProjection != 1)
                        fitted = fitted.Select(value => value * dashProjection).ToArray();
                    page.SetDashPoints(fitted);
                }
                page.DrawLine(toX(a), toY(b), toX(c), toY(d), pen, color);
                if (dashes != null) page.ResetDash();
            }
        }
    }

    private static List<FurnitureFace> FurnitureFaces(IEnumerable<GeoFace> faces)
    {
        var result = new List<FurnitureFace>();
        foreach (var face in faces)
        {
            if (face.OuterVertices is not { Count: >= 3 } vertices || Project(vertices, true) is not { } outer) continue;
            var holes = new List<List<(double X, double Y)>>();
            foreach (var inner in face.InnerVertices ?? [])
                if (Project(inner, false) is { } hole) holes.Add(hole);
            result.Add(new(outer, holes, outer.Min(p => p.X), outer.Max(p => p.X),
                outer.Min(p => p.Y), outer.Max(p => p.Y), face));
        }
        return result;

        static List<(double X, double Y)>? Project(List<double[]> vertices, bool isOuter)
        {
            if (vertices.Count < 3 || vertices.Any(v => v.Length < 2 || !(Math.Abs(v[0]) < 1e6 && Math.Abs(v[1]) < 1e6)))
                return null;
            var points = vertices.Select(v => (X: v[0] * FeetToMillimetres, Y: v[1] * FeetToMillimetres)).ToList();
            double area = SignedArea(points);
            if (Math.Abs(area) < 1e-8) return null;
            if ((area > 0) != isOuter) points.Reverse();
            return points;
        }
    }

    // shortcut: the silhouette stroke uses a 5 mm grid; the opaque fill uses the projected face rings.
    private static List<(double X1, double Y1, double X2, double Y2)> SilhouetteLines(
        List<FurnitureFace> faces, double cell)
    {
        if (faces.Count == 0) return [];
        double x0 = faces.Min(face => face.MinX), x1 = faces.Max(face => face.MaxX);
        double y0 = faces.Min(face => face.MinY), y1 = faces.Max(face => face.MaxY);
        int nx = (int)Math.Ceiling((x1 - x0) / cell) + 1;
        int ny = (int)Math.Ceiling((y1 - y0) / cell) + 1;
        if (nx < 1 || ny < 1 || (long)nx * ny > 400_000) return [];
        var inside = new bool[nx, ny];
        foreach (var face in faces)
        {
            int startX = Math.Max(0, (int)Math.Floor((face.MinX - x0) / cell));
            int startY = Math.Max(0, (int)Math.Floor((face.MinY - y0) / cell));
            int endX = Math.Min(nx - 1, (int)Math.Floor((face.MaxX - x0) / cell));
            int endY = Math.Min(ny - 1, (int)Math.Floor((face.MaxY - y0) / cell));
            for (int i = startX; i <= endX; i++)
                for (int j = startY; j <= endY; j++)
                {
                    if (inside[i, j]) continue;
                    double cx = x0 + (i + 0.5) * cell, cy = y0 + (j + 0.5) * cell;
                    inside[i, j] = PointInPolygon(cx, cy, face.Outer)
                        && !face.Holes.Any(hole => PointInPolygon(cx, cy, hole));
                }
        }
        var lines = new List<(double X1, double Y1, double X2, double Y2)>();
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                if (!inside[i, j]) continue;
                double left = x0 + i * cell, right = left + cell;
                double bottom = y0 + j * cell, top = bottom + cell;
                if (i == 0 || !inside[i - 1, j]) lines.Add((left, bottom, left, top));
                if (i == nx - 1 || !inside[i + 1, j]) lines.Add((right, bottom, right, top));
                if (j == 0 || !inside[i, j - 1]) lines.Add((left, bottom, right, bottom));
                if (j == ny - 1 || !inside[i, j + 1]) lines.Add((left, top, right, top));
            }
        return lines;
    }
}
