namespace RvtIO.Parsing;

internal static partial class RebarReader
{
    /// <summary>
    /// The axis length of a mullion type (SysMullionFamSym) whose ends are mitred: Revit keeps the axis as the Length where every
    /// trim path is a straight line oblique to it and the trim is of flags 1 or 3. A square or lengthwise trim and other flags can
    /// change the Length, so they give none. A type without trims is measured by <see cref="WideNativeParams"/> and the native params.
    /// </summary>
    internal static double? MitredMullionAxis(Func<int, string?> className, WideBlockWalker.Walk walk)
    {
        if (!walk.Exact || walk.QueueLinks is not { } links || links.Count != walk.Queue.Count
            || walk.Captures.Where(c => c.AtRoot && c.Key == "FamilySymbol.m_refs@0").ToList()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, TargetQueueIndex: int reference }]
            || Class(reference) != "MullionSymFamRef"
            || Child(reference, "m_pCurve") is not int axisLine || Direction(axisLine) is not { } axis
            || Reals(axisLine, "m_endParams") is not [var start, var end]
            || !Model.Parameter.IsSetDouble(start) || !Model.Parameter.IsSetDouble(end)) return null;
        bool mitred = false;
        foreach (string field in new[] { "m_trimEnd0", "m_trimEnd1" })
        {
            if (Number(reference, field) is not { } pointer) return null;
            if (pointer == 0) continue;
            if (Child(reference, field) is not int trim || Class(trim) != "MullionTrimNeighbor"
                || Number(trim, "m_flags") is not (1 or 3) || Number(trim, "m_trimPath2") != 0
                || Child(trim, "m_trimPath") is not int loop || Class(loop) != "CurveLoop") return null;
            var curves = Enumerable.Range(0, links.Count).Where(i => links[i].Parent == loop).ToList();
            if (curves.Count == 0 || Number(loop, "m_curves#") != curves.Count) return null;
            foreach (int curve in curves)
            {
                if (Direction(curve) is not { } path) return null;
                double along = Math.Abs(path[0] * axis[0] + path[1] * axis[1] + path[2] * axis[2]);
                if (!(along > 1e-9 && along < 1 - 1e-9)) return null;
            }
            mitred = true;
        }
        double length = Math.Abs(end - start);
        return mitred && double.IsFinite(length) && length > 0 ? length : null;

        string? Class(int index) => (uint)index < (uint)walk.Queue.Count ? className(walk.Queue[index]) : null;

        int? Child(int parent, string field)
        {
            var found = Enumerable.Range(0, links.Count).Where(i => links[i].Parent == parent && links[i].Field == field).ToList();
            return found is [var one] ? one : null;
        }

        long? Number(int index, string field)
        {
            var found = walk.Captures.Where(c => c.QueueIndex == index && (c.Field == field || c.Key.EndsWith("." + field, StringComparison.Ordinal))).ToList();
            return found is [var one] ? one.Integer : null;
        }

        double[] Reals(int index, string field) => walk.Captures.Where(c => c.QueueIndex == index
            && c.Kind == WideBlockWalker.CaptureKind.Real && c.Field == field).Select(c => c.Real).ToArray();

        // The unit direction of a straight curve.
        double[]? Direction(int index) => Class(index) == "GLine" && Reals(index, "m_dirVec") is { Length: 3 } direction
            && Math.Abs(direction[0] * direction[0] + direction[1] * direction[1] + direction[2] * direction[2] - 1) <= 1e-9 ? direction : null;
    }
}
