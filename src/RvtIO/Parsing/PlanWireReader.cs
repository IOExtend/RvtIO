namespace RvtIO.Parsing;

internal sealed record PlanWire((double X, double Y)[] Points, bool Circular);
internal readonly record struct MatchlineSegment(double X0, double Y0, double X1, double Y1);

internal static class PlanWireReader
{
    private const string Points = "all:RbsFigureCurve.m_rgPoints";
    private const string WiringType = "RbsWireCurve.m_eType";
    private const string Circular = "RbsWireCurve.m_bDrawCircularArc";

    internal static string? Key(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("RbsFigureCurve", "m_rgPoints") => Points,
        ("RbsWireCurve", "m_bDrawCircularArc") => Circular,
        ("RbsWireCurve", "m_eType") => WiringType,
        _ => null,
    };

    internal static PlanWire? Read(WideBlockWalker.Walk walk)
    {
        if (!walk.Exact) return null;

        var fields = walk.Captures.Where(c => c.QueueIndex == -1).ToArray();
        var count = fields.FirstOrDefault(c => c.Key == Points + "#" && c.Kind == WideBlockWalker.CaptureKind.Integer);
        var circular = fields.FirstOrDefault(c => c.Key == Circular && c.Kind == WideBlockWalker.CaptureKind.Integer);
        if (!fields.Any(c => c.Key == WiringType && c is { Kind: WideBlockWalker.CaptureKind.Integer, Integer: 0 })
            || count.Integer is not (2 or 3)
            || circular.Key == null || circular.Integer is not (0 or 1) || circular.Integer == 1 && count.Integer != 3)
            return null;

        var points = new (double X, double Y)[(int)count.Integer];
        var coordinates = fields.Where(c => c.Kind == WideBlockWalker.CaptureKind.Real
            && c.Key.StartsWith(Points + "@", StringComparison.Ordinal)).ToArray();
        if (coordinates.Length != points.Length * 3) return null;
        for (int i = 0; i < points.Length; i++)
        {
            var x = coordinates[i * 3];
            var y = coordinates[i * 3 + 1];
            if (x.Key != $"{Points}@{i}/0" || y.Key != $"{Points}@{i}/1"
                || !double.IsFinite(x.Real) || !double.IsFinite(y.Real))
                return null;
            points[i] = (x.Real, y.Real);
        }
        return new(points, circular.Integer == 1);
    }
}
