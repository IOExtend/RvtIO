using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static void ApplyMechanicalPlanStrokes(IReadOnlyList<Element> elements, ParsingState state)
    {
        foreach (var element in elements)
        {
            if (element.CategoryId is not ((int)BuiltInCategory.OST_DuctFitting or (int)BuiltInCategory.OST_PipeFitting
                or (int)BuiltInCategory.OST_DuctAccessory or (int)BuiltInCategory.OST_PipeAccessory)
                || element.NativeIsSymbol == true
                || state.GrepBlocks.GetValueOrDefault((uint)element.Id)?.Instances is not [var instance]
                || !IsRigidPlacement(instance.Transform)
                || state.GrepBlocks.GetValueOrDefault((uint)instance.SymbolElemId)?.CoarseStrokes is not { Count: > 0 } strokes)
                continue;

            element.MechanicalPlanStrokes = strokes.Select(line => line with
            {
                Start = TransformGeometryPoint(line.Start, instance.Transform),
                End = TransformGeometryPoint(line.End, instance.Transform),
            }).ToArray();
        }
    }
}
