using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    // The saved one-line drop type whose symbol is a plain circle.
    internal const int CircleDropSymbol = 10;

    internal sealed record ConduitGraphics(List<CollectedEdge> Edges, HashSet<int> ReplacedBodies,
        List<(List<(double X, double Y)> Ring, double Depth, int Conduit)> DropSymbols);

    /// <summary>A Coarse view draws each conduit as its location line and each conduit fitting as the lines its family
    /// shows below Fine detail, projected into the view. A conduit that runs away from the viewer out of a fitting gets
    /// the drop symbol at its near end, which hides the conduit lines under it.</summary>
    internal static ConduitGraphics CollectConduits(RvtDocument document,
        double[] horizontal, double[] vertical, double[] look, double near, double far, int scale,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories)
    {
        const int conduits = (int)BuiltInCategory.OST_Conduit;
        const int fittings = (int)BuiltInCategory.OST_ConduitFitting;
        const int drop = (int)BuiltInCategory.OST_ConduitDrop;
        const double shortest = 1e-3;
        var edges = new List<CollectedEdge>();
        var replaced = new HashSet<int>();
        var visible = document.Elements.Where(element => element.CategoryId is conduits or fittings
            && element.ConduitStrokes != null && Visible(element)).ToList();
        double radius = document.RawData.ConduitDropSymbol is { Type: CircleDropSymbol } symbol
            && hiddenCategories?.Contains(drop) != true ? symbol.PaperSize * scale / 2 * FeetToMillimetres : 0;
        var discs = new List<(double X, double Y, double Depth, int Conduit, int Fitting)>();
        foreach (var conduit in visible)
        {
            if (!(radius > 0) || conduit.CategoryId != conduits || conduit.ConduitStrokes is not [var axis]
                || Length(axis) > shortest) continue;
            double start = Project(axis.Start, look), end = Project(axis.End, look);
            if (Math.Abs(end - start) <= shortest) continue;
            double head = Math.Min(start, end);
            if (head < near - 1e-6 || head > far + 1e-6
                || Neighbour(conduit, start < end ? 0 : 1)
                    is not { CategoryId: fittings, ConduitLinesReplaceBody: true } fitting
                || fitting.ConduitStrokes?.Any(stroke => Length(stroke) > shortest) != true) continue;
            var point = start < end ? axis.Start : axis.End;
            discs.Add((Project(point, horizontal), Project(point, vertical), head, conduit.Id, fitting.Id));
            replaced.Add(conduit.Id);
        }

        foreach (var element in visible)
            foreach (var stroke in element.ConduitStrokes!)
            {
                if (Length(stroke) <= shortest) continue;
                // The part of the line between the section plane and the far clip.
                double start = Project(stroke.Start, look), sink = Project(stroke.End, look) - start;
                double from = 0, to = 1;
                if (Math.Abs(sink) > 1e-6)
                {
                    double atNear = (near - start) / sink, atFar = (far - start) / sink;
                    from = Math.Max(0, Math.Min(atNear, atFar));
                    to = Math.Min(1, Math.Max(atNear, atFar));
                }
                else if (start < near - 1e-6 || start > far + 1e-6) continue;
                if (to - from <= 1e-9) continue;
                if (element.ConduitLinesReplaceBody) replaced.Add(element.Id);
                if (document.RawData.GraphicsStylePens?.GetValueOrDefault(stroke.StyleId) is { GStyleType: 1 } pen
                    && hiddenCategories?.Contains(pen.CategoryId) == true) continue;
                double x = Project(stroke.Start, horizontal), y = Project(stroke.Start, vertical);
                double dx = Project(stroke.End, horizontal) - x, dy = Project(stroke.End, vertical) - y;
                // A line running into the view is hidden stretch by stretch, from the depth it has at each point.
                double run = dx * dx + dy * dy, slope = sink / run;
                var depth = Math.Abs(sink) <= 1e-6 ? null : new FaceDepth(slope * dx, slope * dy,
                    start - slope * (dx * x + dy * y), Math.Min(start + sink * from, start + sink * to),
                    Math.Max(start + sink * from, start + sink * to));
                List<(double From, double To)> spans = [(from, to)];
                foreach (var disc in discs)
                    if (element.Id == disc.Conduit || element.Id == disc.Fitting
                        || Math.Min(start, start + sink) >= disc.Depth - 1e-6)
                        spans = OutsideDisc(spans, x - disc.X, y - disc.Y, dx, dy, radius);
                foreach (var (a, b) in spans)
                    Add(x + dx * a, y + dy * a, x + dx * b, y + dy * b, start + sink * a, start + sink * b,
                        element.CategoryId!.Value, depth);
            }

        var symbols = new List<(List<(double X, double Y)> Ring, double Depth, int Conduit)>();
        foreach (var disc in discs)
        {
            const int steps = 48;
            var ring = Enumerable.Range(0, steps).Select(i => (X: disc.X + radius * Math.Cos(2 * Math.PI * i / steps),
                Y: disc.Y + radius * Math.Sin(2 * Math.PI * i / steps))).ToList();
            symbols.Add((ring, disc.Depth, disc.Conduit));
            for (int i = 0; i < steps; i++)
                Add(ring[i].X, ring[i].Y, ring[(i + 1) % steps].X, ring[(i + 1) % steps].Y, disc.Depth, disc.Depth, drop);
        }
        return new(edges, replaced, symbols);

        bool Visible(Element element) =>
            !element.IsDiscovered && element.NativeIsSymbol != true && !element.RootClassIs("FamilySymbol")
            && hiddenElements?.Contains(element.Id) != true
            && element.CategoryId is int category && hiddenCategories?.Contains(category) != true;

        double Length(StyledModelLine line) => double.Hypot(
            Project(line.End, horizontal) - Project(line.Start, horizontal),
            Project(line.End, vertical) - Project(line.Start, vertical));

        Element? Neighbour(Element owner, int index) =>
            owner.SerializedConnectorGraph?.Where(port => port.Index == index).ToArray() is [var port]
                && port.Refs.Where(link => link.Type == 1 && link.Id != owner.Id).ToArray() is [var peer]
                && document.GetElement(peer.Id) is { } element && Visible(element) ? element : null;

        void Add(double x1, double y1, double x2, double y2, double startDepth, double endDepth, int category,
            FaceDepth? along = null) =>
            edges.Add(new CollectedEdge(x1, y1, x2, y2, Math.Min(startDepth, endDepth), (startDepth + endDepth) / 2,
                -1, -1, 0, 0, 0, 0, CategoryId: category, NearDepth: Math.Min(startDepth, endDepth))
            { EdgeDepth = along });
    }

    // The parts of the spans of the line from (x, y) along (dx, dy) that lie outside a circle at the origin.
    private static List<(double From, double To)> OutsideDisc(List<(double From, double To)> spans,
        double x, double y, double dx, double dy, double radius)
    {
        double a = dx * dx + dy * dy, b = 2 * (x * dx + y * dy), c = x * x + y * y - radius * radius;
        double root = b * b - 4 * a * c;
        if (!(a > 0) || !(root > 0)) return spans;
        double enter = (-b - Math.Sqrt(root)) / (2 * a), leave = (-b + Math.Sqrt(root)) / (2 * a);
        var outside = new List<(double From, double To)>();
        foreach (var (from, to) in spans)
        {
            if (Math.Min(to, enter) - from > 1e-9) outside.Add((from, Math.Min(to, enter)));
            if (to - Math.Max(from, leave) > 1e-9) outside.Add((Math.Max(from, leave), to));
        }
        return outside;
    }

    // An ambient-lit shaded view prints a flat fill facing the viewer lighter than its colour: 127 comes out as 197.
    internal static PdfColor DropSymbolFill(int rgb, bool ambientLit)
    {
        double Channel(int component) => (ambientLit ? Math.Min(255, component * 197d / 127) : component) / 255;
        return new(Channel(rgb & 255), Channel((rgb >> 8) & 255), Channel((rgb >> 16) & 255));
    }
}
