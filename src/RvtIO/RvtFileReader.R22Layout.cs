using OpenMcdf;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>The partition chunks of a file with the class schema of a later release (<paramref name="schema"/>) rewritten into the
    /// Revit 2022 layout (see <see cref="R22Transcoder"/>); the chunks after the partition streams are kept. Also the number of rewritten
    /// partition chunks and the framed streams with their records of the project's own block in that layout (null for a stream without
    /// a framing or with another id width). Null when the file's schema table does not parse a second time or its id width is not 4 or 8 bytes.</summary>
    private static (PartitionChunks Chunks, int PartitionChunkCount, List<PartitionFraming.Framed?> Framed)? RewriteToR22Layout(RootStorage root,
        FileSchema schema, PartitionChunks chunks, IReadOnlyList<IReadOnlyList<byte[]>> partitionStreams,
        IReadOnlyList<PartitionFraming.Framed?> framedStreams, TextWriter? diag, ElementIdMap? ids,
        IProgress<RvtReadProgress>? progress = null)
    {
        if (WideElementRecords.IdWidth(schema) is not int width
            || PagedGzipStream.Read(root, "Formats", "Latest") is not { } schemaBytes)
            return null;
        SchemaDocument source;
        try { source = TfSchemaReader.Parse(schemaBytes); }
        catch (FormatException) { return null; }
        using var shipped = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json");
        if (shipped == null) return null;
        var transcoder = new R22Transcoder(source, TfSchemaReader.ReadShipped2022(shipped), width, ids: ids, forReader: true);
        var rewritten = new PartitionChunks(chunks.Store);
        // The unit of work is a stream: each partition stream and each framed stream the rewrite reads.
        int streamCount = partitionStreams.Count + framedStreams.Count(frame => frame != null);
        int streamsDone = 0;
        progress?.Report(new("r22-layout", 0, streamCount));
        // A frame reads its records from the chunks of its stream. Where it does, the rewritten frame reads them from the
        // rewritten chunks in the same way, and the stream says where it wrote each block.
        var rewrittenStreams = new PartitionChunks[partitionStreams.Count];
        var placedBlocks = new Dictionary<long, R22Transcoder.Placed>?[partitionStreams.Count];
        for (int index = 0; index < partitionStreams.Count; index++)
        {
            var stream = partitionStreams[index];
            R22Transcoder.Stats stats;
            if (chunks.Store is { } scratch)
            {
                rewritten.AddRange(transcoder.Stream(stream, out stats, backing: scratch));
            }
            else
            {
                if (index < framedStreams.Count && framedStreams[index] is { } frameOfTheStream
                    && ReferenceEquals(frameOfTheStream.Segments, stream))
                    placedBlocks[index] = new();
                rewritten.AddRange(rewrittenStreams[index] = transcoder.Stream(stream, out stats, placedBlocks[index]));
            }
            diag?.WriteLine($"Revit 2022 layout: {stats.Records} records ({stats.RecordsRewritten} rewritten), "
                + $"{stats.RootBlocks} root blocks ({stats.RootBlocksRewritten}), {stats.OtherBlocks} other blocks ({stats.OtherBlocksRewritten}), "
                + $"{stats.UnparsedBytes} bytes outside the section grammar");
            if (stats.StoppedBytes != null)
                diag?.WriteLine($"  section grammar stopped at offset {stats.StoppedAt}: {stats.StoppedBytes}");
            foreach (var (reason, count) in stats.Failures.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal).Take(12))
                diag?.WriteLine($"  not rewritten: {count} x {reason}");
            progress?.Report(new("r22-layout", ++streamsDone, streamCount));
        }
        int partitionChunkCount = rewritten.Count;
        int sourcePartitionCount = partitionStreams.Sum(s => s.Count);
        rewritten.AddRange(chunks.Select(Enumerable.Range(sourcePartitionCount, chunks.Count - sourcePartitionCount)));
        var framed = new List<PartitionFraming.Framed?>(framedStreams.Count);
        for (int index = 0; index < framedStreams.Count; index++)
        {
            var frame = framedStreams[index];
            if (frame == null) { framed.Add(null); continue; }
            var stats = new R22Transcoder.Stats();
            PartitionFraming.Framed? rewrittenFrame;
            if (chunks.Store is { } scratch)
            {
                rewrittenFrame = transcoder.Framed(frame, out stats, scratch);
            }
            else
            {
                rewrittenFrame = index < placedBlocks.Length && placedBlocks[index] is { } placed
                    ? transcoder.FramedOver(frame, rewrittenStreams[index], placed, out stats) : null;
                rewrittenFrame ??= transcoder.Framed(frame, out stats);
            }
            framed.Add(rewrittenFrame);
            if (rewrittenFrame != null)
                diag?.WriteLine($"Revit 2022 layout of the project block: {stats.RootBlocks} root blocks ({stats.RootBlocksRewritten} rewritten), "
                    + $"{stats.OtherBlocks} other blocks ({stats.OtherBlocksRewritten})");
            progress?.Report(new("r22-layout", ++streamsDone, streamCount));
        }
        return (rewritten, partitionChunkCount, framed);
    }
}
