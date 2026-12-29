namespace RvtIO;

/// <summary>A progress update from a Revit file read.</summary>
/// <param name="Phase">The machine-readable name of the current reader phase.</param>
/// <param name="Completed">Completed units of work within the phase.</param>
/// <param name="Total">Units of work in that phase, or zero when no count is available.</param>
public readonly record struct RvtReadProgress(string Phase, long Completed = 0, long Total = 0)
{
    /// <summary>The number of geometry blocks processed and queued in the current pass, when available.</summary>
    public (int Completed, int Total)? GeometryBlocks { get; init; }

    /// <summary>The number of elements in the file's element table. It is reported with a second <c>metadata</c> update,
    /// as soon as the table is read and before the partitions are, so that a host can size its memory for the read.</summary>
    public int? Elements { get; init; }
}
