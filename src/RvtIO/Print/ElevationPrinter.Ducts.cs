using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private sealed record ElectricalDuctGraphics(List<CollectedEdge> Edges,
        HashSet<int> ReplacedBodies, Dictionary<int, GeometryData> Caps);

    private static ElectricalDuctGraphics CollectElectricalDucts(RvtDocument document,
        double[] horizontal, double[] vertical, double[] look, double near, double far, int scale,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories, bool endsOnly = false)
    {
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        const int fittings = (int)BuiltInCategory.OST_DuctFitting;
        const int flexDucts = (int)BuiltInCategory.OST_FlexDuctCurves;
        const int rise = (int)BuiltInCategory.OST_DuctCurvesRiseDrop;
        const int drop = (int)BuiltInCategory.OST_DuctCurvesDrop;
        const int trays = (int)BuiltInCategory.OST_CableTray;
        const double tolerance = 1e-7;
        double clearance = (document.RawData.DuctFittingAnnotationSize ?? 0) * scale / 2;
        if (!double.IsFinite(clearance)) clearance = 0;
        var edges = new List<CollectedEdge>();
        var replaced = new HashSet<int>();
        var caps = new Dictionary<int, GeometryData>();
        var h = Pt3.From(horizontal);
        var v = Pt3.From(vertical);
        var d = Pt3.From(look);
        double curveTolerance = 0.01 * Math.Max(scale, 1);
        double reach = 0;
        foreach (var element in document.Elements)
        {
            if (!Visible(element) || endsOnly && element.CategoryId is not (ducts or trays)) continue;
            reach = 0;

            if (element is { CategoryId: flexDucts, FlexDuctAxisNodes: { } nodes })
            {
                for (int i = 1; i < nodes.Length; i++)
                {
                    var startNode = nodes[i - 1];
                    var endNode = nodes[i];
                    double thirdSpan = (endNode[0] - startNode[0]) / 3;
                    var a = ProjectNode(startNode, 1);
                    var b = a + ProjectNode(startNode, 4) * thirdSpan;
                    var e = ProjectNode(endNode, 1);
                    var c = e - ProjectNode(endNode, 4) * thirdSpan;
                    if (a.IsFinite && b.IsFinite && c.IsFinite && e.IsFinite)
                        FlexAxis(a, b, c, e, 0);
                }
                replaced.Add(element.Id);
                continue;
            }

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

            bool tray = element.CategoryId == trays;
            if ((tray ? element.CarrierStrokes : element.CategoryId == ducts ? element.MechanicalPlanStrokes : null)
                is not [var axis]) continue;
            var start = OnView(axis.Start);
            var end = OnView(axis.End);
            if (start.Depth > end.Depth) (start, end) = (end, start);
            // A run parallel to the view plane that the cutting plane passes through keeps its single line: the axis
            // lies in front of the plane, within the body's own depth.
            if (end.Depth - start.Depth <= tolerance && element.BoundingBox is { Length: 6 } body)
            {
                var depths = new[] { 0, 3 }.SelectMany(x => new[] { 1, 4 }.SelectMany(y => new[] { 2, 5 }
                    .Select(z => Project([body[x], body[y], body[z]], look)))).ToList();
                reach = (depths.Max() - depths.Min()) / 2;
            }
            if (!double.IsFinite(start.Depth) || !double.IsFinite(end.Depth)
                || start.Depth > far || end.Depth + reach < near)
                continue;

            double width = Math.Abs(end.X - start.X), height = Math.Abs(end.Y - start.Y);
            if (end.Depth - start.Depth <= tolerance && width + height > tolerance)
            {
                if (endsOnly) continue;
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
            bool cutEnd = start.Depth < near - tolerance;
            // Where the other trays keep their bodies, only a tray the section cuts is marked.
            if (endsOnly && tray && !cutEnd) continue;
            int category = tray ? (int)BuiltInCategory.OST_CableTrayRiseDrop : cutEnd ? rise : drop;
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
            // The outline and the diagonals print in the line style of the rise or drop symbol, with its own color and
            // line pattern.
            int symbolStyle = document.RawData.GraphicsStylePens?.FirstOrDefault(entry => entry.Value is
                { OwnerId: -1, GStyleType: 1 } && entry.Value.CategoryId == category).Key ?? 0;
            Edge(p0, p1, category, symbolStyle);
            Edge(p1, p2, category, symbolStyle);
            Edge(p2, p3, category, symbolStyle);
            Edge(p3, p0, category, symbolStyle);
            // The system type a duct stores names its symbol, also when the duct belongs to no system. A cable tray
            // has the full cross. A duct without a readable symbol has the cross when its flow is resolved.
            int? symbol = tray || element.SerializedCurveSystemTypeId is not int systemType ? null
                : document.GetElement(systemType)?.LookupParameter(BuiltInParameter.RBS_SYSTEM_RISEDROP_PARAM)?.Value as int?;
            var (slash, backslash) = symbol switch
            {
                0 or 1 or 10 => (false, false), // no symbol, outline, filled outline
                2 or 3 => (true, true), // cross
                4 or 5 => (true, false), // slash
                6 or 7 => (false, true), // backslash
                _ => (true, tray || element.SerializedConnectorGraph?.Any(port => port.Direction is 1 or 2) == true),
            };
            if (slash) Edge(p0, p2, category, symbolStyle);
            if (backslash) Edge(p1, p3, category, symbolStyle);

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

        // The Coarse lines of cable trays come from CollectCableCarriers; only their cut ends are marked here.
        bool Visible(Element element) => (element.CategoryId is ducts or fittings or flexDucts
                || endsOnly && element.CategoryId == trays)
            && !element.IsDiscovered && element.NativeIsSymbol != true && !element.RootClassIs("FamilySymbol")
            && hiddenElements?.Contains(element.Id) != true
            && hiddenCategories?.Contains(element.CategoryId.Value) != true;

        (double X, double Y, double Depth) OnView(double[] point) =>
            (Project(point, horizontal), Project(point, vertical), Project(point, look));

        Pt3 ProjectNode(double[] node, int offset)
        {
            var point = new Pt3(node[offset], node[offset + 1], node[offset + 2]);
            return new(point.Dot(h) * FeetToMillimetres, point.Dot(v) * FeetToMillimetres,
                point.Dot(d) * FeetToMillimetres);
        }

        void FlexAxis(Pt3 a, Pt3 b, Pt3 c, Pt3 end, int depth)
        {
            if (Math.Min(Math.Min(a.Z, b.Z), Math.Min(c.Z, end.Z)) > far
                || Math.Max(Math.Max(a.Z, b.Z), Math.Max(c.Z, end.Z)) < near) return;
            // Compare the control points to the chord's cubic controls to bound the error in all three axes.
            var third = (end - a) / 3;
            if (depth == 12 || Math.Max((b - a - third).Norm, (c - end + third).Norm) <= curveTolerance)
            {
                Edge((a.X, a.Y, a.Z), (end.X, end.Y, end.Z), flexDucts);
                return;
            }

            var ab = (a + b) * 0.5;
            var bc = (b + c) * 0.5;
            var ce = (c + end) * 0.5;
            var left = (ab + bc) * 0.5;
            var right = (bc + ce) * 0.5;
            var middle = (left + right) * 0.5;
            FlexAxis(a, ab, left, middle, depth + 1);
            FlexAxis(middle, right, ce, end, depth + 1);
        }

        void Edge((double X, double Y, double Depth) a, (double X, double Y, double Depth) b, int category,
            int style = 0)
        {
            if (a.Depth > b.Depth) (a, b) = (b, a);
            if (b.Depth < near - tolerance && b.Depth + reach >= near) a.Depth = b.Depth = near;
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
