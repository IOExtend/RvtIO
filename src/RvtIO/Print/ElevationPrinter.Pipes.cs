using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal sealed record ElectricalPipeGraphics(List<CollectedEdge> Edges, HashSet<int> ReplacedBodies);

    // A Fine view draws the center line of each pipe along its axis, over the body of the pipe. A pipe seen end-on
    // gets a cross there instead, each arm of it one nominal diameter long. A shaded view prints the line over a body
    // as a hairline; the crosses keep the pen of their style.
    private static List<CollectedEdge> CollectPipeCenterLines(RvtDocument document,
        double[] horizontal, double[] vertical, double[] look, double near, double far,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories, bool shaded)
    {
        const int pipes = (int)BuiltInCategory.OST_PipeCurves;
        const int centerLines = (int)BuiltInCategory.OST_PipeCurvesCenterLine;
        var edges = new List<CollectedEdge>();
        if (hiddenCategories?.Contains(pipes) == true || hiddenCategories?.Contains(centerLines) == true
            || document.RawData.GraphicsStylePens?.FirstOrDefault(entry =>
                entry.Value is { CategoryId: centerLines, OwnerId: -1, GStyleType: 1 }).Key is not (> 0 and var style))
            return edges;
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != pipes || element.IsDiscovered || element.NativeIsSymbol == true
                || element.RootClassIs("FamilySymbol") || hiddenElements?.Contains(element.Id) == true
                || element.MechanicalPlanStrokes is not [var axis]
                || element.LookupParameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Value
                    is not (double nominal and > 0))
                continue;
            double x1 = Project(axis.Start, horizontal), y1 = Project(axis.Start, vertical);
            double x2 = Project(axis.End, horizontal), y2 = Project(axis.End, vertical);
            double start = Project(axis.Start, look), end = Project(axis.End, look);
            double dx = x2 - x1, dy = y2 - y1, run = Math.Sqrt(dx * dx + dy * dy), sink = end - start;
            if (run > 1e-4)
            {
                // The part of the axis between the section plane and the far clip.
                double from = 0, to = 1;
                if (Math.Abs(sink) > 1e-6)
                {
                    double atNear = (near - start) / sink, atFar = (far - start) / sink;
                    from = Math.Max(0, Math.Min(atNear, atFar));
                    to = Math.Min(1, Math.Max(atNear, atFar));
                }
                else if (start < near - 1e-6 || start > far + 1e-6) continue;
                if (to - from <= 1e-9) continue;
                double outer = element.LookupParameter(BuiltInParameter.RBS_PIPE_OUTER_DIAMETER)?.Value
                    is double diameter and > 0 ? diameter : nominal;
                double radius = outer / 2 * FeetToMillimetres;
                // In front of the pipe's own surface, which would otherwise hide the line. Along the line of sight that
                // surface stands farther from the axis the more the pipe runs into the view, yet never more than a
                // radius in front of the nearer end.
                double front = radius * Math.Sqrt(run * run + sink * sink) / run + 1;
                double slopeX = sink * dx / (run * run), slopeY = sink * dy / (run * run);
                double nearest = Math.Max(Math.Min(start + sink * from, start + sink * to) - front,
                    Math.Min(start, end) - radius - 1);
                var depth = new FaceDepth(slopeX, slopeY, start - front - slopeX * x1 - slopeY * y1, nearest,
                    Math.Max(nearest, Math.Max(start + sink * from, start + sink * to) - front));
                double ax = x1 + dx * from, ay = y1 + dy * from, bx = x1 + dx * to, by = y1 + dy * to;
                Add(ax, ay, bx, by, depth.At(ax, ay), depth.At(bx, by), depth, shaded);
                continue;
            }
            double head = Math.Max(near, Math.Min(start, end));
            if (head > Math.Max(start, end) + 1e-6 || head > far + 1e-6) continue;
            // The cross stays on top of the fittings at the ends of the pipe.
            foreach (var (_, _, links) in element.SerializedConnectorGraph ?? [])
                foreach (var link in links)
                    if (link.Type == 1 && document.GetElement(link.Id) is
                        { CategoryId: (int)BuiltInCategory.OST_PipeFitting, BoundingBox: [var ax, var ay, var az, var bx, var by, var bz] })
                        head = Math.Min(head, (Math.Min(ax * look[0], bx * look[0]) + Math.Min(ay * look[1], by * look[1])
                            + Math.Min(az * look[2], bz * look[2])) * FeetToMillimetres);
            double arm = nominal * FeetToMillimetres;
            Add(x1 - arm, y1, x1 + arm, y1, head - 1, head - 1);
            Add(x1, y1 - arm, x1, y1 + arm, head - 1, head - 1);
        }
        return edges;

        void Add(double ax, double ay, double bx, double by, double startDepth, double endDepth,
            FaceDepth? along = null, bool hairline = false) =>
            edges.Add(new CollectedEdge(ax, ay, bx, by, Math.Min(startDepth, endDepth), (startDepth + endDepth) / 2,
                -1, -1, 0, 0, 0, 0, CategoryId: pipes, NearDepth: Math.Min(startDepth, endDepth))
            { ViewLineStyleId = style, Hairline = hairline, EdgeDepth = along });
    }

    internal static ElectricalPipeGraphics CollectElectricalPipes(RvtDocument document,
        double[] horizontal, double[] vertical, double[] look, double near, double far, int scale,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories, bool plan = false)
    {
        const int pipes = (int)BuiltInCategory.OST_PipeCurves;
        const int fittings = (int)BuiltInCategory.OST_PipeFitting;
        const int drop = (int)BuiltInCategory.OST_PipeCurvesDrop;
        const int rise = (int)BuiltInCategory.OST_PipeCurvesRiseDrop;
        const double tolerance = 1e-7;
        // The saved size is the symbol diameter on paper. Work in model feet until projection.
        double radius = (document.RawData.PipeFittingAnnotationSize ?? 0) * scale / 2;
        if (!double.IsFinite(radius)) radius = 0;
        var edges = new List<CollectedEdge>();
        var replaced = new HashSet<int>();
        var visible = document.Elements.Where(element => element.CategoryId is pipes or fittings && Visible(element)).ToList();
        foreach (var element in visible)
        {
            if (Axis(element) is { } axis)
            {
                if (InViewPlane(axis.Start, axis.End))
                {
                    var start = TrimEnd(element, 0, axis.Start, axis.End);
                    var end = TrimEnd(element, 1, axis.End, axis.Start);
                    if (Project(Difference(end, start), Difference(axis.End, axis.Start), 1) > 0)
                        Add(start, end, pipes);
                    replaced.Add(element.Id);
                }
                else if (radius > 0 && hiddenCategories?.Contains(drop) != true && EndOn(axis))
                {
                    int port = Project(axis.Start, look, 1) < Project(axis.End, look, 1) ? 0 : 1;
                    var head = port == 0 ? axis.Start : axis.End;
                    if (Neighbour(element, port) is { } fitting
                        && (!plan || fitting.PipeFitting?.Part != PipeFittingPart.Tee)
                        && DropSymbol(fitting, element.Id, head))
                        replaced.Add(element.Id);
                }
            }
            else if (element.PipeFitting?.Elbow is { } elbow
                && InViewPlane(elbow.Corner, elbow.Start) && InViewPlane(elbow.Corner, elbow.End))
            {
                double factor = plan && radius > 0 ? radius / elbow.Radius : 1;
                foreach (var stroke in elbow.Strokes)
                    Add(ScaleElbowPoint(stroke.Start), ScaleElbowPoint(stroke.End), fittings, stroke.StyleId);
                replaced.Add(element.Id);

                double[] ScaleElbowPoint(double[] point) => factor == 1
                    ? point : Offset(elbow.Corner, Difference(point, elbow.Corner), factor);
            }
            else if (plan && radius > 0 && element.PipeFitting is { Part: PipeFittingPart.Tee } tee)
                DrawPlanTee(element, tee.Origin);
            else if (plan && radius > 0 && element.PipeFitting is { Part: PipeFittingPart.Transition } reducer)
                DrawPlanTransition(element, reducer);
        }
        return new(edges, replaced);

        bool Visible(Element element) =>
            !element.IsDiscovered && element.NativeIsSymbol != true && !element.RootClassIs("FamilySymbol")
            && (!plan || element.OwnerViewId is not > 0)
            && hiddenElements?.Contains(element.Id) != true
            && element.CategoryId is int category && hiddenCategories?.Contains(category) != true;

        StyledModelLine? Axis(Element element) =>
            element is { CategoryId: pipes, MechanicalPlanStrokes: [var axis] } ? axis : null;

        bool InViewPlane(double[] a, double[] b) =>
            Math.Abs(Project(Difference(b, a), look, 1)) <= tolerance;

        bool EndOn(StyledModelLine axis)
        {
            var delta = Difference(axis.End, axis.Start);
            return Math.Abs(Project(delta, look, 1)) > tolerance
                && Math.Abs(Project(delta, horizontal, 1)) <= tolerance
                && Math.Abs(Project(delta, vertical, 1)) <= tolerance;
        }

        Element? Neighbour(Element owner, int index)
        {
            if (owner.SerializedConnectorGraph?.Where(port => port.Index == index).ToArray() is not [var port]
                || port.Refs.Where(link => link.Type == 1 && link.Id != owner.Id).ToArray() is not [var peer]
                || document.GetElement(peer.Id) is not { } element || !Visible(element)
                || element.SerializedConnectorGraph?.Any(other => other.Index == peer.Index
                    && other.Refs.Contains((owner.Id, index, 1))) != true)
                return null;
            return element;
        }

        IEnumerable<Element> OtherPorts(Element owner, int? peerId = null) =>
            (owner.SerializedConnectorGraph ?? []).Select(port => Neighbour(owner, port.Index))
                .OfType<Element>().Where(peer => peer.Id != peerId);

        double[] TrimEnd(Element pipe, int index, double[] point, double[] other)
        {
            if (!(radius > 0) || Neighbour(pipe, index) is not { PipeFitting: { } fitting } neighbour
                || Unit(Difference(other, point)) is not { } inward)
                return point;

            if (fitting.Part == PipeFittingPart.Tee && (plan || HasEndOnBranch(neighbour)))
                return SetBack(fitting.Origin, radius);
            // A straight reducer on the run has its own annotation extent beside the tee, and in plan beside an elbow.
            var span = plan && fitting.Part == PipeFittingPart.Transition ? Span(fitting, inward) : null;
            if (fitting.Part == PipeFittingPart.Transition
                && OtherPorts(neighbour, pipe.Id).ToArray() is [var beside]
                && beside.PipeFitting is { } joined)
            {
                if (joined.Part == PipeFittingPart.Tee && (plan || HasEndOnBranch(beside)))
                    return SetBack(joined.Origin, 2 * radius);
                if (span != null && joined is { Part: PipeFittingPart.Elbow, Elbow: { } bend })
                    return SetBack(bend.Corner, 2 * radius);
            }
            // Elsewhere the symbol of a reducer reaches past the connector it has off its origin.
            if (span is { To: > tolerance } && Project(Difference(point, fitting.Origin), inward, 1) > tolerance)
                return SetBack(fitting.Origin, radius);
            if (plan && fitting.Elbow is { } planElbow && InViewPlane(planElbow.Corner, planElbow.Start)
                && InViewPlane(planElbow.Corner, planElbow.End)
                && (Same(point, planElbow.Start) || Same(point, planElbow.End)))
                return Offset(planElbow.Corner, inward, radius);
            if (fitting.Elbow is { } elbow && InViewPlane(elbow.Corner, point)
                && (Same(point, elbow.Start) || Same(point, elbow.End))
                && OtherPorts(neighbour, pipe.Id).ToArray() is [var branch] && Axis(branch) is { } branchAxis
                && EndOn(branchAxis) && NearEnd(branchAxis) is var head
                && (Same(head, elbow.Start) || Same(head, elbow.End)) && !InViewPlane(head, point))
                return SetBack(elbow.Corner, radius);
            return point;

            double[] SetBack(double[] center, double gap)
            {
                var delta = Difference(point, center);
                double along = Project(delta, inward, 1);
                return along >= -tolerance && along < gap && Same(point, Offset(center, inward, along))
                    ? Offset(center, inward, gap) : point;
            }
        }

        bool HasEndOnBranch(Element tee) => tee.SerializedConnectorGraph is { Count: 3 }
            && OtherPorts(tee).Count(peer => Axis(peer) is { } axis && EndOn(axis)
                && SameProjection(axis.Start, tee.PipeFitting!.Origin)) == 1;

        bool SameProjection(double[] a, double[] b) =>
            Math.Abs(Project(Difference(a, b), horizontal, 1)) <= tolerance
            && Math.Abs(Project(Difference(a, b), vertical, 1)) <= tolerance;

        double[] NearEnd(StyledModelLine axis) =>
            Project(axis.Start, look, 1) < Project(axis.End, look, 1) ? axis.Start : axis.End;

        bool DropSymbol(Element peer, int pipeId, double[] head)
        {
            if (peer.PipeFitting?.Elbow is { } elbow && !InViewPlane(head, elbow.Corner))
            {
                var other = Same(head, elbow.Start) ? elbow.End : Same(head, elbow.End) ? elbow.Start : null;
                if (other != null && InViewPlane(elbow.Corner, other)
                    && Unit(Difference(other, elbow.Corner)) is { } bend)
                {
                    Add(head, Offset(head, bend, radius), drop);
                    // Leave the quarter of the drop symbol facing the projected elbow leg open.
                    Arc(head, bend, Math.PI / 4, 7 * Math.PI / 4);
                    return true;
                }
            }

            if (peer.PipeFitting is not { Part: PipeFittingPart.Tee } tee || !SameProjection(head, tee.Origin)
                || OtherPorts(peer, pipeId).ToArray() is not [var first, var second]
                || RunAxis(first, peer.Id) is not { } firstAxis || RunAxis(second, peer.Id) is not { } secondAxis
                || !InViewPlane(firstAxis.Start, firstAxis.End) || !InViewPlane(secondAxis.Start, secondAxis.End)
                || Unit(Difference(firstAxis.End, firstAxis.Start)) is not { } run
                || Unit(Difference(secondAxis.End, secondAxis.Start)) is not { } continuation
                || Math.Abs(Project(run, continuation, 1)) < 1 - tolerance)
                return false;

            Add(Offset(head, run, -radius), Offset(head, run, radius), drop);
            Arc(head, run, Math.PI / 4, 3 * Math.PI / 4);
            Arc(head, run, 5 * Math.PI / 4, 7 * Math.PI / 4);
            return true;
        }

        StyledModelLine? RunAxis(Element element, int junctionId) =>
            element.PipeFitting?.Part == PipeFittingPart.Transition
                && OtherPorts(element, junctionId).ToArray() is [var pipe] ? Axis(pipe) : Axis(element);

        void DrawPlanTee(Element element, double[] center)
        {
            if (OtherPorts(element).Select(peer => Outward(RunAxis(peer, element.Id))).ToArray()
                is not [double[] a, double[] b, double[] branch]) return;
            if (Project(a, branch, 1) < -1 + tolerance) (b, branch) = (branch, b);
            else if (Project(b, branch, 1) < -1 + tolerance) (a, branch) = (branch, a);
            if (Project(a, b, 1) > -1 + tolerance || Math.Abs(Project(a, branch, 1)) > tolerance) return;
            // A tee on a riser shows the riser end on.
            if (Math.Abs(Project(a, look, 1)) > 1 - tolerance)
            {
                if (hiddenCategories?.Contains(rise) != true) Arc(center, branch, 0, 2 * Math.PI, rise);
                return;
            }
            if (Math.Abs(Project(a, look, 1)) > tolerance) return;

            var runStart = Offset(center, a, -radius);
            var runEnd = Offset(center, a, radius);
            double height = Project(branch, look, 1);
            if (Math.Abs(height) <= tolerance)
            {
                var branchEnd = Offset(center, branch, radius);
                Add(runStart, runEnd, fittings);
                Add(center, branchEnd, fittings);
                Tick(runStart, branch);
                Tick(runEnd, branch);
                Tick(branchEnd, a);
            }
            else if (height < -1 + tolerance && hiddenCategories?.Contains(rise) != true)
                Arc(center, a, 0, 2 * Math.PI, rise);
            else if (height > 1 - tolerance && hiddenCategories?.Contains(drop) != true)
            {
                Add(runStart, runEnd, drop);
                Arc(center, a, Math.PI / 4, 3 * Math.PI / 4, drop);
                Arc(center, a, 5 * Math.PI / 4, 7 * Math.PI / 4, drop);
            }

            void Tick(double[] point, double[] axis) =>
                Add(Offset(point, axis, -radius / 2), Offset(point, axis, radius / 2), fittings);

            double[]? Outward(StyledModelLine? axis)
            {
                if (axis == null) return null;
                var start = Difference(axis.Start, center);
                var end = Difference(axis.End, center);
                return Project(start, start, 1) < Project(end, end, 1)
                    ? Unit(Difference(end, start)) : Unit(Difference(start, end));
            }
        }

        // The extent of a reducer's family lines along the run, or null when they do not start at its origin.
        (double From, double To)? Span(PlacedPipeFitting reducer, double[] run)
        {
            if (reducer.Symbol is not { Count: > 0 } symbol) return null;
            var offsets = symbol.SelectMany(line => new[] { line.Start, line.End })
                .Select(point => Project(Difference(point, reducer.Origin), run, 1)).ToArray();
            double from = offsets.Min(), to = offsets.Max();
            return to - from > tolerance && Math.Min(Math.Abs(from), Math.Abs(to)) <= 1e-6 ? (from, to) : null;
        }

        // A reducer draws the lines of its family, scaled to the annotation radius along the run. They start at its
        // origin; beside a tee or an elbow they are moved to where the symbol of that fitting ends.
        void DrawPlanTransition(Element element, PlacedPipeFitting reducer)
        {
            var peers = OtherPorts(element).ToArray();
            if (peers.Select(Axis).OfType<StyledModelLine>().FirstOrDefault() is not { } pipe
                || !InViewPlane(pipe.Start, pipe.End)
                || Unit(Difference(pipe.End, pipe.Start)) is not { } run
                || Span(reducer, run) is not var (from, to)) return;
            double factor = radius / (to - from);
            double shift = 0;
            // The centers of the tee and elbow symbols next to the reducer.
            var centers = peers.Select(peer => peer.PipeFitting switch
            {
                { Part: PipeFittingPart.Tee } tee => tee.Origin,
                { Part: PipeFittingPart.Elbow, Elbow: { } bend } => bend.Corner,
                _ => null,
            }).OfType<double[]>().ToArray();
            if (centers is [var center] && Project(Difference(reducer.Origin, center), run, 1) is var gap
                && Math.Abs(gap) > tolerance)
            {
                int away = Math.Sign(gap);
                shift = away * (radius - Math.Abs(gap) - Math.Min(from * away, to * away) * factor);
            }
            foreach (var line in reducer.Symbol!)
                Add(Placed(line.Start), Placed(line.End), fittings, line.StyleId);

            double[] Placed(double[] point) =>
                Offset(Offset(reducer.Origin, Difference(point, reducer.Origin), factor), run, shift);
        }

        void Arc(double[] center, double[] forward, double start, double end, int category = drop)
        {
            double u = Project(forward, horizontal, 1), v = Project(forward, vertical, 1);
            var perpendicular = Offset(Offset([0, 0, 0], horizontal, -v), vertical, u);
            int steps = (int)Math.Ceiling((end - start) * 24 / Math.PI);
            var previous = Point(start);
            for (int i = 1; i <= steps; i++)
            {
                var point = Point(start + (end - start) * i / steps);
                Add(previous, point, category);
                previous = point;
            }

            double[] Point(double angle) =>
                Offset(Offset(center, forward, radius * Math.Cos(angle)), perpendicular, radius * Math.Sin(angle));
        }

        void Add(double[] start, double[] end, int category, int style = 0)
        {
            double depth = Project(start, look);
            if (!InViewPlane(start, end) || depth < near - 1e-6 || depth > far + 1e-6
                || SameProjection(start, end))
                return;
            edges.Add(new CollectedEdge(Project(start, horizontal), Project(start, vertical),
                Project(end, horizontal), Project(end, vertical), depth, depth, -1, -1, 0, 0, 0, 0,
                CategoryId: category, NearDepth: depth) { ViewLineStyleId = style });
        }

        static double[] Difference(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
        static double[] Offset(double[] a, double[] b, double f) => [a[0] + b[0] * f, a[1] + b[1] * f, a[2] + b[2] * f];
        static bool Same(double[] a, double[] b) => Math.Abs(a[0] - b[0]) <= tolerance
            && Math.Abs(a[1] - b[1]) <= tolerance && Math.Abs(a[2] - b[2]) <= tolerance;

        static double[]? Unit(double[] axis)
        {
            double length = Math.Sqrt(Project(axis, axis, 1));
            return length > tolerance && double.IsFinite(length)
                ? [axis[0] / length, axis[1] / length, axis[2] / length] : null;
        }
    }
}
