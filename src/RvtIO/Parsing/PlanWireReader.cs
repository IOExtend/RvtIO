namespace RvtIO.Parsing;

/// <param name="StartClearance">Half extent in feet of the device symbol the wire's first end is attached to: the wire stops
/// where it leaves that square. Zero when the end runs to its saved point.</param>
/// <param name="EndClearance">The same for the last end.</param>
/// <param name="StartOffset">The saved offset of the first end along the x and z axes of the device it follows. At a device
/// with an annotation symbol it is the point on the symbol the wire starts from, in paper feet. Null when the end does not
/// follow its device.</param>
/// <param name="EndOffset">The same for the last end.</param>
internal sealed record PlanWire((double X, double Y)[] Points, bool Circular, double StartClearance = 0, double EndClearance = 0,
    (double X, double Z)? StartOffset = null, (double X, double Z)? EndOffset = null);
internal readonly record struct MatchlineSegment(double X0, double Y0, double X1, double Y1);
/// <summary>An electrical circuit: its number as Revit shows it, such as "9,10,11", and the poles it takes.</summary>
internal sealed record ElectricalCircuit(string Number, int Poles);
/// <summary>The project's setting for the arrows of a home run: their count style and the arrowhead type.</summary>
internal sealed record HomeRunArrowSettings(int CountStyle, int ArrowheadId);

internal static class PlanWireReader
{
    private const string Points = "all:RbsFigureCurve.m_rgPoints";
    private const string WiringType = "RbsWireCurve.m_eType";
    private const string Circular = "RbsWireCurve.m_bDrawCircularArc";
    private const string StartOffset = "RbsWireCurve.m_startOffsetVector";
    private const string EndOffset = "RbsWireCurve.m_endOffsetVector";
    private const string DynamicEnds = "RbsWireCurve.m_bDynamicUpdateEnds";
    private const string CircuitNumber = "RbsElectricalSystem.m_number";
    private const string CircuitPoles = "RbsElectricalSystem.m_nPoles";
    private const string ArrowCount = "RbsWireSettingsElem.m_eWireHomeRunArrowCountStyle";
    private const string ArrowStyle = "RbsWireSettingsElem.m_idWireHomeRunArrowLeaderStyle";

    // An offset shorter than this is a connector-local offset, not the extent of a device symbol.
    private const double MinimumExtent = 0.25;

    internal static string? Key(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("RbsFigureCurve", "m_rgPoints") => Points,
        ("RbsWireCurve", "m_bDrawCircularArc") => Circular,
        ("RbsWireCurve", "m_eType") => WiringType,
        ("RbsWireCurve", "m_startOffsetVector") => StartOffset,
        ("RbsWireCurve", "m_endOffsetVector") => EndOffset,
        ("RbsWireCurve", "m_bDynamicUpdateEnds") => DynamicEnds,
        ("RbsElectricalSystem", "m_number") => CircuitNumber,
        ("RbsElectricalSystem", "m_nPoles") => CircuitPoles,
        ("RbsWireSettingsElem", "m_eWireHomeRunArrowCountStyle") => ArrowCount,
        ("RbsWireSettingsElem", "m_idWireHomeRunArrowLeaderStyle") => ArrowStyle,
        _ => null,
    };

    internal static ElectricalCircuit? ReadCircuit(WideBlockWalker.Walk walk)
    {
        if (!walk.Exact) return null;

        var fields = walk.Captures.Where(c => c.QueueIndex == -1).ToArray();
        var number = fields.FirstOrDefault(c => c.Key == CircuitNumber && c.Kind == WideBlockWalker.CaptureKind.Text);
        var poles = fields.FirstOrDefault(c => c.Key == CircuitPoles && c.Kind == WideBlockWalker.CaptureKind.Integer);
        // A circuit without a panel has no number yet.
        return number.Text is { } text && poles.Key != null && poles.Integer is >= 1 and <= 3
            ? new(text, (int)poles.Integer) : null;
    }

    internal static HomeRunArrowSettings? ReadArrowSettings(WideBlockWalker.Walk walk)
    {
        if (!walk.Exact) return null;

        var fields = walk.Captures.Where(c => c.QueueIndex == -1 && c.Kind == WideBlockWalker.CaptureKind.Integer).ToArray();
        var count = fields.FirstOrDefault(c => c.Key == ArrowCount);
        var style = fields.FirstOrDefault(c => c.Key == ArrowStyle);
        return count.Key != null && style.Key != null && style.Integer is > 0 and <= int.MaxValue
            ? new((int)count.Integer, (int)style.Integer) : null;
    }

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
        return new(points, circular.Integer == 1, Clearance(fields, 0, StartOffset), Clearance(fields, 1, EndOffset),
            SymbolOffset(fields, 0, StartOffset), SymbolOffset(fields, 1, EndOffset));
    }

    // An end follows its device when its dynamic-update flag is set; only then does the saved offset describe it.
    private static bool Follows(WideBlockWalker.Capture[] fields, int end) =>
        fields.Any(c => c.Key == $"{DynamicEnds}@{end}" && c is { Kind: WideBlockWalker.CaptureKind.Integer, Integer: 1 });

    private static double? Component(WideBlockWalker.Capture[] fields, string offsetKey, int axis) =>
        fields.Where(c => c.Key == $"{offsetKey}@{axis}" && c.Kind == WideBlockWalker.CaptureKind.Real && double.IsFinite(c.Real))
            .Select(c => (double?)c.Real).FirstOrDefault();

    /// <summary>The half extent of the symbol at one end: the larger planar component of the saved offset, kept only for an end
    /// that follows its device.</summary>
    private static double Clearance(WideBlockWalker.Capture[] fields, int end, string offsetKey)
    {
        if (!Follows(fields, end)) return 0;

        double extent = Math.Max(Math.Abs(Component(fields, offsetKey, 0) ?? 0), Math.Abs(Component(fields, offsetKey, 1) ?? 0));
        return extent >= MinimumExtent ? extent : 0;
    }

    private static (double X, double Z)? SymbolOffset(WideBlockWalker.Capture[] fields, int end, string offsetKey) =>
        Follows(fields, end) && Component(fields, offsetKey, 0) is { } x && Component(fields, offsetKey, 2) is { } z
            ? (x, z) : null;
}
