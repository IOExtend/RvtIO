using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static void ApplyMechanicalPlanStrokes(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element> elementsById)
    {
        foreach (var element in elements)
        {
            if (element.CategoryId is not ((int)BuiltInCategory.OST_DuctFitting or (int)BuiltInCategory.OST_PipeFitting
                or (int)BuiltInCategory.OST_DuctAccessory or (int)BuiltInCategory.OST_PipeAccessory
                or (int)BuiltInCategory.OST_ConduitFitting or (int)BuiltInCategory.OST_CableTrayFitting)
                || element.NativeIsSymbol == true
                || state.GrepBlocks.GetValueOrDefault((uint)element.Id)?.Instances is not [var instance]
                || !IsRigidPlacement(instance.Transform)
                || !state.GrepBlocks.TryGetValue((uint)instance.SymbolElemId, out var symbol))
                continue;

            if (element.CategoryId is (int)BuiltInCategory.OST_ConduitFitting or (int)BuiltInCategory.OST_CableTrayFitting)
            {
                // A conduit fitting draws what its family shows below Fine detail, a tray fitting what it shows at Coarse.
                bool conduit = element.CategoryId == (int)BuiltInCategory.OST_ConduitFitting;
                if ((conduit ? symbol.BelowFineStrokes : symbol.CoarseStrokes) is { Count: > 0 } lines)
                {
                    element.CarrierStrokes = lines.Select(Place).ToArray();
                    element.CarrierLinesReplaceBody = (conduit ? symbol.BodyOnlyInFine : symbol.BodyOnlyAboveCoarse)
                        && symbol.Instances.Count == 0;
                }
                continue;
            }
            if (symbol.CoarseStrokes is { Count: > 0 } strokes)
                element.MechanicalPlanStrokes = strokes.Select(Place).ToArray();
            if (element.CategoryId == (int)BuiltInCategory.OST_PipeFitting)
            {
                var elbow = symbol.PipeElbow is { } saved ? saved with
                {
                    Corner = TransformGeometryPoint(saved.Corner, instance.Transform),
                    Start = TransformGeometryPoint(saved.Start, instance.Transform),
                    End = TransformGeometryPoint(saved.End, instance.Transform),
                    Strokes = saved.Strokes.Select(Place).ToArray(),
                } : null;
                if (elbow != null && Math.Abs(instance.Transform[8]) > 1 - 1e-8)
                    element.MechanicalPlanPipeElbow = elbow;
                if (elementsById.GetValueOrDefault(element.TypeId)?.SymbolFamilyId is > 0 and int family
                    && state.NativeParams.GetValueOrDefault((uint)family)?.Fields.GetValueOrDefault("1773:m_partType") is int part
                    && part is (int)PipeFittingPart.Elbow or (int)PipeFittingPart.Tee or (int)PipeFittingPart.Transition)
                    element.PipeFitting = new((PipeFittingPart)part, instance.Transform[9..12], elbow,
                        part == (int)PipeFittingPart.Transition && Math.Abs(instance.Transform[8]) > 1 - 1e-8
                            ? symbol.BelowFineTopStrokes?.Select(Place).ToArray() : null);
            }

            StyledModelLine Place(StyledModelLine line) => line with
            {
                Start = TransformGeometryPoint(line.Start, instance.Transform),
                End = TransformGeometryPoint(line.End, instance.Transform),
            };
        }
    }

    internal static void ApplyMechanicalDuctTaps(IReadOnlyList<Element> elements, ParsingState state,
        IReadOnlyDictionary<int, Element> elementsById)
    {
        const int duct = (int)BuiltInCategory.OST_DuctCurves;
        const double tolerance = 1e-7;
        foreach (var fitting in elements)
        {
            if (fitting.CategoryId != (int)BuiltInCategory.OST_DuctFitting
                || fitting.MechanicalPlanStrokes is not [var stroke]
                || fitting.SerializedConnectorGraph is not [var first, var second]
                || first.Refs is not [var a] || second.Refs is not [var b]) continue;
            if (a.Type == 1 && b.Type == 2) (first, second, a, b) = (second, first, b, a);
            if (a.Type != 2 || b.Type != 1 || a.Id == b.Id
                || !elementsById.TryGetValue(a.Id, out var host) || host.CategoryId != duct
                || !elementsById.TryGetValue(b.Id, out var branch) || branch.CategoryId != duct
                || branch.LookupParameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)?.Value is not double width
                || !(width > 0 && double.IsFinite(width))
                || DuctPosition(host, a.Index, fitting.Id, first.Index) is not { Parameter: > 0 and < 1 } main
                || DuctPosition(branch, b.Index, fitting.Id, second.Index) is not { Parameter: 0 or 1 } side)
                continue;

            var outerEnd = stroke.End;
            var innerEnd = stroke.Start;
            if (SamePoint(outerEnd, side.Point) == SamePoint(innerEnd, side.Point)) continue;
            if (SamePoint(innerEnd, side.Point)) (outerEnd, innerEnd) = (innerEnd, outerEnd);
            double dx = outerEnd[0] - innerEnd[0], dy = outerEnd[1] - innerEnd[1];
            double depth = double.Hypot(dx, dy);
            if (depth <= tolerance || Math.Abs(outerEnd[2] - innerEnd[2]) > tolerance
                || Math.Abs(main.Point[2] - innerEnd[2]) > tolerance) continue;
            double ux = dx / depth, uy = dy / depth;
            double alongX = innerEnd[0] - main.Point[0], alongY = innerEnd[1] - main.Point[1];
            var (mainAxis, sideAxis) = (host.MechanicalPlanStrokes![0], branch.MechanicalPlanStrokes![0]);
            if (alongX * ux + alongY * uy <= tolerance || Math.Abs(alongX * uy - alongY * ux) > tolerance
                || Math.Abs((mainAxis.End[0] - mainAxis.Start[0]) * ux + (mainAxis.End[1] - mainAxis.Start[1]) * uy) > tolerance
                || Math.Abs((sideAxis.End[0] - sideAxis.Start[0]) * uy - (sideAxis.End[1] - sideAxis.Start[1]) * ux) > tolerance)
                continue;

            // In Coarse detail the three-sided tap symbol starts at the host's axis. Its depth is the
            // physical fitting's axial extent, and its width is the branch's saved rectangular width.
            double[] left = At(0, width / 2), right = At(0, -width / 2);
            double[] endLeft = At(depth, width / 2), endRight = At(depth, -width / 2);
            fitting.MechanicalPlanTap = new(host.Id, branch.Id,
                [new(left, endLeft, stroke.StyleId), new(endLeft, endRight, stroke.StyleId),
                 new(endRight, right, stroke.StyleId), new(At(depth, 0), outerEnd, stroke.StyleId)]);

            double[] At(double u, double v) =>
                [main.Point[0] + u * ux - v * uy, main.Point[1] + u * uy + v * ux, main.Point[2]];
        }

        (double Parameter, double[] Point)? DuctPosition(Element element, int index, int fitting, int fittingIndex)
        {
            if (element.MechanicalPlanStrokes is not [var axis]
                || element.SerializedConnectorGraph is not { } graph
                || !state.NativeParams.TryGetValue((uint)element.Id, out var native)) return null;
            int slot = -1;
            for (int i = 0; i < graph.Count; i++)
            {
                if (graph[i].Index != index) continue;
                if (slot >= 0 || !graph[i].Refs.Contains((fitting, fittingIndex, 1))) return null;
                slot = i;
            }
            if (slot < 0) return null;
            var numbers = native.DoubleFields;
            if (!numbers.TryGetValue($"771#{slot}:m_paramOnCurve", out double parameter))
            {
                // The 32-bit walk stores one segment position per connector in deferred order.
                if (!numbers.TryGetValue($"3558#{slot}:m_paramOnCurve", out parameter)
                    || numbers.ContainsKey($"3558#{graph.Count}:m_paramOnCurve")
                    || !numbers.ContainsKey($"3558#{graph.Count - 1}:m_paramOnCurve")) return null;
            }
            if (!(parameter >= 0 && parameter <= 1)) return null;
            return (parameter, Enumerable.Range(0, 3)
                .Select(i => axis.Start[i] + parameter * (axis.End[i] - axis.Start[i])).ToArray());
        }

        static bool SamePoint(double[] a, double[] b) =>
            Math.Abs(a[0] - b[0]) <= tolerance && Math.Abs(a[1] - b[1]) <= tolerance && Math.Abs(a[2] - b[2]) <= tolerance;
    }
}
