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

    // shortcut: curved axes retain the geometry fallback until their own symbol curve metrics are decoded.
    internal static void ApplyMullionSymbolLength(
        IReadOnlyList<Element> elements, IReadOnlyDictionary<uint, TfBlockDeserializer.NativeParams> nativeParams,
        Action<Element>? archiveParameters = null)
    {
        foreach (var element in elements)
        {
            if (element.CategoryId != -2000171 || element.InstanceSymbolId is not > 0
                || !nativeParams.TryGetValue((uint)element.InstanceSymbolId.Value, out var symbol)) continue;
            var fields = symbol.DoubleFields;
            const string prefix = "2520:m_pCurve";
            if (!fields.TryGetValue(prefix + ".endParams@0", out double start)
                || !fields.TryGetValue(prefix + ".endParams@1", out double end)) continue;
            double normSquared = 0;
            bool complete = true;
            for (int axis = 0; axis < 3; axis++)
            {
                if (!fields.TryGetValue(prefix + ".dirVec@" + axis, out double direction)
                    || !double.IsFinite(direction)) { complete = false; break; }
                normSquared += direction * direction;
            }
            double length = Math.Abs(end - start) * Math.Sqrt(normSquared);
            if (!complete || !double.IsFinite(length) || length <= 0) continue;
            SetParam(element, -1004005, "CURVE_ELEM_LENGTH", StorageType.Double, length);
            element.Parameters.First(parameter => parameter.Id == -1004005).IsApproximate = false;
            archiveParameters?.Invoke(element);
        }
    }
}
