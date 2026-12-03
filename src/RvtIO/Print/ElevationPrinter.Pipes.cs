using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal sealed record ElectricalPipeGraphics(List<CollectedEdge> Edges, HashSet<int> ReplacedBodies);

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
            // A straight reducer on the run has its own annotation extent beside the tee.
            if (fitting.Part == PipeFittingPart.Transition
                && OtherPorts(neighbour, pipe.Id).ToArray() is [var tee]
                && tee.PipeFitting is { Part: PipeFittingPart.Tee } joined && (plan || HasEndOnBranch(tee)))
                return SetBack(joined.Origin, 2 * radius);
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
            if (Math.Abs(Project(a, look, 1)) > tolerance || Project(a, b, 1) > -1 + tolerance
                || Math.Abs(Project(a, branch, 1)) > tolerance) return;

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
