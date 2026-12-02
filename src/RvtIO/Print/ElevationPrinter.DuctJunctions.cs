using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private const double DuctJunctionTolerance = 1e-7;

    private static double[] AdjustDuctEnd(RvtDocument document, Element duct, int port,
        double[] point, double[] other, double clearance, Func<Element, bool> visible,
        out IReadOnlyList<StyledModelLine>? tapStrokes)
    {
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        const int fittings = (int)BuiltInCategory.OST_DuctFitting;
        const double tolerance = DuctJunctionTolerance;
        tapStrokes = null;

        if (FindDuctPeer(document, duct, port, 1, visible) is not { } joint
            || joint.Element is not { CategoryId: fittings, MechanicalPlanStrokes: { } strokes,
                SerializedConnectorGraph: [var first, var second] }
            || first.Index == second.Index || DuctUnit(DuctDelta(other, point)) is not { } inward)
            return point;

        int otherPort = first.Index == joint.Index ? second.Index : first.Index;
        if (strokes is [var tap] && DuctOtherEnd(tap, point) is { } tapBase
            && FindDuctPeer(document, joint.Element, otherPort, 2, visible) is { Element: { CategoryId: ducts } host }
            && IsDuctExtension(tapBase, point, inward))
        {
            if (Math.Abs(inward[2]) < tolerance)
                return clearance > 0 ? DuctOffset(tapBase, inward, clearance) : point;
            if (Math.Abs(inward[2]) > 1 - tolerance
                && ProjectVerticalDuctTap(duct, host, tapBase, point, inward, out tapStrokes) is { } branchEnd)
                return branchEnd;
            return point;
        }

        if (!(clearance > 0) || strokes is not [var leg, var continuation]
            || FindDuctPeer(document, joint.Element, otherPort, 1, visible)
                is not { Element: { CategoryId: ducts, MechanicalPlanStrokes: [var mateAxis] }, Index: 0 or 1 } mate)
            return point;

        if (DuctOtherEnd(leg, point) == null) (leg, continuation) = (continuation, leg);
        if (DuctOtherEnd(leg, point) is not { } corner || !IsDuctExtension(corner, point, inward)
            || DuctOtherEnd(continuation, corner) is not { } connected
            || !SameDuctPoint(connected, mate.Index == 0 ? mateAxis.Start : mateAxis.End)
            || DuctUnit(DuctDelta(connected, corner)) is not { } outward
            || Math.Abs(Project(outward, inward, 1)) > tolerance)
            return point;

        return DuctOffset(corner, inward, clearance);
    }

    private static double[]? ProjectVerticalDuctTap(Element branch, Element host, double[] tapBase,
        double[] branchPort, double[] inward, out IReadOnlyList<StyledModelLine>? strokes)
    {
        const double tolerance = DuctJunctionTolerance;
        strokes = null;
        if (host.MechanicalPlanStrokes is not [var hostAxis]
            || DuctUnit(DuctDelta(hostAxis.End, hostAxis.Start)) is not { } run
            || Math.Abs(run[2]) > tolerance
            || branch.LookupParameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)?.Value is not double width
            || !(width > tolerance && double.IsFinite(width)))
            return null;

        double along = Project(DuctDelta(tapBase, hostAxis.Start), run, 1);
        if (along <= tolerance || along >= Project(DuctDelta(hostAxis.End, hostAxis.Start), run, 1) - tolerance)
            return null;
        var center = DuctOffset(hostAxis.Start, run, along);
        if (!IsDuctExtension(center, tapBase, inward)) return null;

        // A vertical tap starts on the host's axis. Its legs span the branch width and the saved fitting length.
        double depth = Project(DuctDelta(branchPort, tapBase), inward, 1);
        var across = new[] { -run[1], run[0], 0.0 };
        var left = DuctOffset(center, across, width / 2);
        var right = DuctOffset(center, across, -width / 2);
        var leftEnd = DuctOffset(left, inward, depth);
        var rightEnd = DuctOffset(right, inward, depth);
        strokes = [new(left, leftEnd, -1), new(leftEnd, rightEnd, -1), new(rightEnd, right, -1)];
        return DuctOffset(center, inward, depth);
    }

    private static (Element Element, int Index)? FindDuctPeer(RvtDocument document, Element owner, int index,
        int linkType, Func<Element, bool> visible)
    {
        if (owner.SerializedConnectorGraph?.Where(port => port.Index == index).ToArray() is not [var port]
            || port.Refs.Where(link => link.Id != owner.Id).ToArray() is not [var link]
            || link.Type != linkType || document.GetElement(link.Id) is not { } peer || !visible(peer)
            || peer.SerializedConnectorGraph?.Where(p => p.Index == link.Index).ToArray() is not [var reciprocal]
            || !reciprocal.Refs.Contains((owner.Id, index, 1)))
            return null;
        return (peer, link.Index);
    }

    private static double[]? DuctOtherEnd(StyledModelLine stroke, double[] point)
    {
        bool atStart = SameDuctPoint(stroke.Start, point);
        bool atEnd = SameDuctPoint(stroke.End, point);
        return atStart == atEnd ? null : atStart ? stroke.End : stroke.Start;
    }

    private static bool IsDuctExtension(double[] candidate, double[] point, double[] inward)
    {
        double distance = Project(DuctDelta(point, candidate), inward, 1);
        return distance > DuctJunctionTolerance && SameDuctPoint(candidate, DuctOffset(point, inward, -distance));
    }

    private static bool SameDuctPoint(double[] a, double[] b) =>
        Math.Abs(a[0] - b[0]) <= DuctJunctionTolerance && Math.Abs(a[1] - b[1]) <= DuctJunctionTolerance
        && Math.Abs(a[2] - b[2]) <= DuctJunctionTolerance;

    private static double[]? DuctUnit(double[] v)
    {
        double length = Math.Sqrt(Project(v, v, 1));
        return length > DuctJunctionTolerance && double.IsFinite(length)
            ? [v[0] / length, v[1] / length, v[2] / length] : null;
    }

    private static double[] DuctDelta(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];

    private static double[] DuctOffset(double[] a, double[] b, double scale) =>
        [a[0] + scale * b[0], a[1] + scale * b[1], a[2] + scale * b[2]];
}
