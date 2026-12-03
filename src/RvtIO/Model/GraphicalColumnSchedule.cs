namespace RvtIO.Model;

/// <summary>The saved grid intersections and paper dimensions of a graphical column schedule.</summary>
internal sealed record GraphicalColumnSchedule(int[] LevelIds, IReadOnlySet<int> HiddenLevels,
    GraphicalColumnSchedule.Position[] Positions, int ColumnsPerRow, double Scale, double CellWidth, double SideWidth,
    double HeightAbove, double HeightBelow, double HeightBetween, double TitleHeight, double LastTitleHeight,
    bool FlatColors, string Title, GraphicalColumnSchedule.TextStyle LevelText, GraphicalColumnSchedule.TextStyle LocationText,
    GraphicalColumnSchedule.TextStyle TitleText)
{
    internal sealed record Position(int Grid0Id, int Grid1Id, double Offset0, double Offset1, int[] ColumnIds);
    internal readonly record struct TextStyle(double CapHeight, bool Bold, int FontId = 0, bool Italic = false);
}

internal sealed record GraphicalColumnPlacement(int ViewId, double[] Offset, int FirstRow, int LastRow,
    double[]? LabelOrigin, double? LabelLength);

internal readonly record struct GraphicalColumnTag(int ColumnId, int SymbolId, double X, double Z, bool Vertical);
