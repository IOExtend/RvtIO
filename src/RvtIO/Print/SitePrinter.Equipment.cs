using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class SitePrinter
{
    private static PlanFixtureProjection? CollectEquipment(RvtDocument document, int viewId,
        double bottom, double cut, IReadOnlySet<int>? hidden, Dictionary<int, List<GeoFace>> addedCasters,
        out HashSet<int> shadowCasters, out List<List<double[]>> shadowMasks)
    {
        shadowCasters = [];
        shadowMasks = [];
        int? detail = document.GetElement(viewId)?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value as int?;
        if (detail is not (1 or 2)) return null;

        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        var lines = new List<StyledModelLine>();
        var masks = new List<List<double[]>>();
        foreach (var element in document.Elements)
        {
            bool plumbing = element.CategoryId == (int)BuiltInCategory.OST_PlumbingFixtures;
            if (element.CategoryId is not ((int)BuiltInCategory.OST_ElectricalEquipment or (int)BuiltInCategory.OST_Site
                    or (int)BuiltInCategory.OST_PlumbingFixtures)
                || element.IsDiscovered || element.SerializedUnplacedOwnerId is > 0
                || element.NativeIsSymbol == true || element.RootClassIs("FamilySymbol")
                || element.OwnerViewId is > 0 && element.OwnerViewId != viewId
                || hidden?.Contains(element.Id) == true || hiddenCategories?.Contains(element.CategoryId.Value) == true
                || element.BoundingBox is not { Length: 6 } box || !(box[5] >= bottom && box[5] <= cut)
                || element.PlacedPlanFixtureGraphics is not { } graphics)
                continue;

            var projection = detail == 1 ? graphics.CoarseProjection : graphics.MediumProjection;
            if (projection == null) continue;
            // A line-only plumbing symbol can stay in range while its body extends below it.
            bool fullyInRange = box[2] >= bottom;
            if (!fullyInRange && (!plumbing || projection.Masks.Count != 0 || !double.IsFinite(box[2]))) continue;
            var visibleLines = projection.Lines.Where(line =>
                (fullyInRange || InRange(line.Start) && InRange(line.End))
                && (document.RawData.GraphicsStylePens?.TryGetValue(line.StyleId, out var style) != true
                    || hiddenCategories?.Contains(style.CategoryId) != true)).ToArray();
            if (visibleLines.Length == 0) continue;
            lines.AddRange(visibleLines);
            masks.AddRange(projection.Masks);
            if (element.CategoryId == (int)BuiltInCategory.OST_ElectricalEquipment)
                shadowMasks.AddRange(projection.Masks);
            if (element.CategoryId == (int)BuiltInCategory.OST_Site) shadowCasters.Add(element.Id);
            if (plumbing && projection.Masks.Count == 0 && element.Geometry is { } geometry)
            {
                var visibleFaces = geometry.Faces.Where(face => !face.ExcludedFromTopPlan && face.GeometryNode >= 0).ToList();
                if (visibleFaces.Count > 0) addedCasters.Add(element.Id, visibleFaces);
            }
        }
        return lines.Count == 0 ? null : new(lines, masks);

        bool InRange(double[] point) => point[2] >= bottom && point[2] <= cut;
    }

    private static void DrawEquipment(PdfPage page, RvtDocument document, SiteGraphics graphics, ViewCropFrame? basis,
        double scale, Func<double, double> toX, Func<double, double> toY)
    {
        var equipment = graphics.Equipment!;
        var masks = new List<List<(double X, double Y)>>();
        var groundMasks = new List<List<(double X, double Y)>>();
        var elevatedMasks = new List<(List<(double X, double Y)> Ring, List<List<(double X, double Y)>> Shadows)>();
        foreach (var mask in equipment.Masks)
        {
            var ring = mask.Select(point =>
            {
                var (x, y) = InView(point);
                return (toX(x), toY(y));
            }).ToList();
            double area = PlanPrinter.SignedArea(ring);
            if (!double.IsFinite(area) || Math.Abs(area) < 1e-9) continue;
            if (area < 0) ring.Reverse();
            masks.Add(ring);
            if (graphics.EquipmentShadows.TryGetValue(mask, out var shadows)) elevatedMasks.Add((ring, shadows));
            else groundMasks.Add(ring);
        }
        if (masks.Count > 0)
        {
            page.FillPolygonUnion(masks, 1);
            DrawShadow(groundMasks, graphics.GroundShadows);
            foreach (var (ring, shadows) in elevatedMasks)
                DrawShadow([ring], shadows);
        }

        var lines = equipment.Lines.Select(line =>
        {
            var (ax, ay) = InView(line.Start);
            var (bx, by) = InView(line.End);
            return (ax, ay, bx, by, line.StyleId);
        }).ToList();
        PlanPrinter.DrawFixtureLines(page, document, lines, scale, 0.1, toX, toY, null);

        void DrawShadow(IReadOnlyList<List<(double X, double Y)>> clips,
            IReadOnlyList<List<(double X, double Y)>> shadows)
        {
            if (clips.Count == 0 || shadows.Count == 0) return;
            page.BeginPolygonClip(clips, evenOdd: false);
            page.FillPolygonUnion(shadows.Select(ring => ring.Select(p => (toX(p.X), toY(p.Y))).ToList()),
                graphics.ShadowGray);
            page.EndClip();
        }

        (double X, double Y) InView(double[] point) => basis == null
            ? (point[0] * FeetToMillimetres, point[1] * FeetToMillimetres)
            : ((point[0] * basis.Right[0] + point[1] * basis.Right[1]) * FeetToMillimetres,
                (point[0] * basis.Up[0] + point[1] * basis.Up[1]) * FeetToMillimetres);
    }
}
