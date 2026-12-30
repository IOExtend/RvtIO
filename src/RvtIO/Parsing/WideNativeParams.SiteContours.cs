using RvtIO.Internal;

namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    private const string ContourLevelKey = "contour:level";
    private const string ContourDataKey = "contour:data";
    private const string ContourPrimaryKey = "contour:primary";
    private const string ContourPointsKey = WideBlockWalker.AllItemsKeyPrefix + "contour:points";

    /// <summary>The contours a toposurface caches (SiteSurface -> ContourManager.m_contourCache), as the Revit 2022 read keeps them: per
    /// entry the elevation, the primary flag and the polylines of the SurfaceContourData object the entry points at (every point on the
    /// elevation). Nothing is set when an entry does not point at a finished SurfaceContourData or a point is off its elevation.</summary>
    private void AddSiteContours(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk, int rootClassId)
    {
        if (rootClassId < 0 || R22Id(rootClassId) != 3595) return;
        var entries = new List<(double Level, bool Primary, int Queue)>();
        var lines = new Dictionary<int, List<List<(double X, double Y, double Z)>>>();
        double? level = null;
        int target = -1;
        foreach (var c in walk.Captures)
        {
            switch (c.Key)
            {
                case ContourLevelKey when c.Kind == WideBlockWalker.CaptureKind.Real:
                    level = c.Real;
                    target = -1;
                    break;
                case ContourDataKey when c.Kind == WideBlockWalker.CaptureKind.PointerClass:
                    target = c.TargetQueueIndex ?? -1;
                    break;
                case ContourPrimaryKey when c.Kind == WideBlockWalker.CaptureKind.Integer:
                    if (level is not double elevation || !double.IsFinite(elevation) || c.Integer is not (0 or 1)) return;
                    entries.Add((elevation, c.Integer == 1, target));
                    level = null;
                    break;
                case ContourPointsKey + "#":
                    if (!lines.TryGetValue(c.QueueIndex, out var polylines)) lines[c.QueueIndex] = polylines = [];
                    polylines.Add([]);
                    break;
                default:
                    if (c.Kind == WideBlockWalker.CaptureKind.Real && c.Key.StartsWith(ContourPointsKey + "@", StringComparison.Ordinal)
                        && lines.GetValueOrDefault(c.QueueIndex) is { Count: > 0 } open)
                    {
                        // an item is an XYZ: its three doubles arrive as ".../@i@0", "@1", "@2"
                        var polyline = open[^1];
                        int axis = c.Key[^1] - '0';
                        if (axis == 0) polyline.Add((c.Real, 0, 0));
                        else if (polyline.Count == 0) return;
                        else polyline[^1] = axis == 1 ? polyline[^1] with { Y = c.Real } : polyline[^1] with { Z = c.Real };
                    }
                    break;
            }
        }
        var contours = new List<TfBlockDeserializer.SiteContour>(entries.Count);
        foreach (var (elevation, primary, queue) in entries)
        {
            var curves = new List<List<(double X, double Y)>>();
            if (queue >= 0)
            {
                if (queue >= walk.QueueEnd.Count || _walker.Class(walk.Queue[queue])?.Name != "SurfaceContourData") return;
                foreach (var polyline in lines.GetValueOrDefault(queue) ?? [])
                {
                    if (polyline.Any(p => !(Math.Abs(p.X) < 1_000_000 && Math.Abs(p.Y) < 1_000_000 && Math.Abs(p.Z - elevation) < 1e-6))) return;
                    if (polyline.Count > 1) curves.Add(polyline.ConvertAll(p => (p.X, p.Y)));
                }
            }
            contours.Add(new(elevation, primary, curves));
        }
        np.SiteContours = contours;
    }
}
