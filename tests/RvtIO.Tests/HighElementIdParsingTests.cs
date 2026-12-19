using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class HighElementIdParsingTests
{
    private const uint ElementId = 10_571_225;

    [Fact]
    public void RecordParser_AcceptsRepresentableElementIdAboveLegacyCeiling()
    {
        var state = new ParsingState();
        byte[] chunk = new byte[16];
        BitConverter.GetBytes(ElementId).CopyTo(chunk, 0);
        BitConverter.GetBytes(4u).CopyTo(chunk, 4);
        BitConverter.GetBytes((ushort)0x053C).CopyTo(chunk, 8);

        RecordParser.ParseChunk(chunk, state);

        Assert.True(state.Records.ContainsKey(ElementId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordParser_RetainsTheExactBodyInItsAlreadyStoredSegment(bool r25)
    {
        byte[] body = [0xAD, 0x14, 0x02, 0xF8];
        int start = r25 ? 16 : 12;
        byte[] chunk = new byte[start + body.Length + (r25 ? 4 : 0)];
        if (r25)
        {
            BitConverter.GetBytes(ElementId).CopyTo(chunk, 0);
            BitConverter.GetBytes(body.Length).CopyTo(chunk, 12);
            BitConverter.GetBytes(body.Length).CopyTo(chunk, start + body.Length);
        }
        else WriteRecord(chunk, 0, ElementId);
        body.CopyTo(chunk, start);

        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add(chunk);
        var state = new ParsingState();
        state.AllKnownIds.Add(ElementId);

        byte[] reusableBuffer = new byte[64];
        chunk.CopyTo(reusableBuffer, 7);
        var scannedChunk = reusableBuffer.AsMemory(7, chunk.Length);
        if (r25) RecordParser.ParseChunkR25(scannedChunk, state, chunks);
        else RecordParser.ParseChunk(scannedChunk, state, chunks);
        Array.Fill(reusableBuffer, (byte)0xFF);

        var record = state.Records[ElementId];
        ReadOnlyMemory<byte> first = record.Body;
        Assert.Equal(body, first.ToArray());
        Assert.NotEqual(first, record.Body);
        Assert.Equal(chunk.Length, scratch.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordParser_UsesOnlyTheBytesOfTheCurrentChunk(bool r25)
    {
        byte[] bytes = new byte[r25 ? 24 : 16];
        if (r25)
        {
            BitConverter.GetBytes(ElementId).CopyTo(bytes, 0);
            BitConverter.GetBytes(4u).CopyTo(bytes, 12);
            BitConverter.GetBytes(4u).CopyTo(bytes, 20);
        }
        else WriteRecord(bytes, 0, ElementId);
        var known = new HashSet<uint> { ElementId };

        Assert.Equal(-1, r25
            ? RecordParser.FindAnchoredR25Record(bytes.AsSpan(0, bytes.Length - 1), known)
            : RecordParser.FindAnchoredR22Record(bytes.AsSpan(0, bytes.Length - 1), known));
    }

    [Fact]
    public void RecordParser_AcceptsStructurallyAdjacentUnknownHighIds()
    {
        var state = new ParsingState();
        byte[] chunk = new byte[32];
        WriteRecord(chunk, 0, ElementId);
        WriteRecord(chunk, 16, ElementId + 1);

        RecordParser.ParseChunk(chunk, state);

        Assert.True(state.Records.ContainsKey(ElementId));
        Assert.True(state.Records.ContainsKey(ElementId + 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordParser_ResynchronizesAcrossGapsWithoutAcceptingAnIsolatedTail(bool r25)
    {
        int size = r25 ? 24 : 16;
        int pair = size + 29;
        int isolated = pair + 2 * size + 11;
        int known = isolated + size + 19;
        int tail = known + size + 1;
        byte[] chunk = new byte[tail + size];
        Array.Fill(chunk, (byte)0xFF);
        Write(0, ElementId);
        Write(pair, ElementId + 1);
        Write(pair + size, ElementId + 2);
        Write(isolated, ElementId + 3);
        Write(known, ElementId + 4);
        Write(tail, ElementId + 5);

        var state = new ParsingState { AllKnownIds = [ElementId, ElementId + 4] };
        if (r25) RecordParser.ParseChunkR25(chunk, state);
        else RecordParser.ParseChunk(chunk, state);

        Assert.Equal(new[] { ElementId, ElementId + 1, ElementId + 2, ElementId + 4 }, state.Records.Keys);

        void Write(int start, uint id)
        {
            Array.Clear(chunk, start, size);
            if (!r25) WriteRecord(chunk, start, id);
            else
            {
                BitConverter.GetBytes(id).CopyTo(chunk, start);
                BitConverter.GetBytes(4u).CopyTo(chunk, start + 12);
                BitConverter.GetBytes(4u).CopyTo(chunk, start + 20);
            }
        }
    }

    [Fact]
    public void RecordParser_RejectsUnanchoredMagicInsideArbitraryBytes()
    {
        var state = new ParsingState();
        byte[] chunk = new byte[40];
        WriteRecord(chunk, 7, ElementId);

        RecordParser.ParseChunk(chunk, state);

        Assert.Empty(state.Records);
    }

    [Fact]
    public void BlockParser_AcceptsKnownElementIdAboveLegacyCeiling()
    {
        var state = new ParsingState();
        state.AllKnownIds.Add(ElementId);
        byte[] chunk = new byte[24];
        BitConverter.GetBytes(ElementId).CopyTo(chunk, 0);
        BitConverter.GetBytes(8u).CopyTo(chunk, 8);
        BitConverter.GetBytes(1u).CopyTo(chunk, 12);
        BitConverter.GetBytes(8u).CopyTo(chunk, 20);

        Assert.True(BlockParser.ParseChunk(chunk, state));
        Assert.True(state.BlockClassInventory.TryGetValue(1, out var stats));
        Assert.Contains(ElementId, stats!.SampleElemIds);
    }

    private static void WriteRecord(byte[] chunk, int offset, uint elementId)
    {
        BitConverter.GetBytes(elementId).CopyTo(chunk, offset);
        BitConverter.GetBytes(4u).CopyTo(chunk, offset + 4);
        BitConverter.GetBytes((ushort)0x053C).CopyTo(chunk, offset + 8);
    }
}
