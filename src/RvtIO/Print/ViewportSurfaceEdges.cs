namespace RvtIO.Print;

internal sealed class ViewportSurfaceEdges
{
    private readonly record struct Segment(double X, double Y, double Dx, double Dy, double LengthSquared, double Length);

    private readonly Segment[] _segments;
    private readonly double _width;
    internal double Width => _width;
    internal int Color { get; }

    internal ViewportSurfaceEdges(IEnumerable<((double X, double Y) Start, (double X, double Y) End)> lines,
        double width, int color)
    {
        _segments = lines.Select(line =>
        {
            double dx = line.End.X - line.Start.X, dy = line.End.Y - line.Start.Y;
            double squared = dx * dx + dy * dy;
            return new Segment(line.Start.X, line.Start.Y, dx, dy, squared, Math.Sqrt(squared));
        }).Where(edge => edge.LengthSquared > 1e-12 && double.IsFinite(edge.LengthSquared)).ToArray();
        _width = width;
        Color = color == 0xffffff ? 0xfefefe : color;
    }

    /// <summary>Visits each pixel of a raster that the strokes touch, with its ink and the closest point of the stroke.</summary>
    internal void Visit(double left, double top, double stepX, double stepY, int columns, int rows,
        Action<int, double, double, double> paint)
    {
        double halfWidth = _width / 2;
        double margin = halfWidth + (stepX + stepY) / 2;
        foreach (var edge in _segments)
        {
            double low = edge.Y + Math.Min(0, edge.Dy), high = edge.Y + Math.Max(0, edge.Dy);
            int firstRow = (int)Math.Clamp(Math.Floor((top - high - margin) / stepY), 0, rows);
            int lastRow = (int)Math.Clamp(Math.Ceiling((top - low + margin) / stepY), 0, rows);
            for (int row = firstRow; row < lastRow; row++)
            {
                double y = top - (row + 0.5) * stepY;
                // The part of the stroke within the margin of this row.
                double from = 0, to = 1;
                if (Math.Abs(edge.Dy) > 1e-9)
                {
                    double a = (y - margin - edge.Y) / edge.Dy, b = (y + margin - edge.Y) / edge.Dy;
                    from = Math.Max(0, Math.Min(a, b));
                    to = Math.Min(1, Math.Max(a, b));
                    if (from > to) continue;
                }
                double x0 = edge.X + edge.Dx * from, x1 = edge.X + edge.Dx * to;
                int firstColumn = (int)Math.Clamp(Math.Floor((Math.Min(x0, x1) - margin - left) / stepX), 0, columns);
                int lastColumn = (int)Math.Clamp(Math.Ceiling((Math.Max(x0, x1) + margin - left) / stepX), 0, columns);
                for (int column = firstColumn; column < lastColumn; column++)
                {
                    double x = left + (column + 0.5) * stepX;
                    double ink = Ink(edge, x - edge.X, y - edge.Y, stepX, stepY, out double along);
                    if (ink > 0) paint(row * columns + column, Math.Min(ink, 1), edge.X + edge.Dx * along,
                        edge.Y + edge.Dy * along);
                }
            }
        }
    }

    private double Ink(in Segment edge, double dx, double dy, double stepX, double stepY, out double along)
    {
        double halfWidth = _width / 2;
        along = Math.Clamp((dx * edge.Dx + dy * edge.Dy) / edge.LengthSquared, 0, 1);
        double u = dx - along * edge.Dx, v = dy - along * edge.Dy;
        double distance = Math.Sqrt(u * u + v * v);
        double footprint = (Math.Abs(edge.Dy) * stepX + Math.Abs(edge.Dx) * stepY) / edge.Length;
        double lo = Math.Max(distance - footprint / 2, -halfWidth);
        double hi = Math.Min(distance + footprint / 2, halfWidth);
        return (hi - lo) / footprint;
    }

    internal double Coverage(double x, double y, double stepX, double stepY)
    {
        double maximum = 0;
        double halfWidth = _width / 2;
        double margin = halfWidth + (stepX + stepY) / 2;
        foreach (var edge in _segments)
        {
            double dx = x - edge.X, dy = y - edge.Y;
            if (dx < Math.Min(0, edge.Dx) - margin || dx > Math.Max(0, edge.Dx) + margin
                || dy < Math.Min(0, edge.Dy) - margin || dy > Math.Max(0, edge.Dy) + margin) continue;
            maximum = Math.Max(maximum, Ink(edge, dx, dy, stepX, stepY, out _));
        }
        return maximum;
    }
}
