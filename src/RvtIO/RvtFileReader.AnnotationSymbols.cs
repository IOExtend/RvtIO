using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>Gives each generic annotation placed in a drafting view the curves stored with its type and its own
    /// leaders. A symbol with fixed text is left to the readers that know how to set the text.</summary>
    private static void ReadDraftingAnnotationSymbols(RevitFileInfo info, ParsingState state)
    {
        var views = info.Elements.Where(e => e.RootClassName == "DBViewAnonDrafting").Select(e => e.Id).ToHashSet();
        if (views.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (element.OwnerViewId is not int view || !views.Contains(view) || element.TypeId <= 0 || element.IsDiscovered
                || element.CategoryId != (int)BuiltInCategory.OST_GenericAnnotation
                || element.RootClassName != "FamilyInstance"
                || state.TitleBlockTexts.GetValueOrDefault((uint)element.TypeId) is not { BlockCount: 1, Texts.Count: 0 }
                || state.DetailGraphicsByElement.GetValueOrDefault((uint)element.TypeId)?.SymbolLines is not { } curves
                || state.ComputedFamilySymbols.GetValueOrDefault((uint)element.Id)
                    is not { BlockCount: 1, Symbol: { Transform.Length: 12 } computed }
                || computed.SymbolId != element.TypeId) continue;

            double size = 0, angle = 0;
            bool filled = false;
            int arrow = state.NativeParams.GetValueOrDefault((uint)element.TypeId)?.ElementIds
                .FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LEADER_ARROWHEAD).Value ?? -1;
            if (arrow > 0 && state.NativeParams.GetValueOrDefault((uint)arrow) is { } tick
                && tick.Fields.GetValueOrDefault("2295:m_tickType") == 8)
            {
                size = tick.Doubles.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.ARROW_SIZE).Value;
                angle = tick.Doubles.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LEADER_ARROW_WIDTH).Value;
                filled = tick.Fields.GetValueOrDefault("2295:m_arrowFilled") == 1;
                if (size is not (> 0 and < 1) || angle is not (> 0 and < Math.PI)) size = angle = 0;
            }
            element.AnnotationSymbol = new(computed.Transform, curves,
                state.NativeParams.GetValueOrDefault((uint)element.Id)?.PlanNoteLeaders ?? [], size, angle, filled);
        }
    }
}
