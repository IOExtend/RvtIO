using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>The id Revit gives the position of a mullion type: -3 perpendicular to the face (stored 0), -2 the other one (stored
    /// 1). Null for any other stored byte and for a corner mullion, which has no position in Revit although its record holds the
    /// field.</summary>
    internal static int? MullionPosition(TfBlockDeserializer.NativeParams np) =>
        np.Fields.TryGetValue("3910:m_sysProfile", out int profile) && np.Fields.TryGetValue("3910:m_position", out int position)
            && TfClassNames.NameOf(profile) is "SysRectMullionProfile" or "SysCircMullionProfile" or "SysCustMullionProfile"
            ? position switch { 0 => -3, 1 => -2, _ => null }
            : null;

    /// <summary>Whether a mullion type is a corner one, by the class of its system profile; null for a class not known.</summary>
    internal static bool? IsCornerMullion(TfBlockDeserializer.NativeParams np) =>
        !np.Fields.TryGetValue("3910:m_sysProfile", out int profile) ? null : TfClassNames.NameOf(profile) switch
        {
            "SysRectMullionProfile" or "SysCircMullionProfile" or "SysCustMullionProfile" => false,
            "SysLMullionProfile" or "SysVMullionProfile" or "SysTrapMullionProfile" or "SysQuadMullionProfile" => true,
            _ => null,
        };

    // shortcut: curved axes retain the geometry fallback until their own symbol curve metrics are decoded.
    internal static void ApplyMullionSymbolLength(
        IReadOnlyList<Element> elements, IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        Action<Element>? archiveParameters = null)
    {
        foreach (var element in elements)
        {
            if (element.CategoryId != -2000171 || element.InstanceSymbolId is not > 0
                || !nativeParams.TryGetValue((uint)element.InstanceSymbolId.Value, out var symbol)) continue;
            double? axisLength = LineLength(symbol, "2520:m_pCurve");
            // The axis is the Length of Revit only where neither end is trimmed by a neighbour.
            if (symbol.Fields.TryGetValue("2520:m_trimEnd0", out int trim0) && trim0 == 0
                && symbol.Fields.TryGetValue("2520:m_trimEnd1", out int trim1) && trim1 == 0)
                element.MullionAxisLength = axisLength ?? LineLength(symbol, WideNativeParams.MullionAxisKey);
            if (axisLength is not { } length) continue;
            SetParam(element, -1004005, "CURVE_ELEM_LENGTH", StorageType.Double, length);
            element.Parameters.First(parameter => parameter.Id == -1004005).IsApproximate = false;
            archiveParameters?.Invoke(element);
        }
    }

    /// <summary>The size of a rectangular curtain panel: the cell that the panel's own symbol stores (CurtainCellSymFamRef).</summary>
    internal static void ApplyCurtainPanelCells(
        IReadOnlyList<Element> elements, IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams)
    {
        foreach (var element in elements)
            if (element.InstanceSymbolId is > 0 and int id && nativeParams.TryGetValue((uint)id, out var symbol)
                && symbol.Fields.TryGetValue("898:m_isRect", out int rect) && rect == 1
                && symbol.DoubleFields.TryGetValue("898:m_width", out double width) && double.IsFinite(width) && width > 0
                && symbol.DoubleFields.TryGetValue("898:m_height", out double height) && double.IsFinite(height) && height > 0)
                element.CurtainCellSize = (width, height);
    }

    /// <summary>The lengths a scene lists where an element keeps no location curve, and the rails of a railing type.</summary>
    internal static void ApplySceneCurveFacts(
        IReadOnlyList<Element> elements, IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams)
    {
        foreach (var element in elements)
        {
            if (!nativeParams.TryGetValue((uint)element.Id, out var np)) continue;
            // The drive line of a straight wall; an arc wall queues none.
            if (element.NativeRootClassName == "SWall")
                element.LocationLength = LineLength(np, "87:m_pCrv");
            // The length a railing keeps in its own symbol; a negative one needs the path.
            else if (np.Fields.TryGetValue("m_baseRailingSymbolId", out int symbolId) && symbolId > 0
                && nativeParams.TryGetValue((uint)symbolId, out var symbol)
                && symbol.Fields.TryGetValue("m_baseRailingId", out int railing) && railing == element.Id
                && symbol.DoubleFields.TryGetValue("m_approxLength", out double length) && double.IsFinite(length) && length > 0)
                element.LocationLength = length;
            // Revit lists the top rail and the handrails only for a railing type of version 6 on.
            if (np.Fields.TryGetValue("m_baseRailingAttrVersion", out int version) && version >= 6
                && np.DoubleFields.TryGetValue("m_topRailHeight", out double top) && double.IsFinite(top))
                element.RailingRails = (top, None("m_topRailTypeId"), None("m_primaryHandRailTypeId"), None("m_secondaryHandRailTypeId"));

            bool None(string field) => np.Fields.TryGetValue(field, out int type) && type == -1;
        }
    }

    private static double? LineLength(TfBlockDeserializer.NativeParams symbol, string prefix)
    {
        var fields = symbol.DoubleFields;
        if (!fields.TryGetValue(prefix + ".endParams@0", out double start)
            || !fields.TryGetValue(prefix + ".endParams@1", out double end)) return null;
        double normSquared = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            if (!fields.TryGetValue(prefix + ".dirVec@" + axis, out double direction) || !double.IsFinite(direction)) return null;
            normSquared += direction * direction;
        }
        double length = Math.Abs(end - start) * Math.Sqrt(normSquared);
        return double.IsFinite(length) && length > 0 ? length : null;
    }
}
