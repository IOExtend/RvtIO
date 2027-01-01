using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>The location of a straight model or separation line from its own curve driver. A scene read of the source records
    /// decodes no 0xFFFF drive blocks, which give it elsewhere. Arcs have no GLine and stay without a location.</summary>
    internal static void ApplyModelCurveLine(TfBlockDeserializer.NativeParams np, Element element)
    {
        if (element.Location != null || element.CategoryId is not ((int)BuiltInCategory.OST_Lines
            or (int)BuiltInCategory.OST_RoomSeparationLines or (int)BuiltInCategory.OST_MEPSpaceSeparationLines)) return;
        double[] origin = new double[3], direction = new double[3];
        // An unset sentinel in the origin or direction would move the endpoints far away, and the finite-endpoint check does not catch it.
        for (int i = 0; i < 3; i++)
            if (!np.DoubleFields.TryGetValue("87:m_pCrv.origin@" + i, out origin[i])
                || !np.DoubleFields.TryGetValue("87:m_pCrv.dirVec@" + i, out direction[i])
                || !Parameter.IsSetDouble(origin[i]) || !Parameter.IsSetDouble(direction[i])) return;
        if (!np.DoubleFields.TryGetValue("87:m_pCrv.endParams@0", out double start)
            || !np.DoubleFields.TryGetValue("87:m_pCrv.endParams@1", out double end)
            || !Parameter.IsSetDouble(start) || !Parameter.IsSetDouble(end) || start == end) return;
        element.Location = new LocationCurve
        {
            CurveType = "Line",
            StartPoint = [origin[0] + direction[0] * start, origin[1] + direction[1] * start, origin[2] + direction[2] * start],
            EndPoint = [origin[0] + direction[0] * end, origin[1] + direction[1] * end, origin[2] + direction[2] * end],
            Direction = [direction[0], direction[1], direction[2]],
            Length = Math.Abs(end - start),
        };
    }
}
