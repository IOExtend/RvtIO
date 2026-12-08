namespace RvtIO.Model;

/// <summary>The saved grid intersections and paper dimensions of a graphical column schedule.</summary>
internal sealed record GraphicalColumnSchedule(int[] LevelIds, IReadOnlySet<int> HiddenLevels,
    GraphicalColumnSchedule.Position[] Positions, int ColumnsPerRow, double Scale, double CellWidth, double SideWidth,
    double HeightAbove, double HeightBelow, double HeightBetween, double TitleHeight, double LastTitleHeight,
    bool FlatColors, string Title, GraphicalColumnSchedule.TextStyle LevelText, GraphicalColumnSchedule.TextStyle LocationText,
    GraphicalColumnSchedule.TextStyle TitleText)
{
    /// <summary>The Detail Level of the view (1 coarse, 2 medium, 3 fine); 0 when it is unknown.</summary>
    internal int DetailLevel { get; init; }
    internal IReadOnlySet<int>? HiddenCategories { get; init; }
    internal ProjectionLineStyle CategoryProjection { get; init; }
    internal ProjectionLineStyle StickProjection { get; init; }
    internal IReadOnlyDictionary<int, ProjectionLineStyle>? ElementProjections { get; init; }
    internal sealed record Position(int Grid0Id, int Grid1Id, double Offset0, double Offset1, int[] ColumnIds);
    internal readonly record struct TextStyle(double CapHeight, bool Bold, int FontId = 0, bool Italic = false);
}

internal readonly record struct ProjectionLineStyle(int? PenNumber, int? Color, int? PatternId)
{
    internal ProjectionLineStyle WithOverrides(ProjectionLineStyle options) =>
        new(options.PenNumber ?? PenNumber, options.Color ?? Color, options.PatternId ?? PatternId);
}

internal sealed record GraphicalColumnPlacement(int ViewId, double[] Offset, int FirstRow, int LastRow,
    double[]? LabelOrigin, double? LabelLength);

internal readonly record struct GraphicalColumnTag(int ColumnId, int SymbolId, double X, double Z, bool Vertical);
