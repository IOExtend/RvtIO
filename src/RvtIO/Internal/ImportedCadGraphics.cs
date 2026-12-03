using RvtIO.Model;

namespace RvtIO.Internal;

internal abstract record ImportedCadGraphic(int StyleId)
{
    internal sealed record Path(int Style, double[][] Points, bool Filled) : ImportedCadGraphic(Style);
    internal sealed record Arc(int Style, LocationCurve Curve, bool Filled) : ImportedCadGraphic(Style);
    internal sealed record Instance(int Style, int SymbolId, double[] Transform) : ImportedCadGraphic(Style);
    internal sealed record Grid(double Angle, double X, double Y, double Spacing);
    internal sealed record Region(int Style, IReadOnlyList<List<double[]>> Rings, uint Color,
        IReadOnlyList<Grid> Grids) : ImportedCadGraphic(Style);
    internal sealed record Text(int Style, string Value, double[] Point, double[] Baseline, double[] Up,
        double Height, int Alignment, int FontId, double Width, double LineHeight) : ImportedCadGraphic(Style);
}
