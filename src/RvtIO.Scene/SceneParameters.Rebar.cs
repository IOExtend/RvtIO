using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Scene;

// The values of a rebar set that the record of its bar instance holds, or that follow exactly from it.
internal sealed partial class SceneParameters
{
    // Only the values of RebarLayoutRule whose captions were compared with Revit's; a minimum clear spacing (4) is not.
    private static readonly string[] LayoutRules = ["Single", "Fixed Number", "Maximum Spacing", "Number with Spacing"];

    private IEnumerable<(int Id, string? Caption, string Text)> RebarValues(Element element)
    {
        // A container has items instead of one set; what Revit shows for it is not stored.
        if (element.ViewerRebarBars is not { Items: null, SetValues: { } set } bars) yield break;
        static (int, string?, string) Row(BuiltInParameter id, string caption, string text) => ((int)id, caption, text);
        // Rules that follow from stored fields rather than being one were compared with Revit 2022 only.
        bool verified = Release == 2022;
        // An area reinforcement's bar element lists no geometry kind and no end treatments.
        bool own = bars.SystemId == 0;

        if (own) yield return Row(BuiltInParameter.REBAR_GEOMETRY_TYPE, "Geometry", "Shape Driven");
        if (set.LayoutRule is int rule && rule >= 0 && rule < LayoutRules.Length)
        {
            yield return Row(BuiltInParameter.REBAR_ELEM_LAYOUT_RULE, "Layout Rule", LayoutRules[rule]);
            // a single bar and a fixed number keep a spacing in the record that Revit does not show
            if (rule >= 2 && set.MaxSpacing is { } spacing && StoredLength(spacing) is { } spacingText)
                yield return Row(BuiltInParameter.REBAR_ELEM_BAR_SPACING, "Spacing", spacingText);
        }
        if (set.ShapeName is { Length: > 0 } shape) yield return Row(BuiltInParameter.REBAR_SHAPE, "Shape", shape);
        if (set.ShapeStyle is 0 or 1)
            yield return Row(BuiltInParameter.REBAR_ELEM_HOOK_STYLE, "Style", set.ShapeStyle == 0 ? "Standard" : "Stirrup / Tie");
        if (verified && set is { ShapeStyle: 1, StirrupAttachment: 0 })
            yield return Row(BuiltInParameter.REBAR_INSTANCE_STIRRUP_TIE_ATTACHMENT, "Stirrup/Tie Attachment", "Interior Face of Cover Reference");

        foreach (var (hook, name, unrotated, noTreatment, start) in new[]
            { (set.HookId0, set.HookName0, set.Unrotated0, set.NoTreatment0, true), (set.HookId1, set.HookName1, set.Unrotated1, set.NoTreatment1, false) })
        {
            if ((hook == -1 ? "None" : name) is { Length: > 0 } hookText)
                yield return Row(start ? BuiltInParameter.REBAR_ELEM_HOOK_START_TYPE : BuiltInParameter.REBAR_ELEM_HOOK_END_TYPE,
                    start ? "Hook At Start" : "Hook At End", hookText);
            // only a rotation of zero: the direction of another one was not compared
            if (unrotated && Measure(0, "autodesk.spec.aec:angle") is { } angle)
                yield return Row(start ? BuiltInParameter.REBAR_HOOK_ROTATION_AT_START : BuiltInParameter.REBAR_HOOK_ROTATION_AT_END,
                    start ? "Hook Rotation At Start" : "Hook Rotation At End", angle);
            if (own && noTreatment)
                yield return Row(start ? BuiltInParameter.REBAR_ELEM_ENDTREATMENT_START : BuiltInParameter.REBAR_ELEM_ENDTREATMENT_END,
                    start ? "End Treatment At Start" : "End Treatment At End", "None");
        }

        if (!set.Whole) yield break;
        if (set.Quantity is int quantity)
            yield return Row(BuiltInParameter.REBAR_ELEM_QUANTITY_OF_BARS, "Quantity", quantity.ToString(CultureInfo.InvariantCulture));
        // The total is the sum of the lengths of the bars, each as the document rounds it.
        double rounding = bars.LengthRoundingMillimetres;
        bool summable = verified && !set.OwnRounding && rounding > 0;
        double Rounded(double feet) => Math.Floor(feet * FeetToMillimetres / rounding + 0.5 + 1e-9) * rounding / FeetToMillimetres;

        // The bars of a set of varying lengths each have their own; the record holds no one length or dimension of them.
        // that varying bars which are all alike show one length was compared in Revit 2022 only
        if (!set.Uniform && !(verified && set.BarsAlike))
        {
            if (summable && set.IncludedLengths is { Count: > 0 } lengths && lengths.Count == set.Quantity
                && lengths.All(each => each > 0 && IsSetLength(each)))
                foreach (var row in Totals(lengths.Sum(Rounded))) yield return row;
            yield break;
        }
        // The shape parameters of the instance; their captions are those of their definitions.
        foreach (var (id, value) in set.Dimensions)
            if (DefinitionOf(id) is { Caption.Length: > 0, Spec: { } spec } definition
                // a reinforcement length is a length, whatever unit the project rounds it in
                && (spec.StartsWith("autodesk.spec.aec.structural:reinforcementLength-", StringComparison.Ordinal)
                    ? StoredLength(value) : Measure(value, spec)) is { } dimension)
                yield return (id, definition.Caption, dimension);
        if (set.BarLength is not { } length || StoredLength(length) is not { } lengthText) yield break;
        yield return Row(BuiltInParameter.REBAR_ELEM_LENGTH, "Bar Length", lengthText);

        if (summable && set.Quantity is int count)
            foreach (var row in Totals(count * Rounded(length))) yield return row;

        IEnumerable<(int, string?, string)> Totals(double total)
        {
            if (Length(total) is not { } totalText) yield break;
            yield return Row(BuiltInParameter.REBAR_ELEM_TOTAL_LENGTH, "Total Bar Length", totalText);
            // Which of the two diameters the volume takes is not known where they differ.
            double diameter = bars.NominalDiameter;
            if (diameter > 0 && diameter == bars.ModelDiameter && IsSetLength(diameter)
                && Measure(total * Math.PI * diameter * diameter / 4, "autodesk.spec.aec.structural:reinforcementVolume") is { } volume)
                yield return Row(BuiltInParameter.REINFORCEMENT_VOLUME, "Reinforcement Volume", volume);
        }
    }

    private const double FeetToMillimetres = Foot * 1000;
}
