using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>The partition chunks of a file with 64-bit element identifiers with only the owner of each record and block narrowed to
    /// its document-local key (see <see cref="WideHeaderNarrower"/>), the chunks after the partition streams kept, and the framed
    /// streams over them.</summary>
    private (PartitionChunks Chunks, int PartitionChunkCount, List<PartitionFraming.Framed?> Framed) NarrowWideHeaders(
        int width, PartitionChunks chunks, IReadOnlyList<IReadOnlyList<byte[]>> partitionStreams,
        IReadOnlyList<PartitionFraming.Framed?> framedStreams, ElementIdMap? ids)
    {
        var narrower = new WideHeaderNarrower(width, ids);
        var narrowed = new PartitionChunks(chunks.Store);
        var streams = new PartitionChunks[partitionStreams.Count];
        var placedBlocks = new Dictionary<long, WideHeaderNarrower.Placed>?[partitionStreams.Count];
        for (int index = 0; index < partitionStreams.Count; index++)
        {
            var stream = partitionStreams[index];
            // In scratch storage the records of the project stay together in segments of their own.
            if (chunks.Store == null && index < framedStreams.Count && framedStreams[index] is { } frameOfTheStream
                && ReferenceEquals(frameOfTheStream.Segments, stream))
                placedBlocks[index] = new();
            narrowed.AddRange(streams[index] = narrower.Stream(stream, placedBlocks[index], chunks.Store));
            // Exact framing accounts for every item of a stream, also for one the search for sections stops at.
            bool framedExactly = index < framedStreams.Count && framedStreams[index] is { } exact && exact.IdWidth == width;
            if (!framedExactly && narrower.StoppedEarly is { } stop) RecordStop((stream as PartitionChunks)?.StreamName ?? "Partitions", stop);
        }
        int partitionChunkCount = narrowed.Count;
        int sourcePartitionCount = partitionStreams.Sum(s => s.Count);
        narrowed.AddRange(chunks.Select(Enumerable.Range(sourcePartitionCount, chunks.Count - sourcePartitionCount)));
        var framed = new List<PartitionFraming.Framed?>(framedStreams.Count);
        for (int index = 0; index < framedStreams.Count; index++)
        {
            var frame = framedStreams[index];
            if (frame == null) { framed.Add(null); continue; }
            var over = index < placedBlocks.Length && placedBlocks[index] is { } placed
                ? narrower.FramedOver(frame, streams[index], placed) : null;
            framed.Add(over ?? narrower.Framed(frame, chunks.Store));
        }
        return (narrowed, partitionChunkCount, framed);
    }
}
