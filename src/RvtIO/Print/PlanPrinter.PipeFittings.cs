using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static Dictionary<int, IReadOnlyList<StyledModelLine>> CollectPipeElbowStrokes(RvtDocument document,
        IReadOnlyList<Element> elements, Func<Element, bool> isVisible, double scale, double bottom, double top)
    {
        var result = new Dictionary<int, IReadOnlyList<StyledModelLine>>();
        var shortened = new Dictionary<int, (StyledModelLine Axis, StyledModelLine Trimmed)>();
        foreach (var fitting in elements)
        {
            if (fitting.MechanicalPlanPipeElbow is not { } elbow || elbow.Corner[2] < bottom || elbow.Corner[2] > top)
                continue;
            result.Add(fitting.Id, elbow.Strokes);
            if (document.RawData.PipeFittingAnnotationSize is not double paperSize || paperSize <= 0
                || fitting.SerializedConnectorGraph is not [var a, var b]
                || a.Refs is not [var first] || b.Refs is not [var second] || first.Id == second.Id
                || ConnectedPipe(fitting.Id, a.Index, first) is not { } pipeA
                || ConnectedPipe(fitting.Id, b.Index, second) is not { } pipeB)
                continue;

            var firstEnd = elbow.Start;
            var secondEnd = elbow.End;
            if (EndpointOf(pipeA.Axis, firstEnd) == null) (firstEnd, secondEnd) = (secondEnd, firstEnd);
            if (EndpointOf(pipeA.Axis, firstEnd) is not bool startA || EndpointOf(pipeB.Axis, secondEnd) is not bool startB)
                continue;

            double factor = paperSize * scale / (2 * elbow.Radius);
            if (!(factor > 0 && double.IsFinite(factor))) continue;
            result[fitting.Id] = elbow.Strokes.Select(line => line with
            {
                Start = Scale(line.Start),
                End = Scale(line.End),
            }).ToArray();
            Trim(pipeA.Id, pipeA.Axis, startA, Scale(firstEnd));
            Trim(pipeB.Id, pipeB.Axis, startB, Scale(secondEnd));

            double[] Scale(double[] point) =>
                [elbow.Corner[0] + (point[0] - elbow.Corner[0]) * factor,
                 elbow.Corner[1] + (point[1] - elbow.Corner[1]) * factor, point[2]];
        }
        foreach (var (id, (axis, line)) in shortened)
        {
            double length = (line.End[0] - line.Start[0]) * (axis.End[0] - axis.Start[0])
                + (line.End[1] - line.Start[1]) * (axis.End[1] - axis.Start[1]);
            result[id] = length > 0 ? [line] : [];
        }
        return result;

        (int Id, StyledModelLine Axis)? ConnectedPipe(int fitting, int index, (int Id, int Index, int Type) reference)
        {
            if (reference.Type != 1 || document.GetElement(reference.Id) is not
                { CategoryId: (int)BuiltInCategory.OST_PipeCurves, MechanicalPlanStrokes: [var axis],
                    SerializedConnectorGraph: { } connectors } pipe
                || !isVisible(pipe) || !connectors.Any(c => c.Index == reference.Index && c.Refs.Contains((fitting, index, 1))))
                return null;
            return (pipe.Id, axis);
        }

        void Trim(int id, StyledModelLine axis, bool start, double[] location)
        {
            var line = shortened.GetValueOrDefault(id).Trimmed ?? axis;
            shortened[id] = (axis, start ? line with { Start = location } : line with { End = location });
        }

        static bool? EndpointOf(StyledModelLine axis, double[] point)
        {
            bool start = SamePoint(axis.Start, point), end = SamePoint(axis.End, point);
            return start == end ? null : start;
        }

        static bool SamePoint(double[] a, double[] b) => Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - b[i]) <= 1e-7);
    }
}
