using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private sealed record ElectricalDuctGraphics(List<CollectedEdge> Edges,
        HashSet<int> ReplacedBodies, Dictionary<int, GeometryData> Caps);

    private static ElectricalDuctGraphics CollectElectricalDucts(RvtDocument document,
        double[] horizontal, double[] vertical, double[] look, double near, double far, int scale,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories)
    {
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        const int fittings = (int)BuiltInCategory.OST_DuctFitting;
        const int rise = (int)BuiltInCategory.OST_DuctCurvesRiseDrop;
        const int drop = (int)BuiltInCategory.OST_DuctCurvesDrop;
        const double tolerance = 1e-7;
        double clearance = (document.RawData.DuctFittingAnnotationSize ?? 0) * scale / 2;
        if (!double.IsFinite(clearance)) clearance = 0;
        var edges = new List<CollectedEdge>();
        var replaced = new HashSet<int>();
        var caps = new Dictionary<int, GeometryData>();
        foreach (var element in document.Elements)
        {
            if (!Visible(element)) continue;

            if (element is { CategoryId: fittings, MechanicalPlanStrokes: { Count: > 0 } strokes })
            {
                foreach (var stroke in strokes)
                {
                    int style = 0;
                    if (document.RawData.GraphicsStylePens?.GetValueOrDefault(stroke.StyleId) is { GStyleType: 1 } pen)
                    {
                        if (hiddenCategories?.Contains(pen.CategoryId) == true) continue;
                        style = stroke.StyleId;
                    }
                    Edge(OnView(stroke.Start), OnView(stroke.End), fittings, style);
                }
                replaced.Add(element.Id);
                continue;
            }

            if (element is not { CategoryId: ducts, MechanicalPlanStrokes: [var axis] }) continue;
            var start = OnView(axis.Start);
            var end = OnView(axis.End);
            if (start.Depth > end.Depth) (start, end) = (end, start);
            if (!double.IsFinite(start.Depth) || !double.IsFinite(end.Depth)
                || start.Depth > far || end.Depth < near)
                continue;

            double width = Math.Abs(end.X - start.X), height = Math.Abs(end.Y - start.Y);
            if (end.Depth - start.Depth <= tolerance && width + height > tolerance)
            {
                var joinedStart = AdjustDuctEnd(document, element, 0, axis.Start, axis.End, clearance, Visible,
                    out var startTap);
                var joinedEnd = AdjustDuctEnd(document, element, 1, axis.End, axis.Start, clearance, Visible,
                    out var endTap);
                if (Project(DuctDelta(joinedEnd, joinedStart), DuctDelta(axis.End, axis.Start), 1) > 0)
                    Edge(OnView(joinedStart), OnView(joinedEnd), ducts);
                foreach (var stroke in startTap ?? []) Edge(OnView(stroke.Start), OnView(stroke.End), ducts);
                foreach (var stroke in endTap ?? []) Edge(OnView(stroke.Start), OnView(stroke.End), ducts);
                replaced.Add(element.Id);
                continue;
            }

            if (width + height > tolerance || element.Geometry == null) continue;
            int category = start.Depth < near - tolerance ? rise : drop;
            if (hiddenCategories?.Contains(category) == true)
            {
                replaced.Add(element.Id);
                continue;
            }

            if (element.Geometry.Faces.Where(face => face is
                    { PlaneSurface: true, OuterVertices.Count: 4, InnerLoops: not { Count: > 0 },
                        InnerVertices: not { Count: > 0 } }
                    && Project(face.Normal, look, 1) < -1 + tolerance
                    && face.OuterVertices!.All(point => Math.Abs(Project(point, look) - start.Depth) <= tolerance))
                .Take(2).ToArray() is not [var cap])
                continue;

            var corners = cap.OuterVertices!.Select(OnView).ToArray();
            double left = corners.Min(point => point.X), right = corners.Max(point => point.X);
            double bottom = corners.Min(point => point.Y), top = corners.Max(point => point.Y);
            if (!(right - left > tolerance && top - bottom > tolerance)
                || !HasCorner(left, bottom) || !HasCorner(left, top)
                || !HasCorner(right, bottom) || !HasCorner(right, top))
                continue;

            double depth = Math.Max(start.Depth, near);
            var p0 = (left, bottom, depth);
            var p1 = (right, bottom, depth);
            var p2 = (right, top, depth);
            var p3 = (left, top, depth);
            Edge(p0, p1, category);
            Edge(p1, p2, category);
            Edge(p2, p3, category);
            Edge(p3, p0, category);
            Edge(p0, p2, category);
            // Ducts with resolved flow have the full cross. An unassigned run uses the common diagonal.
            if (element.SerializedConnectorGraph?.Any(port => port.Direction is 1 or 2) == true)
                Edge(p1, p3, category);

            double shift = (depth - start.Depth) / FeetToMillimetres;
            var ring = cap.OuterVertices!.Select(point => new[]
            {
                point[0] + shift * look[0], point[1] + shift * look[1], point[2] + shift * look[2],
            }).ToList();
            caps.Add(element.Id, new GeometryData
            {
                Faces = [new GeoFace(ring[0], cap.Normal)
                {
                    PlaneSurface = true,
                    OuterVertices = ring,
                    RenderStyleId = cap.RenderStyleId,
                    NestedRenderStyleId = cap.NestedRenderStyleId,
                    PolyMeshStyle = cap.PolyMeshStyle,
                }],
            });

            bool HasCorner(double x, double y) =>
                corners.Any(point => Math.Abs(point.X - x) <= tolerance && Math.Abs(point.Y - y) <= tolerance);
        }
        return new(edges, replaced, caps);

        bool Visible(Element element) => element.CategoryId is ducts or fittings
            && !element.IsDiscovered && element.NativeIsSymbol != true && !element.RootClassIs("FamilySymbol")
            && hiddenElements?.Contains(element.Id) != true
            && hiddenCategories?.Contains(element.CategoryId.Value) != true;

        (double X, double Y, double Depth) OnView(double[] point) =>
            (Project(point, horizontal), Project(point, vertical), Project(point, look));

        void Edge((double X, double Y, double Depth) a, (double X, double Y, double Depth) b, int category,
            int style = 0)
        {
            if (a.Depth > b.Depth) (a, b) = (b, a);
            if (a.Depth > far + tolerance || b.Depth < near - tolerance) return;
            double from = Math.Max(a.Depth, near), to = Math.Min(b.Depth, far);
            double span = b.Depth - a.Depth;
            double t0 = span > tolerance ? (from - a.Depth) / span : 0;
            double t1 = span > tolerance ? (to - a.Depth) / span : 1;
            double dx = b.X - a.X, dy = b.Y - a.Y;
            if ((Math.Abs(dx) + Math.Abs(dy)) * (t1 - t0) <= tolerance) return;
            double mid = (from + to) / 2;
            edges.Add(new CollectedEdge(a.X + t0 * dx, a.Y + t0 * dy, a.X + t1 * dx, a.Y + t1 * dy,
                mid, mid, -1, -1, 0, 0, 0, 0, CategoryId: category, NearDepth: from) { ViewLineStyleId = style });
        }
    }
}
