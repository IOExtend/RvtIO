using System.Runtime.InteropServices;
using System.Text;

namespace RvtIO.Parsing;

/// <summary>
/// Searches the chunks for records and tables in the decoder workers. Each answer depends only on the bytes of a chunk and on the
/// element ids known before the scan. The reader applies the answers in the order of the chunks and reads the records itself.
/// </summary>
internal static class BrowserRecordScan
{
    internal static Func<byte[], BrowserNameScan.IQueue?>? QueueFactory { get; set; }

    /// <summary>The byte scans of a chunk that found something.</summary>
    [Flags]
    internal enum Tables : byte
    {
        None = 0,
        Names = 1,
        Shading = 2,
        Hvac = 4,
        LevelsAndStrings = 8,
        TextNotes = 16,
        All = Names | Shading | Hvac | LevelsAndStrings | TextNotes,
    }

    /// <param name="Anchor">The first record of the chunk, negative without one.</param>
    /// <param name="IsR25">The layout of that record.</param>
    /// <param name="Tables">The scans that have to run over the chunk.</param>
    /// <param name="HasCaptionLayout">The chunk holds a raw parameter caption, even an empty one.</param>
    /// <param name="Captions">The first caption of each parameter of the chunk.</param>
    internal sealed record Findings(int Anchor, bool IsR25, Tables Tables, bool HasCaptionLayout, Dictionary<Guid, string>? Captions)
    {
        internal static Findings Of(ReadOnlySpan<byte> chunk, HashSet<uint> knownIds)
        {
            var (anchor, isR25) = RvtFileReader.RecordScan.FindAnchor(chunk, knownIds);
            var captions = RvtFileReader.ScanRawParameterCaptions(chunk, null, out _, out bool hasLayout);
            return new(anchor, isR25, RvtFileReader.FindScratchTables(chunk), hasLayout, captions);
        }

        internal byte[] Write()
        {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(Anchor);
            writer.Write(IsR25);
            writer.Write((byte)Tables);
            writer.Write(HasCaptionLayout);
            writer.Write(Captions?.Count ?? 0);
            Span<byte> guid = stackalloc byte[16];
            foreach (var (key, caption) in Captions ?? [])
            {
                key.TryWriteBytes(guid);
                writer.Write(guid);
                // Not as UTF-8: a caption cut from raw bytes can hold half of a surrogate pair.
                writer.Write(caption.Length);
                writer.Write(MemoryMarshal.AsBytes(caption.AsSpan()));
            }
            return output.ToArray();
        }

        /// <summary>Reads the reply of a worker for a chunk of the given length. Null for an empty or damaged one.</summary>
        internal static Findings? TryRead(byte[] reply, int chunkLength)
        {
            using var input = new MemoryStream(reply, writable: false);
            using var reader = new BinaryReader(input, Encoding.Unicode);
            try
            {
                int anchor = reader.ReadInt32();
                bool isR25 = reader.ReadBoolean();
                var tables = (Tables)reader.ReadByte();
                bool hasLayout = reader.ReadBoolean();
                int count = reader.ReadInt32();
                if (anchor >= chunkLength || (tables & ~Tables.All) != 0 || count < 0) return null;
                var captions = count == 0 ? null : new Dictionary<Guid, string>();
                for (int i = 0; i < count; i++)
                {
                    var key = new Guid(reader.ReadBytes(16));
                    int length = reader.ReadInt32();
                    if (length < 0 || length * 2L > input.Length - input.Position) return null;
                    var caption = new string(MemoryMarshal.Cast<byte, char>(reader.ReadBytes(length * 2)));
                    if (!captions!.TryAdd(key, caption)) return null;
                }
                return input.Position == input.Length ? new(anchor, isR25, tables, hasLayout, captions) : null;
            }
            catch (Exception error) when (error is EndOfStreamException or ArgumentException)
            {
                return null;
            }
        }
    }

    internal sealed class Worker(ReadOnlySpan<byte> index)
    {
        private readonly HashSet<uint> knownIds = BrowserNameScan.ReadIds(index);

        internal byte[] Scan(ReadOnlySpan<byte> chunk) => Findings.Of(chunk, knownIds).Write();
    }

    /// <summary>Hands the next chunks to the workers ahead of the reader, which takes the answers in order.</summary>
    internal sealed class Pipeline(PartitionChunks chunks, int first, BrowserNameScan.IQueue queue)
    {
        private readonly int[] tickets = new int[Math.Max(queue.Capacity, 0)];
        private int submitted = first;

        /// <summary>The answer for a chunk. Null when the reader has to scan it itself.</summary>
        internal Findings? Take(int index)
        {
            if (tickets.Length == 0) return null;
            for (; submitted < chunks.Count && submitted - index < tickets.Length; submitted++)
            {
                tickets[submitted % tickets.Length] = -1;
                if (chunks.Reference(submitted).Length <= BrowserNameScan.InputLimit)
                    chunks.ScanChunk(submitted, (i, data) => tickets[i % tickets.Length] = queue.Submit(data.Span));
            }
            int ticket = tickets[index % tickets.Length];
            return ticket < 0 ? null : Findings.TryRead(queue.Collect(ticket), chunks.Reference(index).Length);
        }
    }
}
